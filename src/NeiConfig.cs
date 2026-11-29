namespace NeiForVS
{
    public class NeiConfig
    {
        // H / Shift+H open this mod instead of the vanilla handbook.
        public bool ReplaceHandbook = true;

        // Open the item list automatically whenever the inventory opens (toggle in game with Ctrl+O).
        public bool ShowWithInventory = true;

        // Item list shows only items that have at least one recipe (toggle with the "Craftable" button).
        public bool CraftableOnly = false;

        // Upper limit for item list columns; the real count also depends on free screen space.
        public int MaxColumns = 10;

        // How often wildcard ingredients cycle through their variants, in ms.
        public int CycleMs = 1000;

        public void Sanitize()
        {
            if (MaxColumns < 3) MaxColumns = 3;
            if (MaxColumns > 20) MaxColumns = 20;
            if (CycleMs < 200) CycleMs = 200;
        }
    }
}
