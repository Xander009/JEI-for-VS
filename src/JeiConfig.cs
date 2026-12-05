using System.Collections.Generic;

namespace JeiForVS
{
    public enum ItemFilter { All, HasRecipe, CraftableNow }

    public enum SortOrder { Name, Mod, Id, Type, Game }

    public class JeiConfig
    {
        public bool HandbookOpensJei = false;

        public bool ShowWithInventory = true;

        public ItemFilter Filter = ItemFilter.All;

        public SortOrder Sort = SortOrder.Name;

        public int MaxColumns = 10;

        public int CycleMs = 1000;

        public int StorageRadius = 20;

        public bool HoverPreview = true;
        public int HoverPreviewMs = 400;

        public bool CheatMode = false;

        public List<string> Bookmarks = new();

        public List<string> History = new();
        public int HistorySize = 50;

        public List<string> Hidden = new();

        public bool HighlightMatches = true;

        public void Sanitize()
        {
            if (MaxColumns < 3) MaxColumns = 3;
            if (MaxColumns > 20) MaxColumns = 20;
            if (CycleMs < 200) CycleMs = 200;
            if (StorageRadius < 0) StorageRadius = 0;
            if (StorageRadius > 64) StorageRadius = 64;
            if (HoverPreviewMs < 100) HoverPreviewMs = 100;
            if (HistorySize < 0) HistorySize = 0;
            if (!System.Enum.IsDefined(Sort)) Sort = SortOrder.Name;
            if (!System.Enum.IsDefined(Filter)) Filter = ItemFilter.All;
            Bookmarks ??= new();
            History ??= new();
            Hidden ??= new();
            if (History.Count > HistorySize) History.RemoveRange(HistorySize, History.Count - HistorySize);
        }
    }
}
