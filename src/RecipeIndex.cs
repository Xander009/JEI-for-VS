using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;

namespace JeiForVS
{
    /// <summary>One recipe input cell: a fixed stack or a (possibly wildcard / tag) crafting ingredient.</summary>
    public class Ing
    {
        public readonly ItemStack Fixed;
        public readonly CraftingRecipeIngredient Cri;
        public readonly int Qty;
        public readonly bool IsTool;
        private ItemStack[] alts;
        private List<CraftingRecipeIngredient> others; // other accepted tools, from recipes merged into this one

        public Ing(ItemStack fixedStack, int qty)
        {
            Fixed = fixedStack;
            Qty = Math.Max(1, qty);
        }

        public Ing(CraftingRecipeIngredient cri, int qty)
        {
            Cri = cri;
            Qty = Math.Max(1, qty);
            IsTool = NotConsumed(cri);
        }

        /// <summary>
        /// True for tools like saws: kept on crafting, only losing durability. The client gets recipes over the network,
        /// which carries Consume but not IsTool, so cri.IsTool alone is always false there.
        /// </summary>
        public static bool NotConsumed(CraftingRecipeIngredient cri)
        {
            if (cri.IsTool) return true;
            try { return !cri.GetConsumeProperties().Consume; }
            catch { return !cri.Consume; }
        }

        /// <summary>Accept another tool here too (recipes that differ only in which tool they take are shown as one).</summary>
        public void AddAlternative(CraftingRecipeIngredient cri)
        {
            (others ??= new List<CraftingRecipeIngredient>()).Add(cri);
            alts = null;
        }

        private bool IsExact => Fixed != null || (others == null && Cri.ResolvedItemStack != null && Cri.MatchingType == EnumRecipeMatchType.Exact);

        public bool Matches(ItemStack s)
        {
            if (s?.Collectible == null) return false;
            if (Fixed != null) return Fixed.Collectible == s.Collectible;
            if (Satisfies(Cri, s)) return true;
            if (others != null) foreach (CraftingRecipeIngredient o in others) if (Satisfies(o, s)) return true;
            return false;
        }

        private static bool Satisfies(CraftingRecipeIngredient cri, ItemStack s)
        {
            // Cheap reject before the attribute / wildcard check; this runs for every recipe in "craftable now".
            if (cri.MatchingType == EnumRecipeMatchType.Exact && cri.ResolvedItemStack != null && cri.ResolvedItemStack.Collectible != s.Collectible) return false;
            try { return cri.SatisfiesAsIngredient(s, false); }
            catch { return false; }
        }

        /// <summary>Stacks to display for this cell. Wildcards are expanded once, on first display.</summary>
        public ItemStack[] Alts(ItemIndex items)
        {
            if (alts != null) return alts;
            if (IsExact)
            {
                alts = new[] { WithSize(Fixed ?? Cri.ResolvedItemStack, Qty) };
                return alts;
            }
            var list = new List<ItemStack>();
            foreach (ItemStack s in items.Stacks)
            {
                if (!Matches(s)) continue;
                list.Add(WithSize(s, Qty));
                if (list.Count >= 256) break; // shortcut: caps cycling variants at 256, raise if a pack needs more
            }
            alts = list.ToArray();
            return alts;
        }

        public static ItemStack WithSize(ItemStack s, int size)
        {
            ItemStack c = s.Clone();
            c.StackSize = Math.Max(1, size);
            return c;
        }
    }

    public class RecipeEntry
    {
        public string Category;
        public int Width;           // input cells per row (grid recipes: recipe width)
        public Ing[] Inputs;        // null cells are empty grid squares
        public ItemStack Output;
        public string Info;
        public GridRecipe Grid;     // set for crafting-grid recipes, enables auto-fill
    }

    /// <summary>
    /// Flat list of every recipe the client knows, indexed by output collectible. "Uses" lookups are
    /// computed per item on demand and cached, so nothing scans the whole list twice for the same item.
    /// </summary>
    public class RecipeIndex
    {
        public static readonly string[] CategoryOrder =
            { "Crafting", "Smelting", "Cooking", "Baking", "Firing", "Converting", "Knapping", "Clay forming",
              "Smithing", "Alloying", "Barrel", "Grinding", "Crushing" };

        private readonly ICoreClientAPI capi;
        private readonly ItemIndex items;
        private readonly List<RecipeEntry> all = new();
        private readonly Dictionary<CollectibleObject, List<RecipeEntry>> byOutput = new();
        private readonly Dictionary<CollectibleObject, List<RecipeEntry>> usesCache = new();

        public int Count => all.Count;

        public RecipeIndex(ICoreClientAPI capi, ItemIndex items)
        {
            this.capi = capi;
            this.items = items;
            Safe("grid", AddGridRecipes);
            Safe("stack properties", AddStackPropertyRecipes);
            Safe("knapping", () => AddVoxel(capi.GetKnappingRecipes(), "Knapping"));
            Safe("clayforming", () => AddVoxel(capi.GetClayformingRecipes(), "Clay forming"));
            Safe("smithing", () => AddVoxel(capi.GetSmithingRecipes(), "Smithing"));
            Safe("alloys", AddAlloys);
            Safe("barrel", AddBarrel);

            // Stable sort keeps registry order inside each category.
            var order = CategoryOrder.Select((c, i) => (c, i)).ToDictionary(p => p.c, p => p.i);
            var sorted = all.OrderBy(e => order.TryGetValue(e.Category, out int i) ? i : 999).ToList();
            all.Clear();
            all.AddRange(sorted);

            foreach (RecipeEntry e in all)
            {
                if (!byOutput.TryGetValue(e.Output.Collectible, out var list)) byOutput[e.Output.Collectible] = list = new List<RecipeEntry>();
                list.Add(e);
            }
        }

        private void Safe(string what, Action a)
        {
            try { a(); }
            catch (Exception ex) { capi.Logger.Warning("[JEI for VS] Could not index {0} recipes: {1}", what, ex); }
        }

        private void Add(RecipeEntry e)
        {
            if (e.Output?.Collectible == null || e.Inputs == null || e.Inputs.All(i => i == null)) return;
            all.Add(e);
        }

        private void AddGridRecipes()
        {
            // Recipes identical except for a tool cell (e.g. one plank recipe per saw) become one entry whose tool cell cycles.
            var merged = new Dictionary<string, List<RecipeEntry>>();
            foreach (GridRecipe r in capi.World.GridRecipes)
            {
                if (r == null || !r.Enabled || !r.ShowInCreatedBy) continue;
                CraftingRecipeIngredient[] cells = r.ResolvedIngredients;
                ItemStack output = r.Output?.ResolvedItemStack;
                if (cells == null || output == null || r.Width <= 0) continue;

                var ins = new Ing[r.Width * r.Height];
                for (int i = 0; i < ins.Length && i < cells.Length; i++)
                {
                    if (cells[i] != null) ins[i] = new Ing(cells[i], Ing.NotConsumed(cells[i]) ? 1 : cells[i].Quantity);
                }

                string key = MergeKey(r, cells, output);
                if (key != null && merged.TryGetValue(key, out var candidates))
                {
                    RecipeEntry same = candidates.Find(x => x.Output.Equals(capi.World, output, GlobalConstants.IgnoredStackAttributes)
                                                            && SameTags(x.Grid.ResolvedIngredients, cells));
                    if (same != null)
                    {
                        for (int i = 0; i < ins.Length; i++)
                            if (ins[i]?.IsTool == true) same.Inputs[i].AddAlternative(ins[i].Cri);
                        continue;
                    }
                }

                var entry = new RecipeEntry
                {
                    Category = "Crafting", Width = r.Width, Inputs = ins, Output = output, Grid = r,
                    Info = r.Shapeless ? "Shapeless" : null
                };
                Add(entry);
                if (key != null)
                {
                    if (!merged.TryGetValue(key, out var list)) merged[key] = list = new List<RecipeEntry>();
                    list.Add(entry);
                }
            }
        }

        /// <summary>Exact tag check behind the key's tag hash, so a hash collision can never merge different ingredients.</summary>
        private static bool SameTags(CraftingRecipeIngredient[] a, CraftingRecipeIngredient[] b)
        {
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
                if (a[i] != null && b[i] != null && !Ing.NotConsumed(a[i]) && !a[i].Tags.Equals(b[i].Tags)) return false;
            return true;
        }

        /// <summary>Key equal for recipes that differ only in their tool cells; null when a cell can't be compared safely.</summary>
        private static string MergeKey(GridRecipe r, CraftingRecipeIngredient[] cells, ItemStack output)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(r.Width).Append('x').Append(r.Height).Append(r.Shapeless ? 's' : 'f')
              .Append('>').Append(output.Collectible.Code).Append('*').Append(output.StackSize);
            bool hasTool = false;
            for (int i = 0; i < r.Width * r.Height; i++)
            {
                CraftingRecipeIngredient c = i < cells.Length ? cells[i] : null;
                sb.Append('|');
                if (c == null) continue;
                if (Ing.NotConsumed(c)) { sb.Append("tool"); hasTool = true; continue; }
                if (c.Code == null && c.ResolvedItemStack == null && c.Tags.IsEmpty) return null;
                // Tags matter: hide recipes share "hide-pelt-*" and differ only by a size tag.
                sb.Append(c.Type).Append(':').Append(c.Code).Append('*').Append(c.Quantity).Append(':')
                  .Append(c.ResolvedItemStack?.Collectible?.Code).Append(':').Append(c.Attributes?.ToString())
                  .Append('#').Append(c.Tags.GetHashCode());
            }
            return hasTool ? sb.ToString() : null;
        }

        private void AddStackPropertyRecipes()
        {
            var seen = new HashSet<CollectibleObject>();
            IWorldAccessor world = capi.World;
            foreach (ItemStack s in items.Stacks)
            {
                CollectibleObject c = s.Collectible;
                if (c == null || !seen.Add(c)) continue;

                CombustibleProperties cp = null;
                try { cp = c.GetCombustibleProperties(world, s, null); } catch { }
                ItemStack smelted = Resolved(cp?.SmeltedStack);
                if (smelted != null)
                {
                    string cat = cp.SmeltingType switch
                    {
                        EnumSmeltType.Cook => "Cooking",
                        EnumSmeltType.Bake => "Baking",
                        EnumSmeltType.Fire => "Firing",
                        EnumSmeltType.Convert => "Converting",
                        _ => "Smelting"
                    };
                    string info = $"{cp.MeltingPoint}°C for {cp.MeltingDuration:0.#}s" + (cp.RequiresContainer ? ", in a crucible/pot" : "");
                    Add(new RecipeEntry { Category = cat, Width = 1, Inputs = new[] { new Ing(s, cp.SmeltedRatio) }, Output = smelted, Info = info });
                }

                GrindingProperties gp = null;
                try { gp = c.GetGrindingProperties(world, s); } catch { }
                ItemStack ground = Resolved(gp?.GroundStack);
                if (ground != null)
                    Add(new RecipeEntry { Category = "Grinding", Width = 1, Inputs = new[] { new Ing(s, 1) }, Output = ground, Info = "Quern" });

                CrushingProperties crp = null;
                try { crp = c.GetCrushingProperties(world, s); } catch { }
                ItemStack crushed = Resolved(crp?.CrushedStack);
                if (crushed != null)
                    Add(new RecipeEntry { Category = "Crushing", Width = 1, Inputs = new[] { new Ing(s, 1) }, Output = crushed, Info = $"Pulverizer, tier {crp.HardnessTier}" });
            }
        }

        private void AddVoxel<T>(List<T> recipes, string category) where T : LayeredVoxelRecipe
        {
            if (recipes == null) return;
            foreach (T r in recipes)
            {
                ItemStack output = Resolved(r?.Output);
                if (r?.Ingredient == null || output == null || !r.Enabled) continue;
                Add(new RecipeEntry { Category = category, Width = 1, Inputs = new[] { new Ing(r.Ingredient, r.Ingredient.Quantity) }, Output = output });
            }
        }

        private void AddAlloys()
        {
            List<AlloyRecipe> alloys = capi.GetMetalAlloys();
            if (alloys == null) return;
            foreach (AlloyRecipe a in alloys)
            {
                ItemStack output = Resolved(a?.Output);
                if (output == null || !a.Enabled || a.Ingredients == null) continue;
                var ins = new List<Ing>();
                var ratios = new List<string>();
                foreach (MetalAlloyIngredient i in a.Ingredients)
                {
                    ItemStack s = Resolved(i);
                    if (s == null) continue;
                    ins.Add(new Ing(s, 1));
                    ratios.Add($"{ItemIndex.SafeName(s)} {i.MinRatio * 100:0}-{i.MaxRatio * 100:0}%");
                }
                Add(new RecipeEntry { Category = "Alloying", Width = Math.Min(4, ins.Count), Inputs = ins.ToArray(), Output = output, Info = string.Join(", ", ratios) });
            }
        }

        private void AddBarrel()
        {
            List<BarrelRecipe> recipes = capi.GetBarrelRecipes();
            if (recipes == null) return;
            foreach (BarrelRecipe r in recipes)
            {
                ItemStack output = Resolved(r?.Output);
                if (output == null || !r.Enabled || r.Ingredients == null) continue;
                var ins = new List<Ing>();
                var litres = new List<string>();
                foreach (BarrelRecipeIngredient i in r.Ingredients)
                {
                    if (i == null) continue;
                    ins.Add(new Ing(i, i.Quantity));
                    if (i.Litres > 0) litres.Add($"{i.Litres:0.##}L in");
                }
                if (r.Output.Litres > 0) litres.Add($"{r.Output.Litres:0.##}L out");
                string info = $"Sealed {r.SealHours:0.#}h" + (litres.Count > 0 ? " | " + string.Join(", ", litres) : "");
                Add(new RecipeEntry { Category = "Barrel", Width = Math.Min(4, ins.Count), Inputs = ins.ToArray(), Output = output, Info = info });
            }
        }

        private ItemStack Resolved(JsonItemStack js)
        {
            if (js == null) return null;
            if (js.ResolvedItemstack == null)
            {
                try { js.Resolve(capi.World, "JEI for VS", false); } catch { }
            }
            return js.ResolvedItemstack;
        }

        /// <summary>Crafting-grid recipes only (for "craftable now").</summary>
        public IEnumerable<RecipeEntry> GridEntries => all.Where(e => e.Grid != null);

        // Workstation / tool shown above each category, like JEI recipe catalysts. Looked up by code prefix
        // because exact codes carry material variants; categories without a sensible station have none.
        private static readonly Dictionary<string, string[]> CatalystCodes = new()
        {
            ["Smelting"] = new[] { "firepit" },
            ["Cooking"] = new[] { "firepit" },
            ["Baking"] = new[] { "clayoven" },
            ["Converting"] = new[] { "firepit" },
            ["Knapping"] = new[] { "flint" },
            ["Clay forming"] = new[] { "clay-" },
            ["Smithing"] = new[] { "anvil-" },
            ["Alloying"] = new[] { "crucible-" },
            ["Barrel"] = new[] { "barrel" },
            ["Grinding"] = new[] { "quern-" },
            ["Crushing"] = new[] { "pulverizerframe", "pulverizer" },
        };
        private readonly Dictionary<string, ItemStack> catalysts = new();

        public ItemStack Catalyst(string category)
        {
            if (catalysts.TryGetValue(category, out ItemStack s)) return s;
            s = CatalystCodes.TryGetValue(category, out string[] codes) ? items.FindByCodePrefix(codes) : null;
            catalysts[category] = s;
            return s;
        }

        public bool HasRecipe(ItemStack stack) => RecipesFor(stack).Count > 0;

        public List<RecipeEntry> RecipesFor(ItemStack stack)
        {
            if (stack?.Collectible == null || !byOutput.TryGetValue(stack.Collectible, out var list)) return new List<RecipeEntry>();
            // Prefer recipes whose output matches the variant attributes (e.g. a specific meal or colour).
            var exact = list.Where(e => e.Output.Equals(capi.World, stack, GlobalConstants.IgnoredStackAttributes)).ToList();
            if (exact.Count > 0) return exact;
            // Otherwise only outputs whose attributes don't contradict the stack's: one clutter recipe must not count for every clutter piece.
            return list.Where(e => Compatible(e.Output, stack)).ToList();
        }

        /// <summary>False if the output sets an attribute the stack also has, to a different value.</summary>
        private static bool Compatible(ItemStack output, ItemStack stack)
        {
            if (output?.Attributes == null || stack.Attributes == null) return true;
            foreach (var kv in output.Attributes)
            {
                if (GlobalConstants.IgnoredStackAttributes.Contains(kv.Key)) continue;
                var other = stack.Attributes[kv.Key];
                if (other != null && other.ToJsonToken() != kv.Value?.ToJsonToken()) return false;
            }
            return true;
        }

        public List<RecipeEntry> UsesOf(ItemStack stack)
        {
            if (stack?.Collectible == null) return new List<RecipeEntry>();
            if (usesCache.TryGetValue(stack.Collectible, out var cached)) return cached;
            var list = new List<RecipeEntry>();
            foreach (RecipeEntry e in all)
            {
                foreach (Ing i in e.Inputs)
                {
                    if (i != null && i.Matches(stack)) { list.Add(e); break; }
                }
            }
            usesCache[stack.Collectible] = list;
            return list;
        }

        public ItemIndex Items => items;
    }
}
