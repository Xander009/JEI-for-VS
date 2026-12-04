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
        public int RecipeIndex { get; private set; }
        private double shownX, shownY;

        /// <summary>Shows the next or previous recipe of the item on display. False when nothing is shown.</summary>
        public bool Cycle(int dir)
        {
            if (ShownFor == null) return false;
            Show(shownFor, shownX, shownY, RecipeIndex + dir);
            return true;
        }

        /// <summary>Shows the first recipe of <paramref name="stack"/>; offsets are in unscaled GUI units from the list edge.</summary>
        public void Show(ItemStack stack, double listOuterWidth, double mouseY, int recipeIndex = 0)
        {
            List<RecipeEntry> recipes = jei.Recipes.RecipesFor(stack);
            if (recipes.Count > 0) recipeIndex = ((recipeIndex % recipes.Count) + recipes.Count) % recipes.Count;
            RecipeIndex = recipeIndex;
            shownX = listOuterWidth;
            shownY = mouseY;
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
            RecipeEntry e = recipes.Count > 0 ? recipes[recipeIndex] : null;
            inv = new DummyInventory(capi, e != null ? RecipeLayout.SlotCount(e) : 1);
            cycling.Clear();

            ElementBounds headB = ElementBounds.Fixed(0, 0, width, 22);
            bg.WithChildren(headB);
            string head = e != null ? $"{ItemIndex.SafeName(stack)}  ({L.Cat(e.Category)})" : ItemIndex.SafeName(stack);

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

            string foot = (recipes.Count > 1 ? L.F("R: {0}/{1} recipes (Shift+wheel)", recipeIndex + 1, recipes.Count) : recipes.Count == 1 ? "R: 1 recipe" : "No recipe")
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
