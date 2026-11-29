using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Util;

namespace NeiForVS
{
    /// <summary>
    /// Every displayable stack plus pre-lowercased search keys. Built once at world load, so
    /// opening the list and typing never touches GetName() or the collectible registry.
    /// </summary>
    public class ItemIndex
    {
        public readonly ItemStack[] Stacks;
        private readonly string[] names;
        private readonly string[] codes;
        private readonly string[] mods;

        private bool[] craftable;
        private string lastQuery;
        private bool lastCraftableOnly;
        private List<int> lastResult;

        public ItemIndex(ICoreClientAPI capi)
        {
            // The survival handbook already builds this list at LevelFinalize; reuse it instead of a second pass.
            Stacks = ObjectCacheUtil.TryGet<ItemStack[]>(capi, "handbookallstacks") ?? BuildStacks(capi);

            var modNames = new Dictionary<string, string>();
            foreach (Mod mod in capi.ModLoader.Mods)
            {
                if (mod?.Info?.ModID != null) modNames[mod.Info.ModID] = (mod.Info.Name ?? "").ToLowerInvariant();
            }

            names = new string[Stacks.Length];
            codes = new string[Stacks.Length];
            mods = new string[Stacks.Length];
            for (int i = 0; i < Stacks.Length; i++)
            {
                ItemStack s = Stacks[i];
                AssetLocation code = s.Collectible?.Code;
                names[i] = SafeName(s).ToLowerInvariant();
                codes[i] = (code?.Path ?? "").ToLowerInvariant();
                string domain = code?.Domain ?? "game";
                mods[i] = domain + " " + (modNames.TryGetValue(domain, out string n) ? n : "");
            }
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

        /// <summary>Precomputes which stacks have at least one recipe, so the "craftable only" filter costs one array lookup.</summary>
        public void SetCraftable(System.Func<ItemStack, bool> hasRecipe)
        {
            var flags = new bool[Stacks.Length];
            for (int i = 0; i < Stacks.Length; i++) flags[i] = hasRecipe(Stacks[i]);
            craftable = flags;
            lastResult = null;
        }

        public static string SafeName(ItemStack s)
        {
            try { return s.GetName() ?? ""; }
            catch { return s.Collectible?.Code?.ToString() ?? ""; }
        }

        /// <summary>
        /// Space separated terms, all must match. "@mod" matches mod id/name, "#text" matches the item code,
        /// "-term" excludes. Returns indices into <see cref="Stacks"/>.
        /// </summary>
        public List<int> Filter(string query, bool craftableOnly = false)
        {
            query = (query ?? "").Trim().ToLowerInvariant();
            craftableOnly &= craftable != null;
            if (query == lastQuery && craftableOnly == lastCraftableOnly && lastResult != null) return lastResult;

            string[] terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var result = new List<int>();

            // Typing more characters can only narrow the result (without exclusions), so filter the previous hits.
            bool narrow = lastResult != null && craftableOnly == lastCraftableOnly && !string.IsNullOrEmpty(lastQuery)
                && query.StartsWith(lastQuery, StringComparison.Ordinal) && query.IndexOf('-') < 0;

            if (narrow)
            {
                foreach (int i in lastResult) if (MatchesAll(i, terms)) result.Add(i);
            }
            else
            {
                for (int i = 0; i < Stacks.Length; i++)
                    if ((!craftableOnly || craftable[i]) && MatchesAll(i, terms)) result.Add(i);
            }

            lastQuery = query;
            lastCraftableOnly = craftableOnly;
            lastResult = result;
            return result;
        }

        private bool MatchesAll(int i, string[] terms)
        {
            foreach (string raw in terms)
            {
                bool neg = raw.Length > 1 && raw[0] == '-';
                string t = neg ? raw.Substring(1) : raw;
                bool hit;
                if (t[0] == '@') hit = mods[i].Contains(t.Substring(1), StringComparison.Ordinal);
                else if (t[0] == '#') hit = codes[i].Contains(t.Substring(1), StringComparison.Ordinal);
                else hit = names[i].Contains(t, StringComparison.Ordinal);
                if (hit == neg) return false;
            }
            return true;
        }
    }
}
