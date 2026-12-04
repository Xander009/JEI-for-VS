using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Util;

namespace JeiForVS
{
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
            // Alphabetical by display name, item code as tie-breaker. Sorted into a new array: the source is the handbook's shared cache.
            var sorted = source
                .Select((s, at) => (stack: s, name: SafeName(s), at))
                .OrderBy(p => p.name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(p => p.stack.Collectible?.Code?.ToString(), StringComparer.Ordinal)
                .ToArray();
            // Own copies at stack size 1: the list shows no stack counts, and the handbook cache stays untouched.
            Stacks = sorted.Select(p => { ItemStack c = p.stack.Clone(); c.StackSize = 1; return c; }).ToArray();
            gameOrder = sorted.Select(p => p.at).ToArray();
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
                names[i] = sorted[i].name.ToLowerInvariant();
                codes[i] = (code?.Path ?? "").ToLowerInvariant();
                string domain = code?.Domain ?? "game";
                Domains[i] = domain;
                mods[i] = domain + " " + (modNames.TryGetValue(domain, out string n) ? n.ToLowerInvariant() : "");
                byKey.TryAdd(KeyOf(s), i);
                if (code != null) byCode.TryAdd(code.ToString(), i);
                domainsSeen.Add(domain);
            }

            long tKeys = sw.ElapsedMilliseconds;
            BuildGroups();
            Timing = $"stacks {tSource} ms ({(cached ? "handbook cache" : "built")}), names + sort {tSort - tSource} ms, keys {tKeys - tSort} ms, groups {sw.ElapsedMilliseconds - tKeys} ms";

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

        /// <summary>Precomputes which stacks have a recipe, so the "has recipe" filter is one array lookup.</summary>
        public void AttachRecipes(System.Func<ItemStack, bool> has)
        {
            var flags = new bool[Stacks.Length];
            for (int i = 0; i < Stacks.Length; i++) flags[i] = has(Stacks[i]);
            hasRecipe = flags;
        }

        /// <summary>
        /// Stacks join one group when they share the code family (mod + item/block + first code part; only for stacks
        /// without attributes) and the last name word ("red carpet", "blue carpet"), the code family and a name differing
        /// in one word only (stacks with attributes, e.g. wood types), or the exact display name.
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

            for (int i = 0; i < n; i++)
            {
                string path = codes[i];
                int dash = path.IndexOf('-');
                string family = Domains[i] + ":" + (Stacks[i].Class == EnumItemClass.Block ? "b:" : "i:") + (dash > 0 ? path.Substring(0, dash) : path);
                // Attribute variants of one block (every clutter piece is game:clutter) are distinct items unless their names differ in one word only.
                // A code family alone is too broad (every clothes-* item), so it also needs the same last name word: pants with pants.
                string[] words = names[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 0) continue;
                if (Stacks[i].Attributes == null || Stacks[i].Attributes.Count == 0) Link("c:" + family + ">" + words[^1], i);
                else
                {
                    // Material attributes ("Egg shelf (oak)", "Oak egg shelf"): names differing in exactly one word are variants.
                    for (int w = 0; w < words.Length && words.Length > 1; w++)
                        Link("a:" + family + ":" + w + ":" + string.Join(" ", words.Take(w)) + "\u0001" + string.Join(" ", words.Skip(w + 1)), i);
                }
                Link("n:" + names[i], i);
                // Same block, attributes differing only in material (Food Shelves: one eggshelf block, wood stored as an attribute).
                // Keys like "type" stay: every clutter piece is game:clutter with its own "type".
                if (Stacks[i].Attributes is TreeAttribute ta && ta.Count > 0) Link("m:" + KeyOf(Stacks[i]).Split('|')[0] + "|" + WithoutMaterials(ta), i);
                // "Egg shelf (bald cypress)" joins "Egg shelf": materials can be several words, so the one-word rule misses them.
                int paren = names[i].LastIndexOf(" (", StringComparison.Ordinal);
                if (paren > 0 && names[i].EndsWith(")")) Link("n:" + names[i].Substring(0, paren), i);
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

        private static string WithoutMaterials(TreeAttribute ta)
        {
            var copy = (TreeAttribute)ta.Clone();
            foreach (string k in ta.Keys) if (MaterialKeys.Contains(k)) copy.RemoveAttribute(k);
            try { return copy.ToJsonToken(); } catch { return null; }
        }

        /// <summary>Writes every stack with its variant group, code, name and attributes (for the .jeidump command).</summary>
        public void Dump(string path)
        {
            var sb = new StringBuilder("index\tgroup\tkey\tname\n");
            for (int i = 0; i < Stacks.Length; i++)
                sb.Append(i).Append('\t').Append(groupOf[i]).Append('\t').Append(KeyOf(Stacks[i])).Append('\t').Append(names[i]).Append('\n');
            System.IO.File.WriteAllText(path, sb.ToString());
        }

        public bool HasRecipe(int i) => hasRecipe == null || hasRecipe[i];

        /// <summary>Marks the stack (and its key's stack) as having a recipe, for recipes added through the API.</summary>
        public void MarkHasRecipe(ItemStack s)
        {
            int i = IndexOf(s);
            if (i >= 0 && hasRecipe != null) hasRecipe[i] = true;
        }

        /// <summary>Keeps the first hit of each variant group, so a group takes one slot showing the variant that matched.</summary>
        public List<int> CollapseVariants(List<int> hits)
        {
            var seen = new HashSet<int>();
            var result = new List<int>();
            foreach (int i in hits) if (seen.Add(groupOf[i])) result.Add(i);
            return result;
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
