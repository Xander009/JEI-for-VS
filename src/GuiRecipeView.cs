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
        private const double Width = RecipeLayout.OutX + S + 110; // two button columns: + / All, Plan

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
        private int batch = 1;

        // Other variants of the focused item (colours, woods, ...), shown as a paged row above the recipes.
        private const int VariantCols = 5;
        private ItemStack[] variants = Array.Empty<ItemStack>();
        private int variantPage;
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
            variants = jei.Items.VariantsOf(stack, withRecipeOnly: !showUses); // in Uses mode, raw materials without a recipe still matter
            string key = ItemIndex.KeyOf(stack);
            int at = Array.FindIndex(variants, v => ItemIndex.KeyOf(v) == key);
            variantPage = Math.Max(0, at) / VariantCols;
            entries = showUses ? list : CraftableFirst(list); // shortcut: Uses lists can be thousands long, so only Recipes is sorted; extend if Uses gets fast enough
            cats = entries.Select(e => e.Category).Distinct().ToList();
            cat = Math.Clamp(newCat, 0, cats.Count - 1);
            page = newPage;
            Compose();
        }

        /// <summary>
        /// Recipes you have everything for come first, then those needing only nearby storage, then by fewest missing
        /// ingredients; otherwise the original order. A new list: UsesOf returns a cached one.
        /// </summary>
        private List<RecipeEntry> CraftableFirst(List<RecipeEntry> list)
        {
            if (list.Count < 2) return list;
            Sources src = Sources.Gather(capi, jei.Config.StorageRadius);
            return list.Select(e =>
                {
                    AutoFill.Have[] have = AutoFill.MissingCells(capi, e, src);
                    int no = have.Count(h => h == AutoFill.Have.No);
                    int rank = no > 0 ? 2 : have.Any(h => h == AutoFill.Have.NearbyOnly) ? 1 : 0;
                    return (e, rank, no);
                })
                .OrderBy(t => t.rank).ThenBy(t => t.no) // stable: ties keep the original order
                .Select(t => t.e).ToList();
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
                capi.TriggerIngameError(this, "jeiforvs-none", !uses ? L.F("No uses found for {0}", ItemIndex.SafeName(focus)) : L.F("No recipes found for {0}", ItemIndex.SafeName(focus)));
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
            bool hasVariants = variants.Length > 1;
            // Fixed height: the variants row and the body always get the same space, so the dialog (and the page
            // buttons) never move or resize while paging or switching items.
            double maxBody = Math.Clamp(screenH - 290 - (S + 10), 2 * S + 40, 700);

            List<RecipeEntry> inCat = entries.Where(e => e.Category == cats[cat]).ToList();
            List<List<RecipeEntry>> pages = Paginate(inCat, maxBody);
            page = ((page % pages.Count) + pages.Count) % pages.Count;
            List<RecipeEntry> shown = pages[page];
            ItemStack catalyst = jei.Recipes.Catalyst(cats[cat]);

            inv = new DummyInventory(capi, shown.Sum(RecipeLayout.SlotCount) + 1 + VariantCols);
            cycling.Clear();
            shownEntries.Clear();

            ElementBounds bg = ElementBounds.Fill.WithFixedPadding(GuiStyle.ElementToDialogPadding);
            bg.BothSizing = ElementSizing.FitToChildren;
            bool listLeft = GuiItemList.OnLeft(capi);
            ElementBounds dialog = ElementStdBounds.AutosizedMainDialog
                .WithAlignment(listLeft ? EnumDialogArea.CenterMiddle : EnumDialogArea.LeftMiddle)
                .WithFixedAlignmentOffset(listLeft ? 0 : 10, 0);

            string title = uses ? L.F("Uses of {0}", ItemIndex.SafeName(focus)) : L.F("Recipes for {0}", ItemIndex.SafeName(focus));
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

            // How many crafts "+" adds and "Plan" plans for; shared by every recipe on the page and kept while the dialog is open.
            {
                ElementBounds batchLabelB = ElementBounds.Fixed(188, 39, 45, 24);
                ElementBounds batchB = ElementBounds.Fixed(235, 35, 60, 24);
                bg.WithChildren(batchLabelB, batchB);
                c.AddStaticText(L.T("Crafts"), left, batchLabelB)
                 .AddNumberInput(batchB, OnBatchChanged, CairoFont.TextInput(), "batch")
                 .AddHoverText(L.T("How many crafts the + button adds to the crafting grid, and how many Plan plans for."), small, 250, batchLabelB);
            }

            if (history.Count > 0) c.AddSmallButton(L.T("Back"), () => { Defer(Back); return true; }, backB);
            bool marked = jei.IsBookmarked(focus);
            c.AddSmallButton(uses ? L.T("Recipes") : L.T("Uses"), () => { Defer(SwapMode); return true; }, swapB)
             .AddHoverText(uses ? L.T("Show how this item is made (R)") : L.T("Show what this item is used in (U)"), small, 250, swapB)
             .AddSmallButton(marked ? "-B" : "+B", () => { Defer(ToggleBookmark); return true; }, markB)
             .AddHoverText(marked ? L.T("Remove bookmark (A)") : L.T("Bookmark this item (A)"), small, 200, markB)
             .AddSmallButton("<", () => { Defer(() => FlipCat(-1)); return true; }, catPrevB)
             .AddSmallButton(">", () => { Defer(() => FlipCat(1)); return true; }, catNextB)
             .AddStaticText($"{L.Cat(cats[cat])}  ({inCat.Count})   [{cat + 1}/{cats.Count}]", left, catB);

            int slot = 0;
            if (catalyst != null)
            {
                inv[slot].Itemstack = catalyst;
                c.AddItemSlotGrid(inv, null, 1, new[] { slot }, catalystB, "catalyst")
                 .AddHoverText(L.T("Made with / in this. Left click: its recipes. Right click: everything made here."), small, 220, catalystB.FlatCopy().WithFixedOffset(0, -30).WithFixedSize(S, 25));
            }
            slot++;

            double y = 105;
            if (hasVariants)
            {
                int variantPages = (variants.Length + VariantCols - 1) / VariantCols;
                variantPage = ((variantPage % variantPages) + variantPages) % variantPages;
                string focusKey = ItemIndex.KeyOf(focus);
                var vSlots = new List<int>();
                for (int i = 0; i < VariantCols; i++)
                {
                    int vi = variantPage * VariantCols + i;
                    if (vi >= variants.Length) break;
                    inv[slot].Itemstack = variants[vi];
                    if (ItemIndex.KeyOf(variants[vi]) == focusKey) inv[slot].HexBackgroundColor = "#5a7a3a";
                    vSlots.Add(slot++);
                }
                slot += VariantCols - vSlots.Count;

                ElementBounds vPrevB = ElementBounds.Fixed(0, y + (S - 24) / 2, 30, 24);
                ElementBounds vGridB = ElementStdBounds.SlotGrid(EnumDialogArea.None, 35, y, VariantCols, 1);
                ElementBounds vNextB = ElementBounds.Fixed(40 + VariantCols * S, y + (S - 24) / 2, 30, 24);
                ElementBounds vPageB = ElementBounds.Fixed(75 + VariantCols * S, y + (S - 16) / 2, 40, 20);
                bg.WithChildren(vPrevB, vGridB, vNextB, vPageB);
                c.AddItemSlotGrid(inv, null, VariantCols, vSlots.ToArray(), vGridB, "variants")
                 .AddHoverText(L.F("{0} variants of this item, page {1}/{2}. Click one to see its {3}.", variants.Length, variantPage + 1, variantPages, (uses ? "uses" : "recipes")),
                     small, 260, vGridB.FlatCopy().WithFixedOffset(0, -18).WithFixedSize(VariantCols * S, 16));
                if (variantPages > 1)
                {
                    c.AddSmallButton("<", () => { Defer(() => FlipVariants(-1)); return true; }, vPrevB)
                     .AddSmallButton(">", () => { Defer(() => FlipVariants(1)); return true; }, vNextB)
                     .AddStaticText(L.F("{0}/{1}", variantPage + 1, variantPages), left, vPageB);
                }
            }
            y = 105 + S + 10;
            double bodyEnd = y + maxBody;
            int k = 0;
            foreach (RecipeEntry e in shown)
            {
                double rowY = y;
                y = RecipeLayout.Add(c, bg, inv, ref slot, e, y, Width, jei.Items, cycling, k.ToString(), out int[] inSlots);
                shownEntries.Add((e, inSlots));

                int planRows = RecipeLayout.Rows(e);
                double planY = rowY + (planRows - 1) * S / 2 - 4;
                ElementBounds planB = ElementBounds.Fixed(RecipeLayout.OutX + S + (e.Grid != null ? 58 : 10), planY, 44, 24);
                bg.WithChildren(planB);
                RecipeEntry planned = e;
                c.AddSmallButton(L.T("Plan"), () => { Defer(() => jei.TogglePlan(planned, batch)); return true; }, planB)
                 .AddHoverText(L.T("Shopping list for this recipe (Crafts box = how many): what you have, what is missing, what to craft first. Click again to close."), small, 280, planB);

                if (e.Grid != null)
                {
                    int rows = RecipeLayout.Rows(e);
                    double by = rowY + (rows - 1) * S / 2 - 4;
                    ElementBounds oneB = ElementBounds.Fixed(RecipeLayout.OutX + S + 10, by, 44, 24);
                    ElementBounds allB = ElementBounds.Fixed(RecipeLayout.OutX + S + 10, by + 28, 44, 24);
                    bg.WithChildren(oneB, allB);
                    RecipeEntry entry = e;
                    c.AddSmallButton("+", () => { bool all = RecipeLayout.ShiftHeld(capi); Defer(() => Fill(entry, all)); return true; }, oneB)
                     .AddHoverText(L.T("Add the number of crafts set in the Crafts box (top) to the crafting grid. Click again for more. Shift-click: as many as you can."), small, 250, oneB)
                     .AddSmallButton(L.T("All"), () => { Defer(() => Fill(entry, true)); return true; }, allB)
                     .AddHoverText(L.T("Fill the crafting grid with as many crafts as your inventory and open containers allow. Shift-click the output slot to craft them all at once."), small, 300, allB);
                }
                k++;
            }

            y = Math.Max(y, bodyEnd); // a single recipe taller than the body still fits
            ElementBounds prevB = ElementBounds.Fixed(0, y + 4, 40, 24);
            ElementBounds pageB = ElementBounds.Fixed(45, y + 8, Width - 90, 24);
            ElementBounds nextB = ElementBounds.Fixed(Width - 40, y + 4, 40, 24);
            bg.WithChildren(prevB, pageB, nextB);
            c.AddSmallButton("<", () => { Defer(() => FlipPage(-1)); return true; }, prevB)
             .AddStaticText(L.F("{0} / {1}", page + 1, pages.Count), CairoFont.WhiteSmallText().WithOrientation(EnumTextOrientation.Center), pageB)
             .AddSmallButton(">", () => { Defer(() => FlipPage(1)); return true; }, nextB)
             .EndChildElements();

            SingleComposer = c.Compose();
            SingleComposer.GetNumberInput("batch")?.SetValue(batch);

            HookClicks(SingleComposer.GetSlotGrid("catalyst"));
            HookVariantClicks(SingleComposer.GetSlotGrid("variants"));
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
                if (RecipeLayout.CtrlHeld(capi)) { jei.Find(stack); return false; }
                bool showUses = lastButton == EnumMouseButton.Right;
                Defer(() => jei.Show(stack, showUses));
                return false;
            };
        }

        /// <summary>A variant click switches to that variant in the current mode (recipes or uses), whichever button was used.</summary>
        private void HookVariantClicks(GuiElementItemSlotGrid grid)
        {
            if (grid == null) return;
            grid.CanClickSlot = index =>
            {
                if (index < 0 || index >= grid.renderedSlots.Count) return false;
                ItemStack stack = grid.renderedSlots.GetValueAtIndex(index)?.Itemstack;
                if (stack != null && ItemIndex.KeyOf(stack) != ItemIndex.KeyOf(focus)) Defer(() => jei.Show(stack, uses));
                return false;
            };
        }

        private void FlipVariants(int dir)
        {
            variantPage += dir;
            Compose();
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
            string error = AutoFill.Fill(capi, jei, e, batch, max);
            if (error != null) capi.TriggerIngameError(this, "jeiforvs-fill", error);
            UpdateMissing();
        }

        private void OnBatchChanged(string text)
        {
            // Empty or invalid while typing counts as 1; capped at 64 like a full fill.
            batch = int.TryParse(text, out int n) ? Math.Clamp(n, 1, 64) : 1;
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

        public override void OnKeyDown(KeyEvent args)
        {
            // Backspace goes back, unless the Crafts box is being edited.
            if (args.KeyCode == (int)GlKeys.BackSpace && history.Count > 0 && SingleComposer?.CurrentTabIndexElement == null)
            {
                Defer(Back);
                args.Handled = true;
                return;
            }
            base.OnKeyDown(args);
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
