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
        private string[] tooltips;
        private readonly Dictionary<string, int> byKey = new();
        private readonly Dictionary<string, int> byCode = new();
        private readonly ICoreClientAPI capi;

        /// <summary>Mod domains that contribute at least one stack, with display names, sorted by name. "game" first.</summary>
        public readonly List<(string domain, string name)> ModList = new();

        private bool[] hasRecipe;

        public ItemIndex(ICoreClientAPI capi)
        {
            this.capi = capi;
            // The survival handbook already builds this list at LevelFinalize; reuse it instead of a second pass.
            Stacks = ObjectCacheUtil.TryGet<ItemStack[]>(capi, "handbookallstacks") ?? BuildStacks(capi);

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
                names[i] = SafeName(s).ToLowerInvariant();
                codes[i] = (code?.Path ?? "").ToLowerInvariant();
                string domain = code?.Domain ?? "game";
                Domains[i] = domain;
                mods[i] = domain + " " + (modNames.TryGetValue(domain, out string n) ? n.ToLowerInvariant() : "");
                byKey.TryAdd(KeyOf(s), i);
                if (code != null) byCode.TryAdd(code.ToString(), i);
                domainsSeen.Add(domain);
            }

            foreach (string d in domainsSeen)
            {
                string name = d == "game" ? "Vintage Story" : modNames.TryGetValue(d, out string n) ? n : d;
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

        /// <summary>Precomputes which stacks have at least one recipe, so the "has recipe" filter costs one array lookup.</summary>
        public void SetHasRecipe(System.Func<ItemStack, bool> has)
        {
            var flags = new bool[Stacks.Length];
            for (int i = 0; i < Stacks.Length; i++) flags[i] = has(Stacks[i]);
            hasRecipe = flags;
        }

        public bool HasRecipe(int i) => hasRecipe == null || hasRecipe[i];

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

        private void EnsureTooltips()
        {
            if (tooltips != null) return;
            var tags = new Regex("<[^>]*>", RegexOptions.Compiled);
            var arr = new string[Stacks.Length];
            var sb = new StringBuilder();
            for (int i = 0; i < Stacks.Length; i++)
            {
                sb.Clear();
                try { Stacks[i].Collectible.GetHeldItemInfo(new DummySlot(Stacks[i]), sb, capi.World, false); } catch { }
                arr[i] = tags.Replace(sb.ToString(), " ").ToLowerInvariant();
            }
            tooltips = arr;
        }

        /// <summary>
        /// JEI-style search. Space separated terms must all match, in any order. <c>"two words"</c> matches the phrase,
        /// <c>@mod</c> mod id/name, <c>#code</c> item code, <c>$text</c> tooltip, <c>-term</c> excludes,
        /// and <c>a | b</c> matches either side. Only indices passing <paramref name="pre"/> are returned.
        /// </summary>
        public List<int> Filter(string query, System.Func<int, bool> pre = null, IEnumerable<int> subset = null)
        {
            List<List<string>> alternatives = Parse(query);
            if (alternatives.Any(a => a.Any(t => t.TrimStart('-').StartsWith("$")))) EnsureTooltips();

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
                    if (t != "-" && t != "@" && t != "#" && t != "$") cur.Add(t);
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
                else if (t.Length > 1 && t[0] == '#') hit = codes[i].Contains(t.Substring(1), StringComparison.Ordinal);
                else if (t.Length > 1 && t[0] == '$') hit = tooltips[i].Contains(t.Substring(1), StringComparison.Ordinal) || names[i].Contains(t.Substring(1), StringComparison.Ordinal);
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
