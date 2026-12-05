using Vintagestory.API.Config;

namespace JeiForVS
{
    public static class L
    {
        private static readonly System.Collections.Generic.Dictionary<string, string> translated = new();
        private static string translatedLocale;

        public static string T(string english)
        {
            if (translatedLocale != Lang.CurrentLocale) { translated.Clear(); translatedLocale = Lang.CurrentLocale; }
            if (translated.TryGetValue(english, out string t)) return t;
            return translated[english] = Exact("jeiforvs:" + Key(english)) ?? english;
        }

        public static string Exact(string key)
        {
            if (key.IndexOf(':') < 0) key = "game:" + key;
            return Raw(Lang.CurrentLocale, key) ?? (Lang.DefaultLocale != Lang.CurrentLocale ? Raw(Lang.DefaultLocale, key) : null);
        }

        private static string Raw(string locale, string key)
        {
            if (locale == null || !Lang.AvailableLanguages.TryGetValue(locale, out ITranslationService service)) return null;
            try { return service.GetAllEntries()?.TryGetValue(key, out string text) == true ? text : null; }
            catch { return null; }
        }

        public static string F(string english, params object[] args)
        {
            try { return string.Format(T(english), args); }
            catch (System.FormatException) { return string.Format(english, args); }
        }

        public static string Cat(string category) => T(category);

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
