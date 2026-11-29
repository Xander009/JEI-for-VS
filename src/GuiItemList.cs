using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace NeiForVS
{
    /// <summary>
    /// Paged item list. Composed once per screen size; paging and searching only swap the itemstacks
    /// of a fixed DummyInventory, so only one page of items is ever rendered.
    /// </summary>
    public class GuiItemList : GuiDialog
    {
        public const double SlotStep = 51; // GuiElementPassiveItemSlot.unscaledSlotSize + slot padding

        private readonly NeiSystem nei;
        private DummyInventory inv;
        private List<int> hits = new();
        private string query = "";
        private int page;
        private int composedW, composedH;
        private bool composedLeft;
        private EnumMouseButton lastButton;

        public GuiItemList(ICoreClientAPI capi, NeiSystem nei) : base(capi)
        {
            this.nei = nei;
        }

        public override string ToggleKeyCombinationCode => null;
        public override bool PrefersUngrabbedMouse => true;
        public static bool OnLeft(ICoreClientAPI capi) => capi.Settings.Bool["immersiveMouseMode"];

        public override void OnGuiOpened()
        {
            if (SingleComposer == null || composedW != capi.Render.FrameWidth || composedH != capi.Render.FrameHeight || composedLeft != OnLeft(capi))
                Compose();
            base.OnGuiOpened();
        }

        private void Compose()
        {
            composedW = capi.Render.FrameWidth;
            composedH = capi.Render.FrameHeight;
            composedLeft = OnLeft(capi);

            double screenW = composedW / RuntimeEnv.GUIScale;
            double screenH = composedH / RuntimeEnv.GUIScale;
            // Leave the centre ~600px for the vanilla inventory.
            int cols = Math.Clamp((int)((screenW / 2 - 300 - 40) / SlotStep), 3, nei.Config.MaxColumns);
            int rows = Math.Clamp((int)((screenH - 40 - 70 - 45 - 2 * GuiStyle.ElementToDialogPadding - 30) / SlotStep), 2, 40);

            inv = new DummyInventory(capi, cols * rows);

            ElementBounds gridB = ElementStdBounds.SlotGrid(EnumDialogArea.None, 0, 70, cols, rows);
            double w = gridB.fixedWidth;
            ElementBounds searchB = ElementBounds.Fixed(0, 35, w - 95, 28);
            ElementBounds craftB = ElementBounds.Fixed(w - 90, 35, 90, 28);
            ElementBounds prevB = ElementBounds.Fixed(0, 0, 40, 24).FixedUnder(gridB, 8);
            ElementBounds pageB = ElementBounds.Fixed(45, 0, w - 90, 24).FixedUnder(gridB, 12);
            ElementBounds nextB = ElementBounds.Fixed(w - 40, 0, 40, 24).FixedUnder(gridB, 8);

            ElementBounds bg = ElementBounds.Fill.WithFixedPadding(GuiStyle.ElementToDialogPadding);
            bg.BothSizing = ElementSizing.FitToChildren;
            bg.WithChildren(searchB, craftB, gridB, prevB, pageB, nextB);

            ElementBounds dialog = ElementStdBounds.AutosizedMainDialog
                .WithAlignment(composedLeft ? EnumDialogArea.LeftMiddle : EnumDialogArea.RightMiddle)
                .WithFixedAlignmentOffset(composedLeft ? 10 : -10, 0);

            SingleComposer?.Dispose();
            SingleComposer = capi.Gui.CreateCompo("neiforvs-itemlist", dialog)
                .AddShadedDialogBG(bg)
                .AddDialogTitleBar("NEI", () => TryClose())
                .BeginChildElements(bg)
                    .AddTextInput(searchB, OnSearch, CairoFont.TextInput(), "search")
                    .AddToggleButton("Craftable", CairoFont.ButtonText().WithFontSize(14), OnCraftableToggled, craftB, "craftable")
                    .AddHoverText("On: only items that have a recipe. Off: all items.", CairoFont.WhiteSmallText(), 250, craftB)
                    .AddItemSlotGrid(inv, null, cols, gridB, "grid")
                    .AddSmallButton("<", () => { FlipPage(-1); return true; }, prevB)
                    .AddDynamicText("", CairoFont.WhiteSmallText().WithOrientation(EnumTextOrientation.Center), pageB, "page")
                    .AddSmallButton(">", () => { FlipPage(1); return true; }, nextB)
                .EndChildElements()
                .Compose();

            SingleComposer.GetSlotGrid("grid").CanClickSlot = OnSlotClick;
            SingleComposer.GetToggleButton("craftable").SetValue(nei.Config.CraftableOnly);
            GuiElementTextInput input = SingleComposer.GetTextInput("search");
            input.SetPlaceHolderText("Search  (@mod  #code  -exclude)");
            input.SetValue(query);
            Refresh();
        }

        private void OnSearch(string text)
        {
            if (text == query && hits.Count > 0) return;
            query = text ?? "";
            page = 0;
            Refresh();
        }

        private void OnCraftableToggled(bool on)
        {
            nei.Config.CraftableOnly = on;
            nei.SaveConfig();
            page = 0;
            Refresh();
        }

        private void Refresh()
        {
            hits = nei.Items.Filter(query, nei.Config.CraftableOnly);
            ShowPage();
        }

        private void FlipPage(int dir)
        {
            page += dir;
            ShowPage();
        }

        private void ShowPage()
        {
            if (inv == null) return;
            int n = inv.Count;
            int pages = Math.Max(1, (hits.Count + n - 1) / n);
            page = ((page % pages) + pages) % pages; // wrap around like JEI
            ItemStack[] stacks = nei.Items.Stacks;
            for (int i = 0; i < n; i++)
            {
                int idx = page * n + i;
                inv[i].Itemstack = idx < hits.Count ? stacks[hits[idx]] : null;
                inv.DirtySlots.Add(i);
            }
            SingleComposer?.GetDynamicText("page")?.SetNewText($"{page + 1} / {pages}   ({hits.Count})");
        }

        public override void OnMouseDown(MouseEvent args)
        {
            lastButton = args.Button;
            base.OnMouseDown(args);
        }

        public override void OnMouseWheel(MouseWheelEventArgs args)
        {
            if (SingleComposer != null && SingleComposer.Bounds.PointInside(capi.Input.MouseX, capi.Input.MouseY))
            {
                FlipPage(args.delta > 0 ? -1 : 1);
                args.SetHandled(true);
                return;
            }
            base.OnMouseWheel(args);
        }

        // Returning false keeps the vanilla slot click (pick up / move) from ever touching the display inventory.
        private bool OnSlotClick(int index)
        {
            ItemStack stack = inv[index]?.Itemstack;
            if (stack == null) return false;
            bool uses = lastButton == EnumMouseButton.Right;
            capi.Event.EnqueueMainThreadTask(() => nei.Show(stack, uses), "neiforvs-show");
            return false;
        }
    }
}
