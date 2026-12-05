using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace JeiForVS
{
    public enum ListMode { Items, Bookmarks, Recent }

    /// <summary>
    /// Paged item list. Composed once per screen size; paging and searching only swap the itemstacks
    /// of a fixed DummyInventory, so only one page of items is ever rendered.
    /// </summary>
    public class GuiItemList : GuiDialog
    {
        public const double SlotStep = 51; // GuiElementPassiveItemSlot.unscaledSlotSize + slot padding
        private const double GridTop = 130;

        private static readonly string[] FilterLabels = { L.T("All"), L.T("Recipes"), L.T("Craftable") };
        private static readonly string[] FilterHelp =
        {
            L.T("Showing all items. Click: only items with a recipe."),
            L.T("Showing items with a recipe. Click: only what you can craft now from your inventory, open containers and nearby storage."),
            L.T("Showing what you can craft now (inventory, open containers, nearby storage). Click: all items.")
        };
        private static readonly string[] SortLabels = { "A-Z", L.T("Mod"), L.T("ID"), L.T("Type"), L.T("Game") };
        private static readonly string[] SortHelp =
        {
            L.T("Sorted by name. Click: by mod."),
            L.T("Sorted by mod, then name. Click: by item ID."),
            L.T("Sorted by item ID (mod:code). Click: blocks first, then items."),
            L.T("Blocks first, then items, each by name. Click: game order."),
            L.T("In the order the game registers items. Click: by name.")
        };
        private static readonly string[] ModeLabels = { L.T("Items"), L.T("Marks"), L.T("Recent") };

        private readonly JeiSystem jei;
        private DummyInventory inv;
        private List<(int index, VariantSlot kind)> hits = new();
        private readonly HashSet<int> openGroups = new();            // variant groups opened by clicking their slot
        private VariantSlot[] pageKinds = Array.Empty<VariantSlot>(); // per slot of the shown page
        private LoadedTexture closedMark, openMark;
        private double markScale;                                   // GUI scale the badges were drawn at
        private const double MarkSize = 20;                         // badge diameter, unscaled (a slot is 48)
        private const string GroupTint = "#3d5878";                 // background of an open group's slots
        private string query = "";
        private string modFilter = "";
        private string modSearch = "";
        private ListMode mode = ListMode.Items;
        private HashSet<CollectibleObject> craftableNow;
        private int first; // list position shown in the top-left slot, always a row start
        private int cols;
        private int composedW, composedH;
        private bool composedLeft, composedCheat, needsCompose;
        private EnumMouseButton lastButton;
        private long tickId;

        public GuiItemList(ICoreClientAPI capi, JeiSystem jei) : base(capi)
        {
            this.jei = jei;
            jei.Items.TooltipsReady += () => { if (IsOpened() && query.Contains('#')) Refresh(keepPage: true); };
        }

        public override string ToggleKeyCombinationCode => null;
        public override bool PrefersUngrabbedMouse => true;
        public static bool OnLeft(ICoreClientAPI capi) => capi.Settings.Bool["immersiveMouseMode"];

        public bool Owns(ItemSlot slot) => inv != null && slot?.Inventory == inv;
        public double OuterWidth => SingleComposer?.Bounds?.OuterWidth ?? 0;

        public override void OnGuiOpened()
        {
            if (SingleComposer == null || composedW != capi.Render.FrameWidth || composedH != capi.Render.FrameHeight
                || composedLeft != OnLeft(capi) || composedCheat != jei.CanCheat || needsCompose)
                Compose();
            else Refresh(keepPage: true);
            base.OnGuiOpened();
            tickId = capi.Event.RegisterGameTickListener(OnTick, 3000);
        }

        public override void OnGuiClosed()
        {
            base.OnGuiClosed();
            ClearMatchTints();
            capi.Event.UnregisterGameTickListener(tickId);
        }

        private void OnTick(float dt)
        {
            // "Craftable now" follows the inventory while the list is open.
            TintMatches(); // containers opened since the last search
            if (mode == ListMode.Items && jei.Config.Filter == ItemFilter.CraftableNow) Refresh(keepPage: true);
            else if (query.Contains('#') && jei.Items.TooltipProgress < 1) ShowPage(); // progress label
        }

        public override void OnRenderGUI(float deltaTime)
        {
            KeepClear();
            base.OnRenderGUI(deltaTime);
        }

        /// <summary>
        /// Moves other dialogs that cover the list (chests open on the right, where the list is) beside it or to the
        /// other screen side. Runs every frame, so recomposed or late-opened dialogs are caught too; a moved dialog
        /// no longer overlaps, so it is moved once. Left alone: JEI's own dialogs, the inventory (the list is sized
        /// around it), dialogs the player placed by hand, and block dialogs floating over their block (immersive mouse mode).
        /// </summary>
        private void KeepClear()
        {
            ElementBounds lb = SingleComposer?.Bounds;
            if (lb == null) return;
            var listBox = new Box(lb.absX, lb.absY, lb.OuterWidth, lb.OuterHeight);
            bool immersive = OnLeft(capi);

            foreach (GuiDialog d in capi.Gui.OpenedGuis)
            {
                Box box = BoxOf(d);
                if (box.W <= 0 || !box.Hits(listBox) || d.DialogType != EnumDialogType.Dialog
                    || d.GetType().Assembly == GetType().Assembly
                    || d.ToggleKeyCombinationCode == "inventorydialog"
                    || (immersive && d is GuiDialogBlockEntity)
                    || d.Composers.Values.Any(c => capi.Gui.GetDialogPosition(c.DialogName) != null)) continue;

                double? x = DialogSpace.FreeX(box, listBox, capi.Render.FrameWidth, 10 * RuntimeEnv.GUIScale,
                    b => capi.Gui.OpenedGuis.Any(o => o != d && o != this && o.DialogType == EnumDialogType.Dialog && BoxOf(o).Hits(b)));
                if (x == null) continue;

                double dx = (x.Value - box.X) / RuntimeEnv.GUIScale;
                foreach (GuiComposer c in d.Composers.Values)
                {
                    if (c?.Bounds == null) continue;
                    c.Bounds.fixedOffsetX += dx;
                    c.Bounds.MarkDirtyRecursive();
                    c.Bounds.CalcWorldBounds();
                }
            }
        }

        /// <summary>Screen area of all of a dialog's composers; width 0 when it has none.</summary>
        private static Box BoxOf(GuiDialog d)
        {
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            foreach (GuiComposer c in d.Composers.Values)
            {
                ElementBounds b = c?.Bounds;
                if (b == null) continue;
                x0 = Math.Min(x0, b.absX);
                y0 = Math.Min(y0, b.absY);
                x1 = Math.Max(x1, b.absX + b.OuterWidth);
                y1 = Math.Max(y1, b.absY + b.OuterHeight);
            }
            return x1 > x0 ? new Box(x0, y0, x1 - x0, y1 - y0) : default;
        }

        private void Compose()
        {
            composedW = capi.Render.FrameWidth;
            composedH = capi.Render.FrameHeight;
            composedLeft = OnLeft(capi);
            composedCheat = jei.CanCheat;
            needsCompose = false;

            double screenW = composedW / RuntimeEnv.GUIScale;
            double screenH = composedH / RuntimeEnv.GUIScale;
            // Leave the centre ~600px for the vanilla inventory.
            cols = Math.Clamp((int)((screenW / 2 - 300 - 40) / SlotStep), 4, jei.Config.MaxColumns);
            int rows = Math.Clamp((int)((screenH - 40 - GridTop - 45 - 2 * GuiStyle.ElementToDialogPadding - 30) / SlotStep), 2, 40);

            inv = new DummyInventory(capi, cols * rows);

            ElementBounds gridB = ElementStdBounds.SlotGrid(EnumDialogArea.None, 0, GridTop, cols, rows);
            double w = gridB.fixedWidth;
            ElementBounds searchB = ElementBounds.Fixed(0, 35, w, 28);
            double tabW = (w - 50) / 3; // room for the settings button
            ElementBounds cfgB = ElementBounds.Fixed(w - 35, 68, 35, 24);
            var tabB = new ElementBounds[3];
            for (int i = 0; i < 3; i++) tabB[i] = ElementBounds.Fixed(i * (tabW + 5), 68, tabW, 24);
            ElementBounds filterB = ElementBounds.Fixed(0, 98, 75, 24);
            ElementBounds sortB = ElementBounds.Fixed(80, 98, 50, 24);
            double modSearchW = Math.Min(100, (w - 135) / 2);
            ElementBounds modSearchB = ElementBounds.Fixed(135, 98, modSearchW - 5, 24);
            ElementBounds modB = ElementBounds.Fixed(135 + modSearchW, 98, w - 135 - modSearchW, 24);
            double cheatW = composedCheat ? 60 : 0;
            ElementBounds prevB = ElementBounds.Fixed(0, 0, 35, 24).FixedUnder(gridB, 8);
            ElementBounds pageB = ElementBounds.Fixed(40, 0, w - 80 - cheatW, 24).FixedUnder(gridB, 12);
            ElementBounds cheatB = ElementBounds.Fixed(w - 40 - cheatW, 0, cheatW - 5, 24).FixedUnder(gridB, 8);
            ElementBounds nextB = ElementBounds.Fixed(w - 35, 0, 35, 24).FixedUnder(gridB, 8);

            ElementBounds bg = ElementBounds.Fill.WithFixedPadding(GuiStyle.ElementToDialogPadding);
            bg.BothSizing = ElementSizing.FitToChildren;
            bg.WithChildren(searchB, tabB[0], tabB[1], tabB[2], cfgB, filterB, sortB, modSearchB, modB, gridB, prevB, pageB, nextB);
            if (composedCheat) bg.WithChildren(cheatB);

            ElementBounds dialog = ElementStdBounds.AutosizedMainDialog
                .WithAlignment(composedLeft ? EnumDialogArea.LeftMiddle : EnumDialogArea.RightMiddle)
                .WithFixedAlignmentOffset(composedLeft ? 10 : -10, 0);

            var (modValues, modNames) = ModChoices();
            int modIndex = Math.Max(0, Array.IndexOf(modValues, modFilter));

            CairoFont btn = CairoFont.ButtonText().WithFontSize(14);
            CairoFont small = CairoFont.WhiteSmallText();

            SingleComposer?.Dispose();
            GuiComposer c = capi.Gui.CreateCompo("jeiforvs-itemlist", dialog)
                .AddShadedDialogBG(bg)
                .AddDialogTitleBar(L.T("JEI"), () => TryClose())
                .BeginChildElements(bg)
                    .AddTextInput(searchB, OnSearch, CairoFont.TextInput(), "search")
                    .AddHoverText(L.T("Words match in any order.  \"exact phrase\"  @mod  #tooltip  $tag (tool, food, weapon, liquid, ...)  &item-code  -exclude  a | b"), small, 320, searchB);
            for (int i = 0; i < 3; i++)
            {
                ListMode m = (ListMode)i;
                c.AddToggleButton(ModeLabels[i], btn, on => SetMode(m), tabB[i], "tab" + i);
            }
            c.AddSmallButton("...", () => { capi.Event.EnqueueMainThreadTask(jei.OpenSettings, "jeiforvs-settings"); return true; }, cfgB)
             .AddHoverText(L.T("Settings"), small, 100, cfgB)
             .AddHoverText(L.T("All items. Slots marked + hold variants (woods, metals, colours): left click shows them all, click the - slot to fold them again. A search lists every variant. Ctrl+click an item: find it in nearby containers. Ctrl+Shift+click: hide it. On a + slot both act on every variant."), small, 300, tabB[0])
             .AddHoverText(L.T("Bookmarked items. Press A over any item to add or remove it."), small, 250, tabB[1])
             .AddHoverText(L.T("Items you looked up recently, newest first"), small, 250, tabB[2])
             .AddSmallButton(FilterLabels[(int)jei.Config.Filter], () => { capi.Event.EnqueueMainThreadTask(CycleFilter, "jeiforvs-filter"); return true; }, filterB, EnumButtonStyle.Normal, "filter")
             .AddHoverText(FilterHelp[(int)jei.Config.Filter], small, 280, filterB)
             .AddSmallButton(SortLabels[(int)jei.Config.Sort], () => { capi.Event.EnqueueMainThreadTask(CycleSort, "jeiforvs-sort"); return true; }, sortB, EnumButtonStyle.Normal, "sort")
             .AddHoverText(SortHelp[(int)jei.Config.Sort], small, 280, sortB)
             .AddTextInput(modSearchB, OnModSearch, CairoFont.TextInput(), "modsearch")
             .AddHoverText(L.T("Type to narrow the mod list on the right"), small, 220, modSearchB)
             .AddDropDown(modValues, modNames, modIndex, OnModSelected, modB, "mod")
             .AddItemSlotGrid(inv, null, cols, gridB, "grid")
             .AddCustomRender(gridB.FlatCopy(), (dt, b) => RenderGroupMarks(b))
             .AddSmallButton("<", () => { FlipPage(-1); return true; }, prevB)
             .AddDynamicText("", CairoFont.WhiteSmallText().WithOrientation(EnumTextOrientation.Center), pageB, "page")
             .AddSmallButton(">", () => { FlipPage(1); return true; }, nextB);
            if (composedCheat)
            {
                c.AddToggleButton(L.T("Cheat"), btn, OnCheatToggled, cheatB, "cheat")
                 .AddHoverText(L.T("Cheat mode: clicking an item gives it to you. Left click: full stack (on a + group: opens it), right click: one. R / U still show recipes and uses."), small, 280, cheatB);
            }
            SingleComposer = c.EndChildElements().Compose();

            SingleComposer.GetSlotGrid("grid").CanClickSlot = OnSlotClick;
            SingleComposer.GetToggleButton("cheat")?.SetValue(jei.Config.CheatMode);
            UpdateTabs();
            GuiElementTextInput input = SingleComposer.GetTextInput("search");
            input.SetPlaceHolderText(L.T("Search"));
            input.SetValue(query);
            GuiElementTextInput modInput = SingleComposer.GetTextInput("modsearch");
            modInput.SetPlaceHolderText(L.T("Find mod"));
            modInput.SetValue(modSearch);
            Refresh(keepPage: true);
        }

        /// <summary>Badge in the top-left corner of a slot: "+" on a closed variant group, "-" on an open one.</summary>
        private void RenderGroupMarks(ElementBounds b)
        {
            if (closedMark == null || markScale != RuntimeEnv.GUIScale) MakeMarks();
            float step = (float)GuiElement.scaled(SlotStep), inset = (float)GuiElement.scaled(1);
            for (int i = 0; i < pageKinds.Length; i++)
            {
                LoadedTexture mark = pageKinds[i] == VariantSlot.Closed ? closedMark : pageKinds[i] == VariantSlot.Open ? openMark : null;
                if (mark == null) continue;
                // z 350: over the slot grid's items (it draws at 50 and 250), under hover texts (500) and item tooltips (1000).
                capi.Render.Render2DLoadedTexture(mark, (float)b.renderX + (i % cols) * step + inset, (float)b.renderY + (i / cols) * step + inset, 350);
            }
        }

        /// <summary>Both badges at the current GUI scale.</summary>
        private void MakeMarks()
        {
            DisposeMarks();
            markScale = RuntimeEnv.GUIScale;
            closedMark = MakeMark(plus: true);
            openMark = MakeMark(plus: false);
        }

        /// <summary>
        /// Dark disc with a gold ring and a thick gold sign, drawn with Cairo: a font's "+" was too small to see,
        /// and RenderRectangle draws nothing in the GUI pass.
        /// </summary>
        private LoadedTexture MakeMark(bool plus)
        {
            int size = Math.Max(10, (int)Math.Ceiling(GuiElement.scaled(MarkSize)));
            double r = size / 2.0, ring = Math.Max(1, size / 13.0), line = Math.Max(2, size / 6.5), arm = size * 0.26;
            using var surface = new Cairo.ImageSurface(Cairo.Format.Argb32, size, size);
            using var ctx = new Cairo.Context(surface);
            ctx.Arc(r, r, r - ring / 2 - 0.5, 0, 2 * Math.PI);
            ctx.SetSourceRGBA(0.1, 0.08, 0.06, 0.85);
            ctx.FillPreserve();
            ctx.LineWidth = ring;
            ctx.SetSourceRGBA(1, 0.82, 0.4, 1);
            ctx.Stroke();
            ctx.LineWidth = line;
            ctx.LineCap = Cairo.LineCap.Round;
            ctx.MoveTo(r - arm, r);
            ctx.LineTo(r + arm, r);
            if (plus)
            {
                ctx.MoveTo(r, r - arm);
                ctx.LineTo(r, r + arm);
            }
            ctx.Stroke();
            var tex = new LoadedTexture(capi);
            capi.Gui.LoadOrUpdateCairoTexture(surface, true, ref tex);
            return tex;
        }

        private void DisposeMarks()
        {
            closedMark?.Dispose();
            openMark?.Dispose();
            closedMark = openMark = null;
        }

        public override void Dispose()
        {
            base.Dispose();
            DisposeMarks();
        }

        /// <summary>"All mods" plus every mod whose name or id contains the mod search text. The current choice always stays listed.</summary>
        private (string[] values, string[] names) ModChoices()
        {
            string q = modSearch.Trim();
            var mods = jei.Items.ModList.Where(m => m.domain == modFilter || q.Length == 0
                || m.name.Contains(q, StringComparison.OrdinalIgnoreCase) || m.domain.Contains(q, StringComparison.OrdinalIgnoreCase));
            return (new[] { "" }.Concat(mods.Select(m => m.domain)).ToArray(),
                    new[] { L.T("All mods") }.Concat(mods.Select(m => m.name)).ToArray());
        }

        private void OnModSearch(string text)
        {
            if ((text ?? "") == modSearch) return;
            modSearch = text ?? "";
            GuiElementDropDown dd = SingleComposer?.GetDropDown("mod");
            if (dd == null) return;
            var (values, names) = ModChoices();
            dd.SetList(values, names);
            dd.SetSelectedIndex(Math.Max(0, Array.IndexOf(values, modFilter)));
        }

        private void UpdateTabs()
        {
            for (int i = 0; i < 3; i++) SingleComposer?.GetToggleButton("tab" + i)?.SetValue((int)mode == i);
        }

        private void SetMode(ListMode m)
        {
            mode = m;
            UpdateTabs();
            first = 0;
            Refresh();
        }

        /// <summary>Called when bookmarks or history change, so those tabs stay current.</summary>
        public void OnListsChanged(bool force = false)
        {
            if (IsOpened() && (force || mode != ListMode.Items)) Refresh(keepPage: true);
        }

        private void OnSearch(string text)
        {
            if (text == query) return;
            query = text ?? "";
            first = 0;
            Refresh();
        }

        private void OnModSelected(string code, bool selected)
        {
            modFilter = code ?? "";
            first = 0;
            Refresh();
        }

        private void CycleFilter()
        {
            jei.Config.Filter = (ItemFilter)(((int)jei.Config.Filter + 1) % 3);
            jei.SaveConfig();
            first = 0;
            craftableNow = null;
            if (mode != ListMode.Items) mode = ListMode.Items;
            Compose(); // button label and hover text change
        }

        private void CycleSort()
        {
            jei.Config.Sort = (SortOrder)(((int)jei.Config.Sort + 1) % SortLabels.Length);
            jei.SaveConfig();
            first = 0;
            Compose(); // button label and hover text change
        }

        private void OnCheatToggled(bool on)
        {
            jei.Config.CheatMode = on;
            jei.SaveConfig();
        }

        private void Refresh(bool keepPage = false)
        {
            if (!keepPage) first = 0;
            switch (mode)
            {
                case ListMode.Bookmarks:
                    hits = Plain(jei.Items.Filter(query, null, KeysToIndices(jei.Config.Bookmarks)));
                    break;
                case ListMode.Recent:
                    hits = Plain(jei.Items.Filter(query, null, KeysToIndices(jei.Config.History)));
                    break;
                default:
                    ItemStack[] stacks = jei.Items.Stacks;
                    System.Func<int, bool> pre = null;
                    if (jei.Config.Filter == ItemFilter.HasRecipe) pre = i => jei.Items.HasRecipe(i);
                    else if (jei.Config.Filter == ItemFilter.CraftableNow)
                    {
                        craftableNow = jei.CraftableNow();
                        HashSet<CollectibleObject> set = craftableNow;
                        pre = i => set.Contains(stacks[i].Collectible);
                    }
                    if (modFilter.Length > 0)
                    {
                        System.Func<int, bool> inner = pre;
                        string domain = modFilter;
                        pre = i => jei.Items.Domains[i] == domain && (inner == null || inner(i));
                    }
                    if (jei.Config.Hidden.Count > 0)
                    {
                        var hidden = new HashSet<int>(KeysToIndices(jei.Config.Hidden));
                        System.Func<int, bool> inner2 = pre;
                        pre = i => !hidden.Contains(i) && (inner2 == null || inner2(i));
                    }
                    List<int> found = jei.Items.Filter(query, pre);
                    bool searching = query.Trim().Length > 0;
                    matched = searching ? new HashSet<int>(found) : null;
                    jei.Items.Sort(found, jei.Config.Sort); // before collapsing, so each group shows its first item in this order
                    // A search lists every matching variant; without one, each variant group takes one slot until clicked open.
                    hits = searching ? Plain(found) : ItemIndex.Collapse(found, jei.Items.GroupOf, openGroups);
                    break;
            }
            ShowPage();
            TintMatches();
        }

        private static List<(int, VariantSlot)> Plain(List<int> indices) => indices.Select(i => (i, VariantSlot.Item)).ToList();

        private void ToggleGroup(int group)
        {
            if (!openGroups.Remove(group)) openGroups.Add(group);
            Refresh(keepPage: true);
            // An opened group near the bottom would continue on the next page: scroll down by rows until its last
            // variant shows, but never past the group's own slot.
            int head = hits.FindIndex(h => h.kind == VariantSlot.Open && jei.Items.GroupOf(h.index) == group);
            if (head < 0 || inv == null) return;
            int end = head;
            while (end + 1 < hits.Count && hits[end + 1].kind == VariantSlot.Member) end++;
            if (end < first + inv.Count) return;
            first = Math.Min(head / cols * cols, end / cols * cols - (inv.Count - cols));
            ShowPage();
        }

        // ---- Search matches in your own inventory and open containers ----------------------------------------

        private HashSet<int> matched;                               // stack indices matching the current Items search
        private readonly Dictionary<ItemSlot, string> tinted = new(); // tinted slot, its own background colour before

        private void TintMatches()
        {
            ClearMatchTints();
            if (!jei.Config.HighlightMatches || matched == null || mode != ListMode.Items || !IsOpened()) return;
            foreach (ItemSlot slot in Sources.Gather(capi, 0).Movable)
            {
                if (slot?.Itemstack == null || !matched.Contains(jei.Items.IndexOf(slot.Itemstack))) continue;
                tinted[slot] = slot.HexBackgroundColor;
                slot.HexBackgroundColor = "#3c7a3c";
            }
        }

        private void ClearMatchTints()
        {
            foreach (var (slot, color) in tinted) slot.HexBackgroundColor = color;
            tinted.Clear();
        }

        /// <summary>Rebuilds the list (settings such as MaxColumns changed).</summary>
        public void Recompose()
        {
            if (IsOpened()) Compose(); else needsCompose = true;
        }

        /// <summary>Puts the keyboard cursor into the search field (Ctrl+F).</summary>
        public void FocusSearch()
        {
            GuiElementTextInput input = SingleComposer?.GetTextInput("search");
            if (input == null) return;
            Focus();
            SingleComposer.FocusElement(input.TabIndex);
        }

        private List<int> KeysToIndices(List<string> keys)
        {
            var seen = new HashSet<int>();
            var result = new List<int>();
            foreach (string k in keys)
            {
                int i = jei.Items.IndexOfKey(k);
                if (i >= 0 && seen.Add(i)) result.Add(i);
            }
            return result;
        }

        /// <summary>List position of the last page's first slot (page-aligned); 0 for an empty list.</summary>
        private int LastPageStart(int n) => hits.Count == 0 ? 0 : (hits.Count - 1) / n * n;

        private void FlipPage(int dir)
        {
            if (inv == null) return;
            int n = inv.Count;
            // Wrap around like JEI. Steps from a scrolled position (see ToggleGroup) keep it until the first page.
            if (dir > 0) first = first + n >= hits.Count ? 0 : first + n;
            else first = first <= 0 ? LastPageStart(n) : Math.Max(0, first - n);
            ShowPage();
        }

        private void ShowPage()
        {
            if (inv == null) return;
            int n = inv.Count;
            if (pageKinds.Length != n) pageKinds = new VariantSlot[n];
            int pages = Math.Max(1, (hits.Count + n - 1) / n);
            if (first >= hits.Count || first < 0) first = Math.Max(0, Math.Min(first, LastPageStart(n))); // the list got shorter
            int pageNo = Math.Min(pages, (int)Math.Round((double)first / n) + 1);
            ItemStack[] stacks = jei.Items.Stacks;
            for (int i = 0; i < n; i++)
            {
                int idx = first + i;
                VariantSlot kind = idx < hits.Count ? hits[idx].kind : VariantSlot.Item;
                inv[i].Itemstack = idx < hits.Count ? stacks[hits[idx].index] : null;
                inv[i].HexBackgroundColor = kind is VariantSlot.Open or VariantSlot.Member ? GroupTint : null;
                pageKinds[i] = kind;
                inv.DirtySlots.Add(i);
            }
            if (query.Contains('#') && jei.Items.TooltipProgress < 1)
            {
                SingleComposer?.GetDynamicText("page")?.SetNewText($"indexing tooltips {jei.Items.TooltipProgress * 100:0}%");
                return;
            }
            string empty = hits.Count > 0 ? "" : mode switch
            {
                ListMode.Bookmarks => "  - press A over an item",
                ListMode.Recent => "  - nothing viewed yet",
                _ => ""
            };
            SingleComposer?.GetDynamicText("page")?.SetNewText($"{pageNo} / {pages}   ({hits.Count}){empty}");
        }

        public override void OnMouseDown(MouseEvent args)
        {
            lastButton = args.Button;
            base.OnMouseDown(args);
        }

        public override void OnMouseWheel(MouseWheelEventArgs args)
        {
            // Shift + wheel cycles the hover preview through the item's recipes.
            if (RecipeLayout.ShiftHeld(capi) && jei.CyclePreview(args.delta > 0 ? -1 : 1)) { args.SetHandled(true); return; }
            // An open mod dropdown scrolls its own list; otherwise the wheel flips pages.
            bool dropDownOpen = SingleComposer?.GetDropDown("mod")?.listMenu?.IsOpened == true;
            if (!dropDownOpen && SingleComposer != null && SingleComposer.Bounds.PointInside(capi.Input.MouseX, capi.Input.MouseY))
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
            bool right = lastButton == EnumMouseButton.Right;
            // Left click on a variant group opens or closes it in place, cheat mode too; right click acts on the item shown.
            int pos = first + index;
            VariantSlot kind = pos < hits.Count ? hits[pos].kind : VariantSlot.Item;
            if (!right && !RecipeLayout.CtrlHeld(capi) && kind is VariantSlot.Closed or VariantSlot.Open)
            {
                int group = jei.Items.GroupOf(hits[pos].index);
                capi.Event.EnqueueMainThreadTask(() => ToggleGroup(group), "jeiforvs-group");
                return false;
            }
            if (RecipeLayout.CtrlHeld(capi))
            {
                // A closed group stands for all its variants: hiding only the one shown would just bring up the next.
                ItemStack[] targets = kind == VariantSlot.Closed ? jei.Items.VariantsOf(stack).OrderBy(v => v == stack ? 0 : 1).ToArray() : new[] { stack }; // shown one first, for the chat line
                if (RecipeLayout.ShiftHeld(capi)) capi.Event.EnqueueMainThreadTask(() => { jei.ToggleHidden(targets); Refresh(keepPage: true); }, "jeiforvs-hide");
                else jei.Find(targets);
                return false;
            }
            if (jei.Config.CheatMode && jei.CanCheat)
            {
                jei.Give(stack, right ? 1 : stack.Collectible.MaxStackSize);
                return false;
            }
            capi.Event.EnqueueMainThreadTask(() => jei.Show(stack, right), "jeiforvs-show");
            return false;
        }
    }
}
