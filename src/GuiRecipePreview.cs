using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace JeiForVS
{
    /// <summary>
    /// Compact, non-interactive recipe card shown beside the item list while an item is hovered.
    /// A HUD element, so it never takes focus or mouse clicks from the inventory.
    /// </summary>
    public class GuiRecipePreview : HudElement
    {
        private readonly JeiSystem jei;
        private ItemStack shownFor;
        private readonly List<(int slot, ItemStack[] alts)> cycling = new();
        private DummyInventory inv;
        private long tickId;
        private int step;

        public GuiRecipePreview(ICoreClientAPI capi, JeiSystem jei) : base(capi)
        {
            this.jei = jei;
        }

        public override bool ShouldReceiveMouseEvents() => false;
        public override bool ShouldReceiveKeyboardEvents() => false;
        public override double DrawOrder => 0.9; // above normal dialogs, below tooltips

        public ItemStack ShownFor => IsOpened() ? shownFor : null;

        /// <summary>Shows the first recipe of <paramref name="stack"/>; offsets are in unscaled GUI units from the list edge.</summary>
        public void Show(ItemStack stack, double listOuterWidth, double mouseY)
        {
            List<RecipeEntry> recipes = jei.Recipes.RecipesFor(stack);
            int uses = jei.Recipes.UsesOf(stack).Count;
            if (recipes.Count == 0 && uses == 0) { Hide(); return; }

            shownFor = stack;
            bool listLeft = GuiItemList.OnLeft(capi);
            double scale = RuntimeEnv.GUIScale;
            double screenH = capi.Render.FrameHeight / scale;
            double y = Math.Clamp(mouseY / scale - 60, 10, Math.Max(10, screenH - 260));
            double x = listOuterWidth / scale + 20;

            ElementBounds bg = ElementBounds.Fill.WithFixedPadding(GuiStyle.ElementToDialogPadding);
            bg.BothSizing = ElementSizing.FitToChildren;
            ElementBounds dialog = ElementStdBounds.AutosizedMainDialog
                .WithAlignment(listLeft ? EnumDialogArea.LeftTop : EnumDialogArea.RightTop)
                .WithFixedAlignmentOffset(listLeft ? x : -x, y);

            double width = RecipeLayout.OutX + RecipeLayout.S;
            RecipeEntry e = recipes.Count > 0 ? recipes[0] : null;
            inv = new DummyInventory(capi, e != null ? RecipeLayout.SlotCount(e) : 1);
            cycling.Clear();

            ElementBounds headB = ElementBounds.Fixed(0, 0, width, 22);
            bg.WithChildren(headB);
            string head = e != null ? $"{ItemIndex.SafeName(stack)}  ({e.Category})" : ItemIndex.SafeName(stack);

            SingleComposer?.Dispose();
            GuiComposer c = capi.Gui.CreateCompo("jeiforvs-preview", dialog)
                .AddShadedDialogBG(bg, false)
                .BeginChildElements(bg)
                .AddStaticText(head, CairoFont.WhiteSmallText(), headB);

            double yy = 28;
            if (e != null)
            {
                int slot = 0;
                yy = RecipeLayout.Add(c, bg, inv, ref slot, e, yy, width, jei.Items, cycling, "0", out _);
            }

            string foot = (recipes.Count > 0 ? $"R: {recipes.Count} recipe{(recipes.Count == 1 ? "" : "s")}" : "No recipe")
                + (uses > 0 ? $"    U: {uses} use{(uses == 1 ? "" : "s")}" : "");
            ElementBounds footB = ElementBounds.Fixed(0, yy, width, 20);
            bg.WithChildren(footB);
            c.AddStaticText(foot, CairoFont.WhiteDetailText(), footB).EndChildElements();

            SingleComposer = c.Compose();
            if (!IsOpened()) TryOpen();
        }

        public void Hide()
        {
            shownFor = null;
            if (IsOpened()) TryClose();
        }

        private void OnTick(float dt)
        {
            if (RecipeLayout.ShiftHeld(capi) || inv == null) return;
            step++;
            foreach (var (slot, alts) in cycling)
            {
                inv[slot].Itemstack = alts[step % alts.Length];
                inv.DirtySlots.Add(slot);
            }
        }

        public override void OnGuiOpened()
        {
            base.OnGuiOpened();
            tickId = capi.Event.RegisterGameTickListener(OnTick, jei.Config.CycleMs);
        }

        public override void OnGuiClosed()
        {
            base.OnGuiClosed();
            capi.Event.UnregisterGameTickListener(tickId);
        }
    }
}
