using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace JeiForVS
{
    /// <summary>
    /// Recipes / uses of one item, grouped by category, paged to fit the screen. Only the visible
    /// page is composed; navigation rebuilds a handful of elements.
    /// </summary>
    public class GuiRecipeView : GuiDialog
    {
        private const double S = RecipeLayout.S;
        private const double Width = RecipeLayout.OutX + S + 60;

        private readonly JeiSystem jei;
        private readonly Stack<(ItemStack stack, bool uses, int cat, int page)> history = new();

        private ItemStack focus;
        private bool uses;
        private List<RecipeEntry> entries = new();
        private List<string> cats = new();
        private int cat, page;

        private DummyInventory inv;
        private readonly List<(int slot, ItemStack[] alts)> cycling = new();
        private readonly List<(RecipeEntry entry, int[] slots)> shownEntries = new();
        private long tickId;
        private int cycleStep;
        private EnumMouseButton lastButton;

        public GuiRecipeView(ICoreClientAPI capi, JeiSystem jei) : base(capi)
        {
            this.jei = jei;
        }

        public override string ToggleKeyCombinationCode => null;
        public override bool PrefersUngrabbedMouse => true;

        public bool Owns(ItemSlot slot) => inv != null && slot?.Inventory == inv;

        /// <summary>Returns false when there is nothing to show.</summary>
        public bool Show(ItemStack stack, bool showUses)
        {
            List<RecipeEntry> list = showUses ? jei.Recipes.UsesOf(stack) : jei.Recipes.RecipesFor(stack);
            if (list.Count == 0) return false;

            if (IsOpened() && focus != null) history.Push((focus, uses, cat, page));
            else history.Clear();

            jei.AddHistory(stack);
            SetFocus(stack, showUses, list, 0, 0);
            if (!IsOpened()) TryOpen();
            return true;
        }

        private void SetFocus(ItemStack stack, bool showUses, List<RecipeEntry> list, int newCat, int newPage)
        {
            focus = stack;
            uses = showUses;
            entries = list;
            cats = list.Select(e => e.Category).Distinct().ToList();
            cat = Math.Clamp(newCat, 0, cats.Count - 1);
            page = newPage;
            Compose();
        }

        private void Back()
        {
            if (history.Count == 0) return;
            var h = history.Pop();
            List<RecipeEntry> list = h.uses ? jei.Recipes.UsesOf(h.stack) : jei.Recipes.RecipesFor(h.stack);
            SetFocus(h.stack, h.uses, list, h.cat, h.page);
        }

        private void SwapMode()
        {
            if (focus == null) return;
            List<RecipeEntry> list = !uses ? jei.Recipes.UsesOf(focus) : jei.Recipes.RecipesFor(focus);
            if (list.Count == 0)
            {
                capi.TriggerIngameError(this, "jeiforvs-none", (!uses ? "No uses found for " : "No recipes found for ") + ItemIndex.SafeName(focus));
                return;
            }
            history.Push((focus, uses, cat, page));
            SetFocus(focus, !uses, list, 0, 0);
        }

        private List<List<RecipeEntry>> Paginate(List<RecipeEntry> inCat, double maxH)
        {
            var pages = new List<List<RecipeEntry>>();
            var cur = new List<RecipeEntry>();
            double h = 0;
            foreach (RecipeEntry e in inCat)
            {
                double eh = RecipeLayout.Height(e);
                if (cur.Count > 0 && h + eh > maxH)
                {
                    pages.Add(cur);
                    cur = new List<RecipeEntry>();
                    h = 0;
                }
                cur.Add(e);
                h += eh;
            }
            if (cur.Count > 0) pages.Add(cur);
            return pages;
        }

        private void Compose()
        {
            double screenH = capi.Render.FrameHeight / RuntimeEnv.GUIScale;
            double maxBody = Math.Clamp(screenH - 290, 2 * S + 40, 700);

            List<RecipeEntry> inCat = entries.Where(e => e.Category == cats[cat]).ToList();
            List<List<RecipeEntry>> pages = Paginate(inCat, maxBody);
            page = ((page % pages.Count) + pages.Count) % pages.Count;
            List<RecipeEntry> shown = pages[page];
            ItemStack catalyst = jei.Recipes.Catalyst(cats[cat]);

            inv = new DummyInventory(capi, shown.Sum(RecipeLayout.SlotCount) + 1);
            cycling.Clear();
            shownEntries.Clear();

            ElementBounds bg = ElementBounds.Fill.WithFixedPadding(GuiStyle.ElementToDialogPadding);
            bg.BothSizing = ElementSizing.FitToChildren;
            bool listLeft = GuiItemList.OnLeft(capi);
            ElementBounds dialog = ElementStdBounds.AutosizedMainDialog
                .WithAlignment(listLeft ? EnumDialogArea.CenterMiddle : EnumDialogArea.LeftMiddle)
                .WithFixedAlignmentOffset(listLeft ? 0 : 10, 0);

            string title = (uses ? "Uses of " : "Recipes for ") + ItemIndex.SafeName(focus);
            CairoFont small = CairoFont.WhiteSmallText();
            CairoFont left = CairoFont.WhiteSmallText();

            SingleComposer?.Dispose();
            GuiComposer c = capi.Gui.CreateCompo("jeiforvs-recipes", dialog)
                .AddShadedDialogBG(bg)
                .AddDialogTitleBar(title, () => TryClose())
                .BeginChildElements(bg);

            // Row 1: Back, Recipes/Uses swap, bookmark.   Row 2: category < >.   Catalyst slot on the right of both.
            ElementBounds backB = ElementBounds.Fixed(0, 35, 60, 24);
            ElementBounds swapB = ElementBounds.Fixed(65, 35, 80, 24);
            ElementBounds markB = ElementBounds.Fixed(150, 35, 30, 24);
            ElementBounds catPrevB = ElementBounds.Fixed(0, 65, 30, 24);
            ElementBounds catNextB = ElementBounds.Fixed(35, 65, 30, 24);
            ElementBounds catB = ElementBounds.Fixed(72, 69, Width - S - 80, 24);
            ElementBounds catalystB = ElementStdBounds.SlotGrid(EnumDialogArea.None, Width - S, 35, 1, 1);
            bg.WithChildren(backB, swapB, markB, catPrevB, catNextB, catB, catalystB);

            if (history.Count > 0) c.AddSmallButton("Back", () => { Defer(Back); return true; }, backB);
            bool marked = jei.IsBookmarked(focus);
            c.AddSmallButton(uses ? "Recipes" : "Uses", () => { Defer(SwapMode); return true; }, swapB)
             .AddHoverText(uses ? "Show how this item is made (R)" : "Show what this item is used in (U)", small, 250, swapB)
             .AddSmallButton(marked ? "-B" : "+B", () => { Defer(ToggleBookmark); return true; }, markB)
             .AddHoverText(marked ? "Remove bookmark (A)" : "Bookmark this item (A)", small, 200, markB)
             .AddSmallButton("<", () => { Defer(() => FlipCat(-1)); return true; }, catPrevB)
             .AddSmallButton(">", () => { Defer(() => FlipCat(1)); return true; }, catNextB)
             .AddStaticText($"{cats[cat]}  ({inCat.Count})   [{cat + 1}/{cats.Count}]", left, catB);

            int slot = 0;
            if (catalyst != null)
            {
                inv[slot].Itemstack = catalyst;
                c.AddItemSlotGrid(inv, null, 1, new[] { slot }, catalystB, "catalyst")
                 .AddHoverText("Made with / in this. Click for its recipes.", small, 220, catalystB.FlatCopy().WithFixedOffset(0, -30).WithFixedSize(S, 25));
            }
            slot++;

            double y = 105;
            int k = 0;
            foreach (RecipeEntry e in shown)
            {
                double rowY = y;
                y = RecipeLayout.Add(c, bg, inv, ref slot, e, y, Width, jei.Items, cycling, k.ToString(), out int[] inSlots);
                shownEntries.Add((e, inSlots));

                if (e.Grid != null)
                {
                    int rows = RecipeLayout.Rows(e);
                    double by = rowY + (rows - 1) * S / 2 - 4;
                    ElementBounds oneB = ElementBounds.Fixed(RecipeLayout.OutX + S + 10, by, 44, 24);
                    ElementBounds allB = ElementBounds.Fixed(RecipeLayout.OutX + S + 10, by + 28, 44, 24);
                    bg.WithChildren(oneB, allB);
                    RecipeEntry entry = e;
                    c.AddSmallButton("+1", () => { bool all = RecipeLayout.ShiftHeld(capi); Defer(() => Fill(entry, all)); return true; }, oneB)
                     .AddHoverText("Fill the crafting grid for one craft. Shift-click: as many as you can.", small, 250, oneB)
                     .AddSmallButton("All", () => { Defer(() => Fill(entry, true)); return true; }, allB)
                     .AddHoverText("Fill the crafting grid with as many crafts as your inventory and open containers allow. Shift-click the output slot to craft them all at once.", small, 300, allB);
                }
                k++;
            }

            ElementBounds prevB = ElementBounds.Fixed(0, y + 4, 40, 24);
            ElementBounds pageB = ElementBounds.Fixed(45, y + 8, Width - 90, 24);
            ElementBounds nextB = ElementBounds.Fixed(Width - 40, y + 4, 40, 24);
            bg.WithChildren(prevB, pageB, nextB);
            c.AddSmallButton("<", () => { Defer(() => FlipPage(-1)); return true; }, prevB)
             .AddStaticText($"{page + 1} / {pages.Count}", CairoFont.WhiteSmallText().WithOrientation(EnumTextOrientation.Center), pageB)
             .AddSmallButton(">", () => { Defer(() => FlipPage(1)); return true; }, nextB)
             .EndChildElements();

            SingleComposer = c.Compose();

            HookClicks(SingleComposer.GetSlotGrid("catalyst"));
            for (int i = 0; i < k; i++)
            {
                HookClicks(SingleComposer.GetSlotGrid("in" + i));
                HookClicks(SingleComposer.GetSlotGrid("out" + i));
            }
            UpdateMissing();
        }

        private void HookClicks(GuiElementItemSlotGrid grid)
        {
            if (grid == null) return;
            grid.CanClickSlot = index =>
            {
                if (index < 0 || index >= grid.renderedSlots.Count) return false;
                ItemStack stack = grid.renderedSlots.GetValueAtIndex(index)?.Itemstack;
                if (stack == null) return false;
                bool showUses = lastButton == EnumMouseButton.Right;
                Defer(() => jei.Show(stack, showUses));
                return false;
            };
        }

        // Rebuilding the composer from inside one of its own event handlers is unsafe; run it after the event.
        private void Defer(Action a) => capi.Event.EnqueueMainThreadTask(a, "jeiforvs-recipes");

        private void ToggleBookmark()
        {
            jei.ToggleBookmark(focus);
            Compose();
        }

        /// <summary>Recompose in place, e.g. after a bookmark change from the hotkey.</summary>
        public void Refresh()
        {
            if (IsOpened() && focus != null) Compose();
        }

        private void FlipCat(int dir)
        {
            if (cats.Count == 0) return;
            cat = ((cat + dir) % cats.Count + cats.Count) % cats.Count;
            page = 0;
            Compose();
        }

        private void FlipPage(int dir)
        {
            page += dir;
            Compose();
        }

        private void Fill(RecipeEntry e, bool max)
        {
            jei.EnsureInventoryOpen();
            string error = AutoFill.Fill(capi, e, max);
            if (error != null) capi.TriggerIngameError(this, "jeiforvs-fill", error);
            UpdateMissing();
        }

        private void UpdateMissing()
        {
            if (inv == null) return;
            Sources src = Sources.Gather(capi, jei.Config.StorageRadius);
            foreach (var (entry, slots) in shownEntries)
            {
                AutoFill.Have[] have = AutoFill.MissingCells(capi, entry, src);
                for (int i = 0; i < slots.Length; i++) inv[slots[i]].HexBackgroundColor = RecipeLayout.Tint(have[i]);
            }
        }

        private void OnTick(float dt)
        {
            // JEI convention: holding Shift freezes ingredient cycling so a variant can be read or clicked.
            if (!RecipeLayout.ShiftHeld(capi))
            {
                cycleStep++;
                ItemSlot hovered = capi.World.Player.InventoryManager.CurrentHoveredSlot;
                foreach (var (slot, alts) in cycling)
                {
                    if (inv[slot] == hovered) continue; // keep the tooltip stable while hovering
                    inv[slot].Itemstack = alts[cycleStep % alts.Length];
                    inv.DirtySlots.Add(slot);
                }
            }
            UpdateMissing();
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
            history.Clear();
            focus = null;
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
                int dir = args.delta > 0 ? -1 : 1;
                Defer(() => FlipPage(dir));
                args.SetHandled(true);
                return;
            }
            base.OnMouseWheel(args);
        }
    }
}
