using Vintagestory.API.Config;

namespace JeiForVS
{
    /// <summary>
    /// Translation by source text: the English string is the fallback, its key is derived from it (see <see cref="Key"/>),
    /// so assets/jeiforvs/lang/en.json is generated from the code (tools/gen_lang.py) and other languages copy its keys.
    /// </summary>
    public static class L
    {
        private static readonly System.Collections.Generic.Dictionary<string, string> translated = new();
        private static string translatedLocale;

        /// <summary>Cached per language: list and recipe indexing ask for the same few texts tens of thousands of times.</summary>
        public static string T(string english)
        {
            if (translatedLocale != Lang.CurrentLocale) { translated.Clear(); translatedLocale = Lang.CurrentLocale; }
            if (translated.TryGetValue(english, out string t)) return t;
            return translated[english] = Exact("jeiforvs:" + Key(english)) ?? english;
        }

        /// <summary>
        /// The exact translation of a key, unformatted: the current language's, else the default language's. Lang.GetIfExists
        /// also returns exact entries only, but on a miss first tests the key against every wildcard and regex key (thousands
        /// in a big pack), and it formats the text without arguments: each JEI pattern with a {0} threw inside the game and
        /// logged an error and a warning (36000 per load in a big pack, most of the old load time).
        /// </summary>
        public static string Exact(string key)
        {
            if (key.IndexOf(':') < 0) key = "game:" + key; // as Lang does
            return Raw(Lang.CurrentLocale, key) ?? (Lang.DefaultLocale != Lang.CurrentLocale ? Raw(Lang.DefaultLocale, key) : null);
        }

        private static string Raw(string locale, string key)
        {
            if (locale == null || !Lang.AvailableLanguages.TryGetValue(locale, out ITranslationService service)) return null;
            try { return service.GetAllEntries()?.TryGetValue(key, out string text) == true ? text : null; }
            catch { return null; }
        }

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
