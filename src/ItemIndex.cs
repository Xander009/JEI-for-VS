using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Util;

namespace JeiForVS
{
    /// <summary>A list slot: a plain item, a variant group (closed or open), or one variant of an open group.</summary>
    public enum VariantSlot { Item, Closed, Open, Member }

    /// <summary>
    /// Every displayable stack plus pre-lowercased search keys. Built once at world load, so
    /// opening the list and typing never touches GetName() or the collectible registry.
    /// Tooltip text ($ search) is the exception: it is built on first use, then cached.
    /// </summary>
    public class ItemIndex
    {
        public readonly ItemStack[] Stacks;
        private readonly string[] names;
        private readonly string[] codes;
        private readonly string[] mods;      // "domain modname", for @ search
        public readonly string[] Domains;    // exact mod domain, for the mod filter
        private string[] tooltips;          // built a few ms per tick on first # search; null entries not built yet
        private int tooltipsDone;
        private long tooltipTick;
        private string[] categories;        // tags + derived categories ($ search), built on first use
        private readonly Dictionary<string, int> byKey = new();
        private readonly Dictionary<string, int> byCode = new();
        private readonly ICoreClientAPI capi;

        /// <summary>Mod domains that contribute at least one stack, with display names, sorted by name. "game" first.</summary>
        public readonly List<(string domain, string name)> ModList = new();

        private bool[] hasRecipe;

        /// <summary>Position of each stack in the game's own (registration) order.</summary>
        private readonly int[] gameOrder;
        /// <summary>Rank of each stack per sort order, built on first use. Stacks is already sorted by name, so its index is the Name rank.</summary>
        private readonly Dictionary<SortOrder, int[]> ranks = new();

        /// <summary>Variant group of each stack, and each group's members in list order (e.g. every carpet colour).</summary>
        private int[] groupOf;
        private readonly List<int[]> groups = new();

        /// <summary>Milliseconds per build phase, for the load log.</summary>
        public string Timing { get; private set; }

        public ItemIndex(ICoreClientAPI capi)
        {
            this.capi = capi;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool cached = ObjectCacheUtil.TryGet<ItemStack[]>(capi, "handbookallstacks") != null;
            // The survival handbook already builds this list at LevelFinalize; reuse it instead of a second pass.
            ItemStack[] source = ObjectCacheUtil.TryGet<ItemStack[]>(capi, "handbookallstacks") ?? BuildStacks(capi);

            long tSource = sw.ElapsedMilliseconds;
            string[] srcKeys = source.Select(KeyOf).ToArray();
            long tKeys = sw.ElapsedMilliseconds;

            // Names from the last load when nothing that changes them changed, else from the game (then saved for next time).
            string signature = NameCache.Signature(capi);
            Dictionary<string, string> known = NameCache.Load(signature);
            var srcNames = new string[source.Length];
            int asked = 0;
            for (int i = 0; i < source.Length; i++)
            {
                if (srcKeys[i] != null && known != null && known.TryGetValue(srcKeys[i], out string cachedName)) srcNames[i] = cachedName;
                else { srcNames[i] = SafeName(source[i]); asked++; }
            }
            if (asked > 0)
            {
                var save = new Dictionary<string, string>();
                for (int i = 0; i < source.Length; i++) if (srcKeys[i] != null) save[srcKeys[i]] = srcNames[i];
                NameCache.Save(signature, save);
            }
            long tNames = sw.ElapsedMilliseconds;

            // Alphabetical by display name, item code as tie-breaker.
            int[] order = Enumerable.Range(0, source.Length)
                .OrderBy(i => srcNames[i], StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(i => source[i].Collectible?.Code?.ToString(), StringComparer.Ordinal)
                .ToArray();
            // Own copies at stack size 1, in a new array: the list shows no stack counts, and the handbook cache stays untouched.
            Stacks = order.Select(i => { ItemStack c = source[i].Clone(); c.StackSize = 1; return c; }).ToArray();
            gameOrder = order;
            long tSort = sw.ElapsedMilliseconds;

            var modNames = new Dictionary<string, string>();
            foreach (Mod mod in capi.ModLoader.Mods)
            {
                if (mod?.Info?.ModID != null) modNames[mod.Info.ModID] = mod.Info.Name ?? mod.Info.ModID;
            }

            names = new string[Stacks.Length];
            codes = new string[Stacks.Length];
            mods = new string[Stacks.Length];
            Domains = new string[Stacks.Length];
            var domainsSeen = new HashSet<string>();
            for (int i = 0; i < Stacks.Length; i++)
            {
                ItemStack s = Stacks[i];
                AssetLocation code = s.Collectible?.Code;
                names[i] = srcNames[order[i]].ToLowerInvariant();
                codes[i] = (code?.Path ?? "").ToLowerInvariant();
                string domain = code?.Domain ?? "game";
                Domains[i] = domain;
                mods[i] = domain + " " + (modNames.TryGetValue(domain, out string n) ? n.ToLowerInvariant() : "");
                if (srcKeys[order[i]] is string key) byKey.TryAdd(key, i);
                if (code != null) byCode.TryAdd(code.ToString(), i);
                domainsSeen.Add(domain);
            }

            long tLists = sw.ElapsedMilliseconds;
            BuildGroups();
            Timing = $"stacks {tSource} ms ({(cached ? "handbook cache" : "built")}), keys {tKeys - tSource} ms, "
                + $"names {tNames - tKeys} ms ({(asked == 0 ? "all from cache" : $"{asked} asked")}), sort {tSort - tNames} ms, "
                + $"lists {tLists - tSort} ms, groups {sw.ElapsedMilliseconds - tLists} ms";

            foreach (string d in domainsSeen)
            {
                string name = d == "game" ? L.T("Vintage Story") : modNames.TryGetValue(d, out string n) ? n : d;
                ModList.Add((d, name));
            }
            ModList.Sort((a, b) => a.domain == "game" ? -1 : b.domain == "game" ? 1 : string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
        }

        private static ItemStack[] BuildStacks(ICoreClientAPI capi)
        {
            var list = new List<ItemStack>();
            foreach (CollectibleObject c in capi.World.Collectibles)
            {
                if (c?.Code == null) continue;
                List<ItemStack> stacks;
                try { stacks = c.GetHandBookStacks(capi); } catch { continue; }
                if (stacks != null) list.AddRange(stacks);
            }
            return list.ToArray();
        }

        /// <summary>
        /// Display names from the last load, kept in VintagestoryData/Cache. Asking the game for 29000 names was the slowest part
        /// of indexing: thousands of technical blocks (water flow states, multiblock parts) have no name, and each such lookup
        /// tests every wildcard and regex translation key and writes a log line. Used only while the game version, language,
        /// number of translations and every mod's version are the same; anything else asks the game again.
        /// </summary>
        private static class NameCache
        {
            private class Data
            {
                public string Signature;
                public Dictionary<string, string> Names;
            }

            private static string FilePath => System.IO.Path.Combine(GamePaths.Cache, "jeiforvs-names.json");

            public static string Signature(ICoreClientAPI capi)
            {
                var sb = new StringBuilder().Append(GameVersion.OverallVersion).Append('|').Append(Lang.CurrentLocale).Append('|');
                try { sb.Append(Lang.GetAllEntries().Count); } catch { }
                foreach (Mod m in capi.ModLoader.Mods.Where(m => m?.Info != null).OrderBy(m => m.Info.ModID, StringComparer.Ordinal))
                    sb.Append('|').Append(m.Info.ModID).Append('@').Append(m.Info.Version);
                return sb.ToString();
            }

            public static Dictionary<string, string> Load(string signature)
            {
                try
                {
                    if (!System.IO.File.Exists(FilePath)) return null;
                    Data d = Newtonsoft.Json.JsonConvert.DeserializeObject<Data>(System.IO.File.ReadAllText(FilePath));
                    return d?.Signature == signature ? d.Names : null;
                }
                catch { return null; } // unreadable: ask the game, then overwrite
            }

            public static void Save(string signature, Dictionary<string, string> names)
            {
                try
                {
                    string tmp = FilePath + ".tmp";
                    System.IO.Directory.CreateDirectory(GamePaths.Cache);
                    System.IO.File.WriteAllText(tmp, Newtonsoft.Json.JsonConvert.SerializeObject(new Data { Signature = signature, Names = names }));
                    System.IO.File.Move(tmp, FilePath, true); // whole file or nothing, never half written
                }
                catch { } // no cache: next load asks the game again
            }
        }

        /// <summary>Precomputes which stacks have a recipe, so the "has recipe" filter is one array lookup.</summary>
        public void AttachRecipes(System.Func<ItemStack, bool> has)
        {
            var flags = new bool[Stacks.Length];
            for (int i = 0; i < Stacks.Length; i++) flags[i] = has(Stacks[i]);
            hasRecipe = flags;
        }

        /// <summary>
        /// Stacks join one group when they share the code family (item/block + first code part, any mod; only for stacks
        /// without attributes) and the last name word ("red carpet", "blue carpet"), the code family and the name with
        /// materials blanked out ("tin bronze pickaxe head" = "copper pickaxe head"), the code family and a name differing
        /// in one word only (stacks with attributes, e.g. wood types), the exact display name, or the same block with
        /// attributes differing only in material.
        /// Linked keys chain, so every key must be narrow: a broader one merged all clothing into one group.
        /// </summary>
        private void BuildGroups()
        {
            int n = Stacks.Length;
            var parent = new int[n];
            for (int i = 0; i < n; i++) parent[i] = i;
            int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }

            var firstWithKey = new Dictionary<string, int>();
            void Link(string key, int i)
            {
                if (key == null) return;
                if (!firstWithKey.TryGetValue(key, out int j)) { firstWithKey[key] = i; return; }
                int a = Find(i), b = Find(j);
                if (a != b) parent[Math.Max(a, b)] = Math.Min(a, b);
            }

            IEnumerable<KeyValuePair<string, string>> lang;
            try { lang = Lang.GetAllEntries(); } catch { lang = Array.Empty<KeyValuePair<string, string>>(); }
            var (phrases, materialCodes) = Materials(lang);

            for (int i = 0; i < n; i++)
            {
                string path = codes[i];
                int dash = path.IndexOf('-');
                // Without the mod: titaniumtools:pickaxehead-titanium joins the game's pickaxe heads.
                string family = (Stacks[i].Class == EnumItemClass.Block ? "b:" : "i:") + (dash > 0 ? path.Substring(0, dash) : path);
                // Attribute variants of one block (every clutter piece is game:clutter) are distinct items unless their names differ in one word only.
                // A code family alone is too broad (every clothes-* item), so it also needs the same last name word: pants with pants.
                string[] words = names[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 0) continue;
                string baseName = WithoutParen(names[i]);
                string norm = Norm(names[i], phrases), baseNorm = Norm(baseName, phrases);
                if (Stacks[i].Attributes == null || Stacks[i].Attributes.Count == 0)
                {
                    // "Falda (fasteners)" joins the other fasteners, but "(titanium)" would join a titanium helmet to titanium leg armor.
                    if (!norm.EndsWith("( " + Mat + " )", StringComparison.Ordinal)) Link("c:" + family + ">" + words[^1], i);
                    // Last word of the name without "(...)" and materials: "Board (Oak)" -> board, "Granite" -> any rock.
                    string[] baseWords = baseNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (baseWords.Length > 0) Link("c:" + family + ">" + baseWords[^1], i);
                }
                else
                {
                    // Material attributes ("Egg shelf (oak)", "Oak egg shelf"): names differing in exactly one word are variants.
                    // Raw words on purpose: with materials blanked, every two-word "<metal> <thing>" clutter piece would chain together.
                    for (int w = 0; w < words.Length && words.Length > 1; w++)
                        Link("a:" + Domains[i] + ":" + family + ":" + w + ":" + string.Join(" ", words.Take(w)) + "\u0001" + string.Join(" ", words.Skip(w + 1)), i);
                }
                // Materials of several words ("bald cypress", "tin bronze") and mods' own metals; only within the code family,
                // since across families a wood name is also a food ("walnut bar" would join "lead solder bar").
                Link("v:" + family + ">" + norm, i);
                Link("v:" + family + ">" + baseNorm, i);
                Link("n:" + names[i], i);
                // Same block, attributes differing only in material (Food Shelves: one eggshelf block, wood stored as an attribute;
                // vanilla crates: type "wood-oak"). Keys like "type" stay: every clutter piece is game:clutter with its own "type".
                if (Stacks[i].Attributes is TreeAttribute ta && ta.Count > 0) Link("m:" + KeyOf(Stacks[i]).Split('|')[0] + "|" + WithoutMaterials(ta, materialCodes), i);
                // "Egg shelf (bald cypress)" joins "Egg shelf".
                if (baseName != names[i]) Link("n:" + baseName, i);
            }

            groupOf = new int[n];
            groups.Clear();
            var idOfRoot = new Dictionary<int, int>();
            var members = new List<List<int>>();
            for (int i = 0; i < n; i++)
            {
                int root = Find(i);
                if (!idOfRoot.TryGetValue(root, out int g)) { idOfRoot[root] = g = members.Count; members.Add(new List<int>()); }
                groupOf[i] = g;
                members[g].Add(i);
            }
            foreach (List<int> m in members) groups.Add(m.ToArray());
        }

        /// <summary>Sorts indices in place by the given order; ties keep A-Z.</summary>
        public void Sort(List<int> hits, SortOrder order)
        {
            if (order == SortOrder.Name) { hits.Sort(); return; }
            int[] rank = RankFor(order);
            hits.Sort((a, b) => rank[a].CompareTo(rank[b]));
        }

        private int[] RankFor(SortOrder order)
        {
            if (ranks.TryGetValue(order, out int[] rank)) return rank;
            int n = Stacks.Length;
            var modPos = new Dictionary<string, int>();
            for (int m = 0; m < ModList.Count; m++) modPos[ModList[m].domain] = m;
            var idx = Enumerable.Range(0, n).ToArray();
            System.Comparison<int> cmp = order switch
            {
                SortOrder.Mod => (a, b) => modPos[Domains[a]].CompareTo(modPos[Domains[b]]),
                SortOrder.Id => (a, b) => string.CompareOrdinal(Domains[a] + ":" + codes[a], Domains[b] + ":" + codes[b]),
                SortOrder.Type => (a, b) => (Stacks[a].Class == EnumItemClass.Block ? 0 : 1).CompareTo(Stacks[b].Class == EnumItemClass.Block ? 0 : 1),
                _ => (a, b) => gameOrder[a].CompareTo(gameOrder[b]),
            };
            System.Array.Sort(idx, (a, b) => { int c = cmp(a, b); return c != 0 ? c : a.CompareTo(b); });
            rank = new int[n];
            for (int r = 0; r < n; r++) rank[idx[r]] = r;
            ranks[order] = rank;
            return rank;
        }

        private static readonly HashSet<string> MaterialKeys = new(StringComparer.OrdinalIgnoreCase)
            { "wood", "woodtype", "material", "materials", "metal", "rock", "stone", "color", "colour" };

        /// <summary>Attributes without material keys, material codes in values blanked: crate type "wood-oak" = "wood-birch".</summary>
        private static string WithoutMaterials(TreeAttribute ta, Regex materialCodes)
        {
            var copy = (TreeAttribute)ta.Clone();
            foreach (string k in ta.Keys) if (MaterialKeys.Contains(k)) copy.RemoveAttribute(k);
            string json;
            try { json = copy.ToJsonToken(); } catch { return null; }
            return materialCodes?.Replace(json, Mat) ?? json;
        }

        /// <summary>Stands for one material in a name or attribute value, so variants compare equal.</summary>
        private const string Mat = "\u0002";

        /// <summary>
        /// The game's own material names: lang entries material-* (metals, woods) and rock-*, mods' included
        /// (game:material-hadfieldsteel). Returns the lowercase names by first word, longest first, and a regex for their codes.
        /// </summary>
        private static (Dictionary<string, List<string[]>> phrases, Regex codes) Materials(IEnumerable<KeyValuePair<string, string>> lang)
        {
            var phrases = new Dictionary<string, List<string[]>>();
            var codeSet = new HashSet<string>();
            foreach (var (key, value) in lang)
            {
                if (key == null || string.IsNullOrWhiteSpace(value)) continue;
                string k = key.Substring(key.IndexOf(':') + 1);
                string code = k.StartsWith("material-", StringComparison.Ordinal) ? k.Substring(9) : k.StartsWith("rock-", StringComparison.Ordinal) ? k.Substring(5) : null;
                if (code == null) continue;
                if (code.Length >= 3 && code.All(char.IsLetterOrDigit)) codeSet.Add(code);
                string[] words = Words(value.ToLowerInvariant());
                if (words.Length == 0) continue;
                if (!phrases.TryGetValue(words[0], out List<string[]> list)) phrases[words[0]] = list = new List<string[]>();
                if (!list.Any(p => p.SequenceEqual(words))) list.Add(words);
            }
            foreach (List<string[]> list in phrases.Values) list.Sort((a, b) => b.Length.CompareTo(a.Length));
            Regex codes = codeSet.Count == 0 ? null
                : new Regex("(?<![a-z0-9])(?:" + string.Join("|", codeSet.OrderByDescending(c => c.Length).Select(Regex.Escape)) + ")(?![a-z0-9])", RegexOptions.CultureInvariant);
            return (phrases, codes);
        }

        /// <summary>Words of a lowercase name, brackets and commas as words of their own: "egg shelf (oak)" -> egg, shelf, (, oak, ).</summary>
        private static string[] Words(string s) => s.Replace("(", " ( ").Replace(")", " ) ").Replace(",", " , ").Split(' ', StringSplitOptions.RemoveEmptyEntries);

        /// <summary>The name with every material phrase replaced by one placeholder: "very aged oak planks" -> "\u0002 planks".</summary>
        private static string Norm(string name, Dictionary<string, List<string[]>> phrases)
        {
            string[] w = Words(name);
            var sb = new StringBuilder();
            bool lastWasMaterial = false;
            for (int k = 0; k < w.Length;)
            {
                int len = 0;
                if (phrases.TryGetValue(w[k], out List<string[]> candidates))
                    foreach (string[] p in candidates)
                    {
                        if (k + p.Length > w.Length) continue;
                        bool same = true;
                        for (int j = 1; j < p.Length && same; j++) same = w[k + j] == p[j];
                        if (same) { len = p.Length; break; }
                    }
                if (len > 0 && lastWasMaterial) { k += len; continue; } // "aged oak": one material
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(len > 0 ? Mat : w[k]);
                lastWasMaterial = len > 0;
                k += Math.Max(len, 1);
            }
            return sb.ToString();
        }

        /// <summary>"egg shelf (bald cypress)" -> "egg shelf"; other names unchanged.</summary>
        private static string WithoutParen(string name)
        {
            int paren = name.LastIndexOf(" (", StringComparison.Ordinal);
            return paren > 0 && name.EndsWith(")") ? name.Substring(0, paren) : name;
        }

        public int GroupOf(int i) => groupOf[i];

        /// <summary>
        /// List slots for sorted hits: one per variant group, at the group's first hit. A group with two or more hits is
        /// Closed, or Open and followed by all its hits as Members; a group with one hit is a plain Item.
        /// </summary>
        public static List<(int index, VariantSlot kind)> Collapse(List<int> hits, System.Func<int, int> groupOf, ISet<int> open)
        {
            var byGroup = new Dictionary<int, List<int>>();
            foreach (int i in hits)
            {
                if (!byGroup.TryGetValue(groupOf(i), out List<int> m)) byGroup[groupOf(i)] = m = new List<int>();
                m.Add(i);
            }
            var result = new List<(int, VariantSlot)>();
            foreach (int i in hits)
            {
                int g = groupOf(i);
                List<int> m = byGroup[g];
                if (m[0] != i) continue;
                if (m.Count == 1) { result.Add((i, VariantSlot.Item)); continue; }
                bool isOpen = open.Contains(g);
                result.Add((i, isOpen ? VariantSlot.Open : VariantSlot.Closed));
                if (isOpen) foreach (int j in m) result.Add((j, VariantSlot.Member));
            }
            return result;
        }

        /// <summary>Checks name blanking and slot collapsing on fixed data. Null when fine, else what failed.</summary>
        public static string GroupingSelfCheck()
        {
            var (phrases, codes) = Materials(new Dictionary<string, string>
            {
                ["game:material-copper"] = "Copper", ["game:material-tinbronze"] = "Tin bronze", ["game:material-tin"] = "Tin",
                ["game:material-aged"] = "Aged", ["game:material-veryaged"] = "Very aged", ["game:material-oak"] = "Oak",
                ["game:material-baldcypress"] = "Bald cypress", ["game:rock-granite"] = "Granite", ["game:item-axe"] = "Axe"
            });
            (string name, string want)[] names =
            {
                ("tin bronze pickaxe head", Mat + " pickaxe head"), ("copper pickaxe head", Mat + " pickaxe head"),
                ("tin can", Mat + " can"), ("very aged oak planks", Mat + " planks"), ("aged oak planks", Mat + " planks"),
                ("egg shelf (bald cypress)", "egg shelf ( " + Mat + " )"), ("coppery axe", "coppery axe"), ("granite", Mat), ("axe", "axe")
            };
            foreach (var (name, want) in names)
                if (Norm(name, phrases) != want) return $"Norm(\"{name}\") = \"{Norm(name, phrases)}\"";
            string attrs = codes?.Replace("{ type: \"wood-baldcypress\", lidState: \"closed\", oakum: \"oak\" }", Mat);
            if (attrs != "{ type: \"wood-" + Mat + "\", lidState: \"closed\", oakum: \"" + Mat + "\" }") return "attribute codes: " + attrs;

            // Groups: 0 = {10, 11, 12}, 1 = {20}. Hits sorted 11, 20, 10, 12.
            System.Func<int, int> g = i => i / 10 - 1;
            var hits = new List<int> { 11, 20, 10, 12 };
            string closed = string.Join(",", Collapse(hits, g, new HashSet<int>()));
            if (closed != "(11, Closed),(20, Item)") return "closed: " + closed;
            string open = string.Join(",", Collapse(hits, g, new HashSet<int> { 0 }));
            if (open != "(11, Open),(11, Member),(10, Member),(12, Member),(20, Item)") return "open: " + open;
            return null;
        }

        /// <summary>Writes every stack with its variant group, group size, code, name and attributes (for the .jeidump command).</summary>
        public void Dump(string path)
        {
            var sb = new StringBuilder("index\tgroup\tsize\tkey\tname\n");
            for (int i = 0; i < Stacks.Length; i++)
                sb.Append(i).Append('\t').Append(groupOf[i]).Append('\t').Append(groups[groupOf[i]].Length).Append('\t').Append(KeyOf(Stacks[i])).Append('\t').Append(names[i]).Append('\n');
            System.IO.File.WriteAllText(path, sb.ToString());
        }

        public bool HasRecipe(int i) => hasRecipe == null || hasRecipe[i];

        /// <summary>Marks the stack (and its key's stack) as having a recipe, for recipes added through the API.</summary>
        public void MarkHasRecipe(ItemStack s)
        {
            int i = IndexOf(s);
            if (i >= 0 && hasRecipe != null) hasRecipe[i] = true;
        }

        /// <summary>
        /// All variants of the stack's group in list order (just the stack itself when it has none or is unknown).
        /// withRecipeOnly drops variants without a recipe, always keeping the stack itself.
        /// </summary>
        public ItemStack[] VariantsOf(ItemStack s, bool withRecipeOnly = false)
        {
            int i = IndexOf(s);
            if (i < 0) return new[] { s };
            return groups[groupOf[i]].Where(j => j == i || !withRecipeOnly || HasRecipe(j)).Select(j => Stacks[j]).ToArray();
        }

        public static string SafeName(ItemStack s)
        {
            try { return s.GetName() ?? ""; }
            catch { return s.Collectible?.Code?.ToString() ?? ""; }
        }

        /// <summary>Stable text key for a stack (bookmarks, history): item/block, code and attributes.</summary>
        public static string KeyOf(ItemStack s)
        {
            if (s?.Collectible?.Code == null) return null;
            string attrs = "";
            if (s.Attributes is TreeAttribute ta && ta.Count > 0)
            {
                try { attrs = ta.ToJsonToken(); } catch { }
            }
            return (s.Class == EnumItemClass.Block ? "b:" : "i:") + s.Collectible.Code + (attrs.Length > 0 ? "|" + attrs : "");
        }

        /// <summary>Index into <see cref="Stacks"/> for a key, falling back to the plain code if the variant is gone. -1 if unknown.</summary>
        public int IndexOfKey(string key)
        {
            if (key == null) return -1;
            if (byKey.TryGetValue(key, out int i)) return i;
            string code = key.Length > 2 ? key.Substring(2) : key;
            int bar = code.IndexOf('|');
            if (bar >= 0) code = code.Substring(0, bar);
            return byCode.TryGetValue(code, out i) ? i : -1;
        }

        public int IndexOf(ItemStack s) => IndexOfKey(KeyOf(s));

        private static readonly Regex Markup = new("<[^>]*>", RegexOptions.Compiled);

        /// <summary>Tooltip index progress, 0..1. Below 1 while it is still being built in the background.</summary>
        public float TooltipProgress => tooltips == null ? 0 : tooltipsDone / (float)Math.Max(1, Stacks.Length);

        /// <summary>Raised on the main thread once every tooltip is indexed, so a # search can refresh.</summary>
        public event Action TooltipsReady;

        /// <summary>
        /// Starts building tooltip text (# search). GetHeldItemInfo for every stack takes seconds with many mods,
        /// so it runs a few milliseconds per game tick instead of freezing the first search.
        /// </summary>
        private void EnsureTooltips()
        {
            if (tooltips != null) return;
            tooltips = new string[Stacks.Length];
            tooltipTick = capi.Event.RegisterGameTickListener(_ => BuildTooltipsStep(), 20);
        }

        private void BuildTooltipsStep()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var sb = new StringBuilder();
            while (tooltipsDone < Stacks.Length && sw.ElapsedMilliseconds < 4)
            {
                int i = tooltipsDone++;
                sb.Clear();
                try { Stacks[i].Collectible.GetHeldItemInfo(new DummySlot(Stacks[i]), sb, capi.World, false); } catch { }
                tooltips[i] = Markup.Replace(sb.ToString(), " ").ToLowerInvariant();
            }
            if (tooltipsDone < Stacks.Length) return;
            capi.Event.UnregisterGameTickListener(tooltipTick);
            TooltipsReady?.Invoke();
        }

        private static readonly HashSet<EnumTool> Weapons = new() { EnumTool.Sword, EnumTool.Spear, EnumTool.Bow, EnumTool.Sling, EnumTool.Club, EnumTool.Crossbow, EnumTool.Firearm, EnumTool.Halberd, EnumTool.Mace, EnumTool.Javelin, EnumTool.Polearm, EnumTool.Poleaxe, EnumTool.Warhammer, EnumTool.Axe };

        /// <summary>Tag names plus derived categories for $ search: block/item, tool type, weapon, food category, liquid, creative tabs.</summary>
        private void EnsureCategories()
        {
            if (categories != null) return;
            var arr = new string[Stacks.Length];
            var sb = new StringBuilder();
            for (int i = 0; i < Stacks.Length; i++)
            {
                ItemStack s = Stacks[i];
                CollectibleObject c = s.Collectible;
                sb.Clear().Append(s.Class == EnumItemClass.Block ? "block " : "item ");
                try
                {
                    if (c.Tool is EnumTool tool)
                    {
                        sb.Append("tool ").Append(tool.ToString().ToLowerInvariant()).Append(' ');
                        if (Weapons.Contains(tool)) sb.Append("weapon ");
                    }
                    if (c.NutritionProps != null) sb.Append("food ").Append(c.NutritionProps.FoodCategory.ToString().ToLowerInvariant()).Append(' ');
                    if (c.MatterState == EnumMatterState.Liquid) sb.Append("liquid ");
                    if (c.Attributes?["protectionModifiers"].Exists == true) sb.Append("armor ");
                    if (c.CreativeInventoryTabs != null) foreach (string tab in c.CreativeInventoryTabs) sb.Append(tab.ToLowerInvariant()).Append(' ');
                    foreach (string tag in capi.CollectibleTagRegistry.SlowEnumerateTagNames(c.GetTags(s))) sb.Append(tag.ToLowerInvariant()).Append(' ');
                }
                catch { }
                arr[i] = sb.ToString();
            }
            categories = arr;
        }

        /// <summary>
        /// JEI-style search, same prefixes as JEI. Space separated terms must all match, in any order. <c>"two words"</c> matches
        /// the phrase, <c>@mod</c> mod id/name, <c>#text</c> tooltip, <c>$tag</c> tag or category, <c>&amp;code</c> item code, <c>-term</c> excludes,
        /// and <c>a | b</c> matches either side. Only indices passing <paramref name="pre"/> are returned.
        /// </summary>
        public List<int> Filter(string query, System.Func<int, bool> pre = null, IEnumerable<int> subset = null)
        {
            List<List<string>> alternatives = Parse(query);
            if (alternatives.Any(a => a.Any(t => t.TrimStart('-').StartsWith("#")))) EnsureTooltips();
            if (alternatives.Any(a => a.Any(t => t.TrimStart('-').StartsWith("$")))) EnsureCategories();

            var result = new List<int>();
            IEnumerable<int> candidates = subset ?? Enumerable.Range(0, Stacks.Length);
            foreach (int i in candidates)
            {
                if (i < 0 || i >= Stacks.Length || (pre != null && !pre(i))) continue;
                if (alternatives.Count == 0 || alternatives.Any(terms => MatchesAll(i, terms))) result.Add(i);
            }
            return result;
        }

        /// <summary>Splits on | (outside quotes) into alternatives, each a list of lowercase terms with quotes removed.</summary>
        public static List<List<string>> Parse(string query)
        {
            var alts = new List<List<string>>();
            var cur = new List<string>();
            var tok = new StringBuilder();
            bool quoted = false;
            void EndToken()
            {
                if (tok.Length > 0)
                {
                    string t = tok.ToString();
                    if (t != "-" && t != "@" && t != "#" && t != "$" && t != "&") cur.Add(t);
                }
                tok.Clear();
            }

            foreach (char ch in (query ?? "").ToLowerInvariant())
            {
                if (ch == '"') { quoted = !quoted; continue; }
                if (!quoted && char.IsWhiteSpace(ch)) { EndToken(); continue; }
                if (!quoted && ch == '|')
                {
                    EndToken();
                    if (cur.Count > 0) alts.Add(cur);
                    cur = new List<string>();
                    continue;
                }
                tok.Append(ch);
            }
            EndToken();
            if (cur.Count > 0) alts.Add(cur);
            return alts;
        }

        private bool MatchesAll(int i, List<string> terms)
        {
            foreach (string raw in terms)
            {
                bool neg = raw.Length > 1 && raw[0] == '-';
                string t = neg ? raw.Substring(1) : raw;
                bool hit;
                if (t.Length > 1 && t[0] == '@') hit = mods[i].Contains(t.Substring(1), StringComparison.Ordinal);
                else if (t.Length > 1 && t[0] == '&') hit = codes[i].Contains(t.Substring(1), StringComparison.Ordinal);
                else if (t.Length > 1 && t[0] == '$') hit = categories[i].Contains(t.Substring(1), StringComparison.Ordinal);
                else if (t.Length > 1 && t[0] == '#') hit = (tooltips[i]?.Contains(t.Substring(1), StringComparison.Ordinal) ?? false) || names[i].Contains(t.Substring(1), StringComparison.Ordinal);
                else hit = names[i].Contains(t, StringComparison.Ordinal);
                if (hit == neg) return false;
            }
            return true;
        }

        /// <summary>First stack whose code path starts with any of the prefixes (game domain first), or null.</summary>
        public ItemStack FindByCodePrefix(params string[] prefixes)
        {
            foreach (string p in prefixes)
            {
                for (int i = 0; i < Stacks.Length; i++)
                    if (Domains[i] == "game" && codes[i].StartsWith(p, StringComparison.Ordinal)) return Stacks[i];
            }
            return null;
        }
    }
}
