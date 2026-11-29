using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace NeiForVS
{
    /// <summary>
    /// Recipes / uses of one item, grouped by category, paged to fit the screen. Only the visible
    /// page is composed; navigation rebuilds a handful of elements.
    /// </summary>
    public class GuiRecipeView : GuiDialog
    {
        private const double S = GuiItemList.SlotStep;
        private const double ArrowX = 4 * S + 10;
        private const double OutX = 4 * S + 50;
        private const double Width = OutX + S + 60;

        private readonly NeiSystem nei;
        private readonly Stack<(ItemStack stack, bool uses, int cat, int page)> history = new();

        private ItemStack focus;
        private bool uses;
        private List<RecipeEntry> entries = new();
        private List<string> cats = new();
        private int cat, page;

        private DummyInventory inv;
        private readonly List<(int slot, ItemStack[] alts)> cycling = new();
        private readonly List<(RecipeEntry entry, int[] slots)> gridEntries = new();
        private long tickId;
        private int cycleStep;
        private EnumMouseButton lastButton;

        public GuiRecipeView(ICoreClientAPI capi, NeiSystem nei) : base(capi)
        {
            this.nei = nei;
        }

        public override string ToggleKeyCombinationCode => null;
        public override bool PrefersUngrabbedMouse => true;

        /// <summary>Returns false when there is nothing to show.</summary>
        public bool Show(ItemStack stack, bool showUses)
        {
            List<RecipeEntry> list = showUses ? nei.Recipes.UsesOf(stack) : nei.Recipes.RecipesFor(stack);
            if (list.Count == 0) return false;

            if (IsOpened() && focus != null) history.Push((focus, uses, cat, page));
            else history.Clear();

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
            List<RecipeEntry> list = h.uses ? nei.Recipes.UsesOf(h.stack) : nei.Recipes.RecipesFor(h.stack);
            SetFocus(h.stack, h.uses, list, h.cat, h.page);
        }

        private static double EntryHeight(RecipeEntry e)
        {
            int w = Math.Max(1, e.Width);
            int rows = (e.Inputs.Length + w - 1) / w;
            return Math.Max(rows, 1) * S + (e.Info != null ? 22 : 0) + 14;
        }

        private List<List<RecipeEntry>> Paginate(List<RecipeEntry> inCat, double maxH)
        {
            var pages = new List<List<RecipeEntry>>();
            var cur = new List<RecipeEntry>();
            double h = 0;
            foreach (RecipeEntry e in inCat)
            {
                double eh = EntryHeight(e);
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
            double maxBody = Math.Clamp(screenH - 260, 2 * S + 40, 700);

            List<RecipeEntry> inCat = entries.Where(e => e.Category == cats[cat]).ToList();
            List<List<RecipeEntry>> pages = Paginate(inCat, maxBody);
            page = ((page % pages.Count) + pages.Count) % pages.Count;
            List<RecipeEntry> shown = pages[page];

            inv = new DummyInventory(capi, shown.Sum(e => e.Inputs.Length + 1));
            cycling.Clear();
            gridEntries.Clear();

            ElementBounds bg = ElementBounds.Fill.WithFixedPadding(GuiStyle.ElementToDialogPadding);
            bg.BothSizing = ElementSizing.FitToChildren;
            bool listLeft = GuiItemList.OnLeft(capi);
            ElementBounds dialog = ElementStdBounds.AutosizedMainDialog
                .WithAlignment(listLeft ? EnumDialogArea.CenterMiddle : EnumDialogArea.LeftMiddle)
                .WithFixedAlignmentOffset(listLeft ? 0 : 10, 0);

            string title = (uses ? "Uses of " : "Recipes for ") + ItemIndex.SafeName(focus);
            CairoFont small = CairoFont.WhiteSmallText();
            CairoFont center = CairoFont.WhiteSmallText().WithOrientation(EnumTextOrientation.Center);

            SingleComposer?.Dispose();
            GuiComposer c = capi.Gui.CreateCompo("neiforvs-recipes", dialog)
                .AddShadedDialogBG(bg)
                .AddDialogTitleBar(title, () => TryClose())
                .BeginChildElements(bg);

            ElementBounds backB = ElementBounds.Fixed(0, 35, 60, 24);
            ElementBounds catPrevB = ElementBounds.Fixed(70, 35, 30, 24);
            ElementBounds catB = ElementBounds.Fixed(105, 39, Width - 140, 24);
            ElementBounds catNextB = ElementBounds.Fixed(Width - 30, 35, 30, 24);
            bg.WithChildren(backB, catPrevB, catB, catNextB);
            if (history.Count > 0) c.AddSmallButton("Back", () => { Defer(Back); return true; }, backB);
            c.AddSmallButton("<", () => { Defer(() => FlipCat(-1)); return true; }, catPrevB)
             .AddStaticText($"{cats[cat]}  ({inCat.Count})   [{cat + 1}/{cats.Count}]", center, catB)
             .AddSmallButton(">", () => { Defer(() => FlipCat(1)); return true; }, catNextB);

            double y = 75;
            int slot = 0;
            int k = 0;
            foreach (RecipeEntry e in shown)
            {
                int w = Math.Max(1, e.Width);
                int rows = Math.Max(1, (e.Inputs.Length + w - 1) / w);

                int[] inSlots = new int[e.Inputs.Length];
                for (int i = 0; i < e.Inputs.Length; i++)
                {
                    inSlots[i] = slot;
                    Ing ing = e.Inputs[i];
                    if (ing != null)
                    {
                        ItemStack[] alts = ing.Alts(nei.Items);
                        if (alts.Length > 0) inv[slot].Itemstack = alts[0];
                        if (alts.Length > 1) cycling.Add((slot, alts));
                    }
                    slot++;
                }
                int outSlot = slot++;
                inv[outSlot].Itemstack = e.Output;

                ElementBounds inB = ElementStdBounds.SlotGrid(EnumDialogArea.None, 0, y, w, rows);
                ElementBounds arrowB = ElementBounds.Fixed(ArrowX, y + rows * S / 2 - 14, 36, 30);
                ElementBounds outB = ElementStdBounds.SlotGrid(EnumDialogArea.None, OutX, y + (rows - 1) * S / 2, 1, 1);
                bg.WithChildren(inB, arrowB, outB);
                c.AddItemSlotGrid(inv, null, w, inSlots, inB, "in" + k)
                 .AddStaticText("->", CairoFont.WhiteMediumText(), arrowB)
                 .AddItemSlotGrid(inv, null, 1, new[] { outSlot }, outB, "out" + k);

                if (e.Grid != null)
                {
                    double by = y + (rows - 1) * S / 2 - 4;
                    ElementBounds oneB = ElementBounds.Fixed(OutX + S + 10, by, 44, 24);
                    ElementBounds allB = ElementBounds.Fixed(OutX + S + 10, by + 28, 44, 24);
                    bg.WithChildren(oneB, allB);
                    RecipeEntry entry = e;
                    c.AddSmallButton("+1", () => { Defer(() => Fill(entry, false)); return true; }, oneB)
                     .AddHoverText("Fill the crafting grid for one craft", small, 250, oneB)
                     .AddSmallButton("All", () => { Defer(() => Fill(entry, true)); return true; }, allB)
                     .AddHoverText("Fill the crafting grid with as many crafts as your inventory allows. Shift-click the output slot to craft them all at once.", small, 300, allB);
                    gridEntries.Add((e, inSlots));
                }

                y += rows * S + 4;
                if (e.Info != null)
                {
                    ElementBounds infoB = ElementBounds.Fixed(0, y, Width, 20);
                    bg.WithChildren(infoB);
                    c.AddStaticText(e.Info, CairoFont.WhiteDetailText(), infoB);
                    y += 22;
                }
                y += 10;
                k++;
            }

            ElementBounds prevB = ElementBounds.Fixed(0, y + 4, 40, 24);
            ElementBounds pageB = ElementBounds.Fixed(45, y + 8, Width - 90, 24);
            ElementBounds nextB = ElementBounds.Fixed(Width - 40, y + 4, 40, 24);
            bg.WithChildren(prevB, pageB, nextB);
            c.AddSmallButton("<", () => { Defer(() => FlipPage(-1)); return true; }, prevB)
             .AddStaticText($"{page + 1} / {pages.Count}", center, pageB)
             .AddSmallButton(">", () => { Defer(() => FlipPage(1)); return true; }, nextB)
             .EndChildElements();

            SingleComposer = c.Compose();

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
                Defer(() => nei.Show(stack, showUses));
                return false;
            };
        }

        // Rebuilding the composer from inside one of its own event handlers is unsafe; run it after the event.
        private void Defer(Action a) => capi.Event.EnqueueMainThreadTask(a, "neiforvs-recipes");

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
            nei.EnsureInventoryOpen();
            string error = AutoFill.Fill(capi, e, max);
            if (error != null) capi.TriggerIngameError(this, "neiforvs-fill", error);
            UpdateMissing();
        }

        private void UpdateMissing()
        {
            foreach (var (entry, slots) in gridEntries)
            {
                bool[] missing = AutoFill.MissingCells(capi, entry);
                for (int i = 0; i < slots.Length; i++) inv[slots[i]].HexBackgroundColor = missing[i] ? "#a03030" : null;
            }
        }

        private void OnTick(float dt)
        {
            cycleStep++;
            ItemSlot hovered = capi.World.Player.InventoryManager.CurrentHoveredSlot;
            foreach (var (slot, alts) in cycling)
            {
                if (inv[slot] == hovered) continue; // keep the tooltip stable while hovering
                inv[slot].Itemstack = alts[cycleStep % alts.Length];
                inv.DirtySlots.Add(slot);
            }
            UpdateMissing();
        }

        public override void OnGuiOpened()
        {
            base.OnGuiOpened();
            tickId = capi.Event.RegisterGameTickListener(OnTick, nei.Config.CycleMs);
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
