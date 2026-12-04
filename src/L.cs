using Vintagestory.API.Config;

namespace JeiForVS
{
    /// <summary>
    /// Translation by source text: the English string is the fallback, its key is derived from it (see <see cref="Key"/>),
    /// so assets/jeiforvs/lang/en.json is generated from the code (tools/gen_lang.py) and other languages copy its keys.
    /// </summary>
    public static class L
    {
        public static string T(string english) => Lang.GetIfExists("jeiforvs:" + Key(english)) ?? english;

        /// <summary>Like string.Format, with {0}.. placeholders, on the translated pattern.</summary>
        public static string F(string english, params object[] args)
        {
            try { return string.Format(T(english), args); }
            catch (System.FormatException) { return string.Format(english, args); } // broken translation: fall back
        }

        /// <summary>Recipe category names stay English internally (they are lookup keys); translated for display only.</summary>
        public static string Cat(string category) => T(category);

        /// <summary>
        /// Up to 6 lowercase words of the text plus an FNV-1a hash of all of it, e.g. "shows-recipes-a1b2c3d4".
        /// tools/gen_lang.py must compute the same key.
        /// </summary>
        public static string Key(string english)
        {
            uint h = 2166136261;
            foreach (char ch in english) { h ^= ch; h *= 16777619; }
            var words = new System.Collections.Generic.List<string>();
            var cur = new System.Text.StringBuilder();
            foreach (char ch in english.ToLowerInvariant())
            {
                if (ch >= 'a' && ch <= 'z' || ch >= '0' && ch <= '9') { cur.Append(ch); continue; }
                if (cur.Length > 0 && words.Count < 6) words.Add(cur.ToString());
                cur.Clear();
            }
            if (cur.Length > 0 && words.Count < 6) words.Add(cur.ToString());
            return string.Join("-", words) + "-" + h.ToString("x8");
        }
    }
}
