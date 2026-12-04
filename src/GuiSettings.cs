using System;
using Vintagestory.API.Client;

namespace JeiForVS
{
    /// <summary>In-game editor for the common config keys ("..." button in the item list, or .jeiconfig).</summary>
    public class GuiSettings : GuiDialog
    {
        private readonly JeiSystem jei;

        public GuiSettings(ICoreClientAPI capi, JeiSystem jei) : base(capi) { this.jei = jei; }

        public override string ToggleKeyCombinationCode => null;

        private static readonly (string key, string label, string help)[] Switches =
        {
            ("ShowWithInventory", L.T("Open with the inventory"), L.T("Ctrl+O toggles this too.")),
            ("HandbookOpensJei", L.T("H opens JEI (not the handbook)"), L.T("Takes effect after rejoining the world.")),
            ("HoverPreview", L.T("Recipe preview on hover"), L.T("Shift+wheel cycles recipes.")),
            ("HighlightMatches", L.T("Tint search matches in your inventory"), ""),
        };

        private static readonly (string key, string label, string help)[] Numbers =
        {
            ("StorageRadius", L.T("Nearby storage radius (blocks, 0 = off)"), L.T("On servers only containers you opened count.")),
            ("MaxColumns", L.T("Max item list columns"), "3-20"),
            ("CycleMs", L.T("Ingredient cycle time (ms)"), L.T("Hold Shift to pause.")),
            ("HoverPreviewMs", L.T("Hover preview delay (ms)"), ""),
        };

        public override void OnGuiOpened()
        {
            Compose();
            base.OnGuiOpened();
        }

        private void Compose()
        {
            JeiConfig cfg = jei.Config;
            ElementBounds bg = ElementBounds.Fill.WithFixedPadding(GuiStyle.ElementToDialogPadding);
            bg.BothSizing = ElementSizing.FitToChildren;
            ElementBounds dialog = ElementStdBounds.AutosizedMainDialog.WithAlignment(EnumDialogArea.CenterMiddle);
            CairoFont font = CairoFont.WhiteSmallText();
            CairoFont small = CairoFont.WhiteDetailText();

            GuiComposer c = capi.Gui.CreateCompo("jeiforvs-settings", dialog)
                .AddShadedDialogBG(bg)
                .AddDialogTitleBar(L.T("JEI settings"), () => TryClose())
                .BeginChildElements(bg);
            double y = 35;
            foreach (var (key, label, help) in Switches)
            {
                ElementBounds sw = ElementBounds.Fixed(0, y, 30, 30), lb = ElementBounds.Fixed(40, y + 5, 330, 24);
                bg.WithChildren(sw, lb);
                c.AddSwitch(on => Set(key, on), sw, key).AddStaticText(label, font, lb);
                if (help.Length > 0) c.AddHoverText(help, small, 250, lb);
                y += 36;
            }
            foreach (var (key, label, help) in Numbers)
            {
                ElementBounds lb = ElementBounds.Fixed(0, y + 5, 290, 24), nb = ElementBounds.Fixed(300, y, 70, 28);
                bg.WithChildren(lb, nb);
                c.AddStaticText(label, font, lb).AddNumberInput(nb, text => SetNumber(key, text), CairoFont.TextInput(), key);
                if (help.Length > 0) c.AddHoverText(help, small, 250, lb);
                y += 36;
            }
            ElementBounds done = ElementBounds.Fixed(270, y + 6, 100, 26);
            bg.WithChildren(done);
            c.AddSmallButton(L.T("Done"), () => { TryClose(); return true; }, done);
            SingleComposer?.Dispose();
            SingleComposer = c.EndChildElements().Compose();

            foreach (var (key, _, _) in Switches) SingleComposer.GetSwitch(key).On = (bool)typeof(JeiConfig).GetField(key).GetValue(cfg);
            foreach (var (key, _, _) in Numbers) SingleComposer.GetNumberInput(key).SetValue((int)typeof(JeiConfig).GetField(key).GetValue(cfg));
        }

        private void Set(string key, bool on) => typeof(JeiConfig).GetField(key).SetValue(jei.Config, on);

        private void SetNumber(string key, string text)
        {
            if (int.TryParse(text, out int n)) typeof(JeiConfig).GetField(key).SetValue(jei.Config, n);
        }

        public override void OnGuiClosed()
        {
            base.OnGuiClosed();
            jei.Config.Sanitize();
            jei.SaveConfig();
            jei.OnSettingsChanged();
        }
    }
}
