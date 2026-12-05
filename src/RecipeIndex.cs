using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Vintagestory.API.Config;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace JeiForVS
{
    /// <summary>
    /// One recipe input cell: a fixed stack, any of several stacks (cooking pot ingredients), or a recipe ingredient
    /// (grid, voxel, barrel, other mods' recipe types; possibly a wildcard or tag).
    /// </summary>
    public class Ing
    {
        public readonly ItemStack Fixed;
        public readonly ItemStack[] Options;
        public readonly IRecipeIngredientBase Src;
        public CraftingRecipeIngredient Cri => Src as CraftingRecipeIngredient;
        public readonly int Qty;
        public readonly bool IsTool;
        private ItemStack[] alts;
        private List<IRecipeIngredientBase> others; // other accepted tools, from recipes merged into this one

        public Ing(ItemStack fixedStack, int qty)
        {
            Fixed = fixedStack;
            Qty = Math.Max(1, qty);
        }

        public Ing(ItemStack[] options, int qty)
        {
            Options = options;
            Qty = Math.Max(1, qty);
        }

        public Ing(IRecipeIngredientBase src, int qty)
        {
            Src = src;
            Qty = Math.Max(1, qty);
            IsTool = src is CraftingRecipeIngredient cri && NotConsumed(cri);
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
        public void AddAlternative(IRecipeIngredientBase other)
        {
            (others ??= new List<IRecipeIngredientBase>()).Add(other);
            alts = null;
        }

        private bool IsExact => Fixed != null || (Options == null && others == null && Src.ResolvedItemStack != null && Src.MatchingType == EnumRecipeMatchType.Exact);

        /// <summary>The only collectible this cell accepts, or null for wildcards, tags, options and merged tools. Used to index uses.</summary>
        public CollectibleObject ExactCollectible => IsExact ? (Fixed ?? Src.ResolvedItemStack).Collectible : null;

        public bool Matches(ItemStack s)
        {
            if (s?.Collectible == null) return false;
            if (Fixed != null) return Fixed.Collectible == s.Collectible;
            if (Options != null) { foreach (ItemStack o in Options) if (o.Collectible == s.Collectible) return true; return false; }
            if (Satisfies(Src, s)) return true;
            if (others != null) foreach (IRecipeIngredientBase o in others) if (Satisfies(o, s)) return true;
            return false;
        }

        private static bool Satisfies(IRecipeIngredientBase ing, ItemStack s)
        {
            // Cheap reject before the attribute / wildcard check; this runs for every recipe in "craftable now".
            if (ing.MatchingType == EnumRecipeMatchType.Exact && ing.ResolvedItemStack != null && ing.ResolvedItemStack.Collectible != s.Collectible) return false;
            try { return ing.SatisfiesAsIngredient(s, false); }
            catch { return false; }
        }

        /// <summary>Stacks to display for this cell. Wildcards are expanded once, on first display.</summary>
        public ItemStack[] Alts(ItemIndex items)
        {
            if (alts != null) return alts;
            if (Options != null) return alts = Options.Select(o => WithSize(o, Qty)).ToArray();
            if (IsExact)
            {
                alts = new[] { WithSize(Fixed ?? Src.ResolvedItemStack, Qty) };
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
        public bool[,,] Voxels;     // knapping / clay forming / smithing shape [x, layer, z], drawn under the row
        internal int Index;         // position in the sorted list, for the uses index
        private Dictionary<string, string> outAttrs;

        /// <summary>Output attributes as JSON, made once (comparing them used to dominate load time).</summary>
        internal Dictionary<string, string> OutputAttrs()
        {
            if (outAttrs != null) return outAttrs;
            outAttrs = new Dictionary<string, string>();
            if (Output?.Attributes != null)
                foreach (var kv in Output.Attributes)
                    if (!GlobalConstants.IgnoredStackAttributes.Contains(kv.Key)) outAttrs[kv.Key] = kv.Value?.ToJsonToken();
            return outAttrs;
        }
    }

    /// <summary>
    /// Flat list of every recipe the client knows, indexed by output collectible. "Uses" lookups are
    /// computed per item on demand and cached, so nothing scans the whole list twice for the same item.
    /// </summary>
    public class RecipeIndex
    {
        public static readonly string[] CategoryOrder =
            { "Crafting", "Smelting", "Cooking", "Baking", "Firing", "Converting", "Knapping", "Clay forming",
              "Smithing", "Alloying", "Barrel", "Meals", "Grinding", "Crushing", "Drying", "Curing", "Ripening", "Melting",
              "Transforming", "Perishing", "Breaking", "Panning", "Creature drops", "Info" };

        private readonly ICoreClientAPI capi;
        private readonly ItemIndex items;
        private readonly List<RecipeEntry> all = new();
        private readonly Dictionary<CollectibleObject, List<RecipeEntry>> byOutput = new();
        private readonly Dictionary<CollectibleObject, List<RecipeEntry>> usesCache = new();
        // Uses index: entries per exact ingredient collectible, plus every entry with a wildcard / tag cell.
        private readonly Dictionary<CollectibleObject, List<int>> exactUses = new();
        private readonly List<int> wildcardUses = new();

        public int Count => all.Count;

        /// <summary>Milliseconds of the slower indexing phases, for the load log.</summary>
        public string Timing => string.Join(", ", timings);
        private readonly List<string> timings = new();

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
            Safe("meals", AddMeals);
            Safe("block drops", AddBlockDrops);
            Safe("creature drops", AddCreatureDrops);
            Safe("panning", AddPanning);
            Safe("other mods'", AddModRecipes);
            Safe("info", AddInfo);

            // Stable sort keeps registry order inside each category.
            var order = CategoryOrder.Select((c, i) => (c, i)).ToDictionary(p => p.c, p => p.i);
            var sorted = all.OrderBy(e => order.TryGetValue(e.Category, out int i) ? i : 999).ToList();
            all.Clear();
            all.AddRange(sorted);

            for (int k = 0; k < all.Count; k++)
            {
                RecipeEntry e = all[k];
                e.Index = k;
                if (!byOutput.TryGetValue(e.Output.Collectible, out var list)) byOutput[e.Output.Collectible] = list = new List<RecipeEntry>();
                list.Add(e);
                bool wild = false;
                foreach (Ing i in e.Inputs)
                {
                    if (i == null) continue;
                    CollectibleObject c = i.ExactCollectible;
                    if (c == null) { wild = true; continue; }
                    if (!exactUses.TryGetValue(c, out var ks)) exactUses[c] = ks = new List<int>();
                    if (ks.Count == 0 || ks[^1] != k) ks.Add(k);
                }
                if (wild) wildcardUses.Add(k);
            }
        }

        private void Safe(string what, Action a)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { a(); }
            catch (Exception ex) { capi.Logger.Warning("[JEI for VS] Could not index {0} recipes: {1}", what, ex); }
            if (sw.ElapsedMilliseconds >= 20) timings.Add($"{what} {sw.ElapsedMilliseconds} ms");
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

                string key = ins.Any(i => i?.IsTool == true) ? MergeKey(r, cells, output) : null; // only tool recipes merge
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
                    Info = r.Shapeless ? L.T("Shapeless") : null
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
                    string info = L.F("{0}°C for {1:0.#}s", cp.MeltingPoint, cp.MeltingDuration) + (cp.RequiresContainer ? ", in a crucible/pot" : "");
                    Add(new RecipeEntry { Category = cat, Width = 1, Inputs = new[] { new Ing(s, cp.SmeltedRatio) }, Output = smelted, Info = info });
                }

                GrindingProperties gp = null;
                try { gp = c.GetGrindingProperties(world, s); } catch { }
                ItemStack ground = Resolved(gp?.GroundStack);
                if (ground != null)
                    Add(new RecipeEntry { Category = "Grinding", Width = 1, Inputs = new[] { new Ing(s, 1) }, Output = ground, Info = L.T("Quern") });

                TransitionableProperties[] tps = null;
                try { tps = c.TransitionableProps; } catch { }
                if (tps != null)
                    foreach (TransitionableProperties tp in tps)
                    {
                        ItemStack into = Resolved(tp?.TransitionedStack);
                        if (into == null || tp.Type == EnumTransitionType.None) continue;
                        double hours = (tp.FreshHours?.avg ?? 0) + (tp.TransitionHours?.avg ?? 0);
                        string when = hours >= 48 ? $"{hours / 24:0.#} days" : $"{hours:0.#} hours";
                        Add(new RecipeEntry { Category = TransitionCategory(tp.Type), Width = 1, Inputs = new[] { new Ing(s, 1) },
                            Output = Ing.WithSize(into, Math.Max(1, (int)Math.Round(tp.TransitionRatio))), Info = L.F("After about {0} (game time, varies with temperature and storage)", when) });
                    }

                CrushingProperties crp = null;
                try { crp = c.GetCrushingProperties(world, s); } catch { }
                ItemStack crushed = Resolved(crp?.CrushedStack);
                if (crushed != null)
                    Add(new RecipeEntry { Category = "Crushing", Width = 1, Inputs = new[] { new Ing(s, 1) }, Output = crushed, Info = L.F("Pulverizer, tier {0}", crp.HardnessTier) });
            }
        }

        private void AddVoxel<T>(List<T> recipes, string category) where T : LayeredVoxelRecipe
        {
            if (recipes == null) return;
            foreach (T r in recipes)
            {
                ItemStack output = Resolved(r?.Output);
                if (r?.Ingredient == null || output == null || !r.Enabled) continue;
                bool[,,] voxels = r.Voxels;
                if (voxels == null) { try { r.GenVoxels(); voxels = r.Voxels; } catch { } }
                Add(new RecipeEntry { Category = category, Width = 1, Inputs = new[] { new Ing(r.Ingredient, r.Ingredient.Quantity) }, Output = output, Voxels = voxels });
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
                var parts = new List<(ItemStack s, float min, float max)>();
                foreach (MetalAlloyIngredient i in a.Ingredients)
                {
                    ItemStack s = Resolved(i);
                    if (s == null) continue;
                    ins.Add(new Ing(s, 1));
                    ratios.Add($"{ItemIndex.SafeName(s)} {i.MinRatio * 100:0}-{i.MaxRatio * 100:0}%");
                    parts.Add((s, i.MinRatio, i.MaxRatio));
                }
                string info = string.Join(", ", ratios);
                int[] nuggets = AlloyNuggets(parts.Select(p => (p.min, p.max)).ToArray(), NuggetsPerIngot);
                if (nuggets != null)
                    info += L.F("\nOne ingot ({0} nuggets of 5 units): ", NuggetsPerIngot) + string.Join(" + ", parts.Select((p, k) => $"{nuggets[k]} {ItemIndex.SafeName(p.s)}"));
                Add(new RecipeEntry { Category = "Alloying", Width = Math.Min(4, ins.Count), Inputs = ins.ToArray(), Output = output, Info = info });
            }
        }

        public const int NuggetsPerIngot = 20; // an ingot is 100 units, a nugget smelts to 5

        /// <summary>
        /// Nugget counts summing to total with every share inside its [min, max] ratio, closest to the middle of each range.
        /// Null when no such split exists. Pure, checked by <see cref="AlloySelfCheck"/>.
        /// </summary>
        public static int[] AlloyNuggets((float min, float max)[] ranges, int total)
        {
            int n = ranges.Length;
            if (n == 0) return null;
            var lo = ranges.Select(r => (int)Math.Ceiling(r.min * total - 1e-4)).ToArray();
            var hi = ranges.Select(r => (int)Math.Floor(r.max * total + 1e-4)).ToArray();
            if (lo.Sum() > total || hi.Sum() < total) return null;
            var counts = (int[])lo.Clone();
            int left = total - counts.Sum();
            while (left > 0)
            {
                // Give the next nugget to the share furthest below the middle of its range that still has room.
                int best = -1; double bestGap = double.MinValue;
                for (int k = 0; k < n; k++)
                {
                    if (counts[k] >= hi[k]) continue;
                    double gap = (ranges[k].min + ranges[k].max) / 2 * total - counts[k];
                    if (gap > bestGap) { bestGap = gap; best = k; }
                }
                if (best < 0) return null;
                counts[best]++; left--;
            }
            return counts;
        }

        /// <summary>Null when <see cref="AlloyNuggets"/> behaves; else what went wrong.</summary>
        public static string AlloySelfCheck()
        {
            int[] bronze = AlloyNuggets(new[] { (0.88f, 0.92f), (0.08f, 0.12f) }, 20);          // tin bronze
            if (bronze == null || bronze[0] != 18 || bronze[1] != 2) return L.T("tin bronze: ") + string.Join(",", bronze ?? new int[0]);
            int[] three = AlloyNuggets(new[] { (0.5f, 0.7f), (0.2f, 0.3f), (0.1f, 0.2f) }, 20);
            if (three == null || three.Sum() != 20 || three[0] < 10 || three[0] > 14 || three[1] < 4 || three[1] > 6 || three[2] < 2 || three[2] > 4) return L.T("three metals: ") + string.Join(",", three ?? new int[0]);
            if (AlloyNuggets(new[] { (0.95f, 0.97f), (0.01f, 0.02f) }, 20) != null) return L.T("impossible split accepted");
            return null;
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
                string info = L.F("Sealed {0:0.#}h", r.SealHours) + (litres.Count > 0 ? " | " + string.Join(", ", litres) : "");
                Add(new RecipeEntry { Category = "Barrel", Width = Math.Min(4, ins.Count), Inputs = ins.ToArray(), Output = output, Info = info });
            }
        }

        private static string TransitionCategory(EnumTransitionType t) => t switch
        {
            EnumTransitionType.Dry => "Drying",
            EnumTransitionType.Cure => "Curing",
            EnumTransitionType.Ripen => "Ripening",
            EnumTransitionType.Melt => "Melting",
            EnumTransitionType.Perish => "Perishing",
            _ => "Transforming"
        };

        private static string Amount(NatFloat q)
        {
            if (q == null) return "";
            if (q.var <= 0) return q.avg >= 1 ? $"{q.avg:0.#}x" : $"{q.avg * 100:0}% chance";
            float lo = Math.Max(0, q.avg - q.var), hi = q.avg + q.var;
            return L.F("{0:0.#}-{1:0.#}", lo, hi);
        }

        /// <summary>Cooking pot meals. Output: what the recipe cooks into, else a bowl of the meal made from the minimum ingredients.</summary>
        private void AddMeals()
        {
            List<CookingRecipe> recipes = capi.GetCookingRecipes();
            if (recipes == null) return;
            var bowl = capi.World.GetBlock(new AssetLocation("bowl-meal")) as BlockMeal;
            foreach (CookingRecipe r in recipes)
            {
                if (r?.Ingredients == null || !r.Enabled) continue;
                var ins = new List<Ing>();
                var parts = new List<string>();
                var sample = new List<ItemStack>();
                foreach (CookingRecipeIngredient ci in r.Ingredients)
                {
                    ItemStack[] opts = ci?.ValidStacks?.Select(v => Resolved(v)).Where(x => x != null).GroupBy(x => x.Collectible).Select(g => g.First()).ToArray();
                    if (opts == null || opts.Length == 0) continue;
                    ins.Add(new Ing(opts, Math.Max(1, ci.MinQuantity)));
                    parts.Add($"{L.Exact("mealingredient-" + ci.Code) ?? ci.Code} {ci.MinQuantity}-{ci.MaxQuantity}");
                    for (int q = 0; q < ci.MinQuantity; q++) sample.Add(opts[0]);
                }
                if (ins.Count == 0) continue;
                ItemStack output = Resolved(r.CooksInto);
                if (output == null && bowl != null && sample.Count > 0)
                {
                    output = new ItemStack(bowl);
                    try { bowl.SetContents(r.Code, output, sample.ToArray(), 1); } catch { output = null; }
                }
                if (output == null) continue;
                Add(new RecipeEntry { Category = "Meals", Width = Math.Min(4, ins.Count), Inputs = ins.ToArray(), Output = output,
                    Info = L.T("Cooking pot: ") + string.Join(", ", parts) });
            }
        }

        /// <summary>What breaking a block gives, when that is not the block itself (ores, gravel to flint, leaves to sticks, ...).</summary>
        private void AddBlockDrops()
        {
            IPlayer player = capi.World.Player;
            var seen = new HashSet<Block>();
            foreach (ItemStack s in items.Stacks)
            {
                // Once per block: attribute variants share its drops (887 clutter pieces are one block), and a variant
                // that drops itself is skipped below anyway.
                if (s.Block == null || !seen.Add(s.Block)) continue;
                BlockDropItemStack[] drops;
                try { drops = s.Block.GetDropsForHandbook(s, player); } catch { continue; }
                if (drops == null) continue;
                foreach (BlockDropItemStack d in drops)
                {
                    ItemStack drop = d?.ResolvedItemstack;
                    if (drop?.Collectible == null || drop.Collectible == s.Collectible) continue;
                    string tool = d.Tool != null ? $", with a {d.Tool.ToString().ToLowerInvariant()}" : "";
                    Add(new RecipeEntry { Category = "Breaking", Width = 1, Inputs = new[] { new Ing(s, 1) }, Output = Ing.WithSize(drop, 1),
                        Info = L.F("Break the block: {0}{1}", Amount(d.Quantity), tool) });
                }
            }
        }

        /// <summary>Creature drops on death and from butchering ("harvestable" behavior). The input is the creature's spawn item.</summary>
        private void AddCreatureDrops()
        {
            foreach (EntityProperties et in capi.World.EntityTypes)
            {
                if (et?.Code == null) continue;
                Item creature = capi.World.GetItem(new AssetLocation(et.Code.Domain, "creature-" + et.Code.Path));
                if (creature == null) continue;
                var input = new ItemStack(creature);
                var drops = new List<(BlockDropItemStack d, string how)>();
                if (et.Drops != null) foreach (var d in et.Drops) drops.Add((d, L.T("Killed")));
                JsonObject[] behaviors = et.Server?.BehaviorsAsJsonObj ?? et.Client?.BehaviorsAsJsonObj;
                if (behaviors != null)
                    foreach (JsonObject b in behaviors)
                    {
                        if (b?["code"].AsString() != "harvestable" || !b["drops"].Exists) continue;
                        BlockDropItemStack[] hd = null;
                        try { hd = b["drops"].AsObject<BlockDropItemStack[]>(null, et.Code.Domain); } catch { }
                        if (hd != null) foreach (var d in hd) drops.Add((d, L.T("Butchered")));
                    }
                foreach (var (d, how) in drops)
                {
                    if (d == null) continue;
                    if (d.ResolvedItemstack == null) { try { d.Resolve(capi.World, "JEI for VS", et.Code); } catch { } }
                    if (d.ResolvedItemstack?.Collectible == null) continue;
                    Add(new RecipeEntry { Category = "Creature drops", Width = 1, Inputs = new[] { new Ing(input, 1) }, Output = Ing.WithSize(d.ResolvedItemstack, 1),
                        Info = L.F("{0}: {1}", how, Amount(d.Quantity)) });
                }
            }
        }

        /// <summary>Pan drops per source material, from each pan block's "panningDrops" attribute.</summary>
        private void AddPanning()
        {
            foreach (ItemStack s in items.Stacks)
            {
                JsonObject pd = s.Block?.Attributes?["panningDrops"];
                if (pd == null || !pd.Exists) continue;
                Dictionary<string, JsonItemStack[]> bySource = null;
                try { bySource = pd.AsObject<Dictionary<string, JsonItemStack[]>>(null, s.Block.Code.Domain); } catch { }
                if (bySource == null) continue;
                foreach (var (source, list) in bySource)
                {
                    if (list == null) continue;
                    string from = source.TrimStart('@').Replace(".*", "").Replace("(", "").Replace(")", "").Replace("|", " / ").Trim('-', ' ');
                    foreach (JsonItemStack js in list)
                    {
                        ItemStack drop = Resolved(js);
                        if (drop == null) continue;
                        Add(new RecipeEntry { Category = "Panning", Width = 1, Inputs = new[] { new Ing(s, 1) }, Output = Ing.WithSize(drop, 1), Info = L.F("Panning {0}", from) });
                    }
                }
            }
        }

        /// <summary>
        /// Recipe types other mods add. 1.22 recipe classes share IRecipeBase (RecipeIngredients, RecipeOutput), so every list or
        /// registry of them held by a mod system can be shown without knowing the mod. Vanilla types are indexed above.
        /// </summary>
        private void AddModRecipes()
        {
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            var known = new[] { typeof(GridRecipe), typeof(BarrelRecipe), typeof(LayeredVoxelRecipe) };
            foreach (ModSystem sys in capi.ModLoader.Systems)
            {
                Type t = sys.GetType();
                if (t.Namespace?.StartsWith("Vintagestory") == true || t.Assembly == typeof(RecipeIndex).Assembly) continue;
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    object v;
                    try { v = f.GetValue(f.IsStatic ? null : sys); } catch { continue; }
                    if (v != null && v.GetType().IsGenericType && v.GetType().GetGenericTypeDefinition() == typeof(RecipeRegistryGeneric<>))
                        v = v.GetType().GetField("Recipes")?.GetValue(v);
                    if (v is not IEnumerable list || v is string || !seen.Add(v)) continue;
                    Type elem = list.GetType().GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
                    if (elem == null || !typeof(IRecipeBase).IsAssignableFrom(elem) || known.Any(k => k.IsAssignableFrom(elem))) continue;
                    string cat = System.Text.RegularExpressions.Regex.Replace(elem.Name.Replace("Recipe", ""), "(?<=[a-z])(?=[A-Z])", " ");
                    if (cat.Length == 0) cat = elem.Name;
                    foreach (object o in list) if (o is IRecipeBase r) AddGeneric(r, cat);
                }
            }
        }

        private void AddGeneric(IRecipeBase r, string category)
        {
            try
            {
                if (!r.Enabled) return;
                ItemStack output = r.RecipeOutput?.ResolvedItemStack;
                if (output == null) { r.RecipeOutput?.Resolve(capi.World, "JEI for VS"); output = r.RecipeOutput?.ResolvedItemStack; }
                if (output == null) return;
                Ing[] ins = r.RecipeIngredients.Where(i => i != null).Select(i => new Ing(i, i.Quantity)).ToArray();
                Add(new RecipeEntry { Category = category, Width = Math.Max(1, Math.Min(4, ins.Length)), Inputs = ins, Output = output });
            }
            catch { }
        }

        /// <summary>Item description and handbook sections as an "Info" entry, like JEI's Information tab.</summary>
        private void AddInfo()
        {
            var seen = new HashSet<CollectibleObject>();
            foreach (ItemStack s in items.Stacks)
            {
                CollectibleObject c = s.Collectible;
                if (c?.Code == null || !seen.Add(c)) continue;
                var parts = new List<string>();
                string desc = L.Exact($"{c.Code.Domain}:{(s.Class == EnumItemClass.Block ? "block" : "item")}desc-{c.Code.Path}"); // most items have none
                if (!string.IsNullOrWhiteSpace(desc)) parts.Add(desc);
                JsonObject[] sections = null;
                try { sections = c.Attributes?["handbook"]?["extraSections"]?.AsArray(); } catch { }
                if (sections != null)
                    foreach (JsonObject sec in sections)
                    {
                        string title = Lang.Get(sec["title"].AsString() ?? "");
                        string text = Lang.Get(sec["text"].AsString() ?? "");
                        if (!string.IsNullOrWhiteSpace(text)) parts.Add((string.IsNullOrWhiteSpace(title) ? "" : title + ": ") + text);
                    }
                if (parts.Count == 0) continue;
                string info = System.Text.RegularExpressions.Regex.Replace(string.Join("\n", parts), "<[^>]*>", "");
                if (info.Length > 700) info = info.Substring(0, 700) + "...";
                Add(new RecipeEntry { Category = "Info", Width = 1, Inputs = new[] { new Ing(s, 1) }, Output = s, Info = info });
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
            ["Meals"] = new[] { "claypot-" },
            ["Panning"] = new[] { "pan-" },
        };
        private readonly Dictionary<string, ItemStack> catalysts = new();

        public ItemStack Catalyst(string category)
        {
            if (catalysts.TryGetValue(category, out ItemStack s)) return s;
            s = CatalystCodes.TryGetValue(category, out string[] codes) ? items.FindByCodePrefix(codes) : null;
            catalysts[category] = s;
            return s;
        }

        /// <summary>
        /// Same answer as RecipesFor(stack) having a non-Info entry, without building lists; runs for every stack at load.
        /// An output equal to the stack is also compatible with it, so the compatibility test alone decides.
        /// </summary>
        public bool HasRecipe(ItemStack stack)
        {
            if (stack?.Collectible == null || !byOutput.TryGetValue(stack.Collectible, out var list)) return false;
            Dictionary<string, string> mine = null;
            foreach (RecipeEntry e in list)
            {
                if (e.Category == "Info") continue;
                if (e.OutputAttrs().Count == 0) return true; // nothing to contradict
                if (Compatible(e, mine ??= AttrsOf(stack))) return true;
            }
            return false;
        }

        public List<RecipeEntry> RecipesFor(ItemStack stack)
        {
            if (stack?.Collectible == null || !byOutput.TryGetValue(stack.Collectible, out var list)) return new List<RecipeEntry>();
            // Prefer recipes whose output matches the variant attributes (e.g. a specific meal or colour).
            var exact = list.Where(e => e.Output.Equals(capi.World, stack, GlobalConstants.IgnoredStackAttributes)).ToList();
            if (exact.Count > 0) return exact;
            // Otherwise only outputs whose attributes don't contradict the stack's: one clutter recipe must not count for every clutter piece.
            Dictionary<string, string> mine = AttrsOf(stack);
            return list.Where(e => Compatible(e, mine)).ToList();
        }

        private static Dictionary<string, string> AttrsOf(ItemStack stack)
        {
            var d = new Dictionary<string, string>();
            if (stack.Attributes != null) foreach (var kv in stack.Attributes) d[kv.Key] = kv.Value?.ToJsonToken();
            return d;
        }

        /// <summary>False if the output sets an attribute the stack also has, to a different value.</summary>
        private static bool Compatible(RecipeEntry e, Dictionary<string, string> stackAttrs)
        {
            if (stackAttrs.Count == 0) return true;
            foreach (var (key, json) in e.OutputAttrs())
                if (stackAttrs.TryGetValue(key, out string other) && other != json) return false;
            return true;
        }

        public List<RecipeEntry> UsesOf(ItemStack stack)
        {
            if (stack?.Collectible == null) return new List<RecipeEntry>();
            if (usesCache.TryGetValue(stack.Collectible, out var cached)) return cached;
            // Only entries that can use this item: its exact-ingredient entries plus all wildcard entries, in list order.
            var candidates = new SortedSet<int>(wildcardUses);
            if (exactUses.TryGetValue(stack.Collectible, out var ks)) candidates.UnionWith(ks);
            var list = new List<RecipeEntry>();
            foreach (int k in candidates)
            {
                RecipeEntry e = all[k];
                foreach (Ing i in e.Inputs)
                {
                    if (i != null && i.Matches(stack)) { list.Add(e); break; }
                }
            }
            // A workstation's uses include everything made in it, like JEI recipe catalysts (uses of a quern: all grinding).
            string path = stack.Collectible.Code?.Domain == "game" ? stack.Collectible.Code.Path : null;
            if (path != null)
            {
                var have = new HashSet<RecipeEntry>(list);
                foreach (var (cat, prefixes) in CatalystCodes)
                {
                    if (!prefixes.Any(p => path.StartsWith(p, StringComparison.Ordinal))) continue;
                    foreach (RecipeEntry e in all) if (e.Category == cat && have.Add(e)) list.Add(e);
                }
            }
            usesCache[stack.Collectible] = list;
            return list;
        }

        public ItemIndex Items => items;

        /// <summary>Adds a recipe after indexing (public API): updates the output, uses and has-recipe lookups.</summary>
        public void AddExternal(RecipeEntry e)
        {
            int before = all.Count;
            Add(e);
            if (all.Count == before) return;
            int k = all.Count - 1;
            e.Index = k;
            if (!byOutput.TryGetValue(e.Output.Collectible, out var list)) byOutput[e.Output.Collectible] = list = new List<RecipeEntry>();
            list.Add(e);
            bool wild = false;
            foreach (Ing i in e.Inputs)
            {
                if (i == null) continue;
                CollectibleObject c = i.ExactCollectible;
                if (c == null) { wild = true; continue; }
                if (!exactUses.TryGetValue(c, out var ks)) exactUses[c] = ks = new List<int>();
                ks.Add(k);
            }
            if (wild) wildcardUses.Add(k);
            usesCache.Clear();
            if (e.Category != "Info") items.MarkHasRecipe(e.Output);
        }

        /// <summary>Sets the workstation shown for a category (public API).</summary>
        public void SetCatalyst(string category, ItemStack station) => catalysts[category] = station;
    }
}
