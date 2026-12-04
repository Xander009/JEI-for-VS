using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace JeiForVS
{
    /// <summary>
    /// Crafting planner: what a recipe needs for N crafts, counted against your inventory, open containers and nearby
    /// storage. Missing intermediates are expanded through their first crafting-grid recipe (up to 4 levels deep).
    /// </summary>
    public static class Planner
    {
        public class Line
        {
            public ItemStack Stack;
            public int Need, Have, Craft; // Craft: how many of Need you would craft instead of gather
        }

        public static List<Line> Plan(JeiSystem jei, ICoreClientAPI capi, RecipeEntry entry, int crafts)
        {
            Sources src = Sources.Gather(capi, jei.Config.StorageRadius);
            var stock = new Dictionary<CollectibleObject, int>();
            foreach (ItemSlot s in src.Movable.Concat(src.Grid).Concat(src.Nearby))
                if (s?.Itemstack?.Collectible is CollectibleObject c) stock[c] = stock.GetValueOrDefault(c) + s.StackSize;

            var lines = new List<Line>();
            var visiting = new HashSet<CollectibleObject>();

            void Expand(RecipeEntry r, int n, int depth)
            {
                foreach (Ing ing in r.Inputs)
                    if (ing != null) Need(ing, ing.IsTool ? 1 : ing.Qty * n, depth);
            }

            void Need(Ing ing, int qty, int depth)
            {
                // Of the accepted items, plan with the one you have most of.
                ItemStack pick = ing.Alts(jei.Items).OrderByDescending(a => stock.GetValueOrDefault(a.Collectible)).FirstOrDefault();
                if (pick == null) return;
                CollectibleObject c = pick.Collectible;
                int have = stock.GetValueOrDefault(c);
                int take = Math.Min(have, qty);
                stock[c] = have - take;
                int missing = qty - take, craft = 0;
                if (missing > 0 && depth < 4 && !visiting.Contains(c))
                {
                    RecipeEntry r = jei.Recipes.RecipesFor(pick).FirstOrDefault(x => x.Grid != null && x.Output.StackSize > 0);
                    if (r != null)
                    {
                        craft = missing;
                        visiting.Add(c);
                        Expand(r, (missing + r.Output.StackSize - 1) / r.Output.StackSize, depth + 1);
                        visiting.Remove(c);
                    }
                }
                Line line = lines.Find(l => l.Stack.Collectible == c);
                if (line == null) lines.Add(line = new Line { Stack = Ing.WithSize(pick, 1) });
                line.Need += qty;
                line.Have += take;
                line.Craft += craft;
            }

            Expand(entry, Math.Max(1, crafts), 0);
            return lines;
        }
    }

    /// <summary>Shopping list HUD for one planned recipe; recounts every 2 seconds as you gather.</summary>
    public class GuiShoppingList : HudElement
    {
        private const int MaxRows = 14;
        private readonly JeiSystem jei;
        private RecipeEntry entry;
        private int crafts;
        private long tickId;

        public GuiShoppingList(ICoreClientAPI capi, JeiSystem jei) : base(capi) { this.jei = jei; }

        public override bool ShouldReceiveMouseEvents() => false;
        public override bool ShouldReceiveKeyboardEvents() => false;

        public bool Shows(RecipeEntry e) => IsOpened() && entry == e;

        public void Show(RecipeEntry e, int n)
        {
            entry = e;
            crafts = Math.Max(1, n);
            Compose();
            if (!IsOpened()) TryOpen();
        }

        public void Hide()
        {
            entry = null;
            if (IsOpened()) TryClose();
        }

        private void Compose()
        {
            if (entry == null) return;
            List<Planner.Line> lines = Planner.Plan(jei, capi, entry, crafts);
            int rows = Math.Min(MaxRows, lines.Count);
            double s = GuiItemList.SlotStep;
            var inv = new DummyInventory(capi, Math.Max(1, rows));

            ElementBounds bg = ElementBounds.Fill.WithFixedPadding(GuiStyle.ElementToDialogPadding);
            bg.BothSizing = ElementSizing.FitToChildren;
            ElementBounds dialog = ElementStdBounds.AutosizedMainDialog.WithAlignment(EnumDialogArea.LeftTop).WithFixedAlignmentOffset(10, 60);
            ElementBounds headB = ElementBounds.Fixed(0, 0, 300, 20);
            ElementBounds gridB = ElementStdBounds.SlotGrid(EnumDialogArea.None, 0, 24, 1, Math.Max(1, rows));
            bg.WithChildren(headB, gridB);

            SingleComposer?.Dispose();
            GuiComposer c = capi.Gui.CreateCompo("jeiforvs-shopping", dialog)
                .AddShadedDialogBG(bg, false)
                .BeginChildElements(bg)
                .AddStaticText(L.F("Plan: {0}x {1}", crafts, ItemIndex.SafeName(entry.Output)), CairoFont.WhiteSmallText(), headB);
            for (int i = 0; i < rows; i++)
            {
                Planner.Line l = lines[i];
                inv[i].Itemstack = l.Stack;
                bool done = l.Have >= l.Need;
                string text = $"{l.Have}/{l.Need}  {ItemIndex.SafeName(l.Stack)}" + (l.Craft > 0 ? $"  (craft {l.Craft})" : "");
                ElementBounds tb = ElementBounds.Fixed(s + 6, 24 + i * s + (s - 18) / 2, 260, 20);
                bg.WithChildren(tb);
                c.AddStaticText(text, done ? CairoFont.WhiteSmallText().WithColor(new double[] { 0.6, 0.9, 0.6, 1 }) : CairoFont.WhiteSmallText(), tb);
            }
            if (lines.Count > rows)
            {
                ElementBounds moreB = ElementBounds.Fixed(0, 24 + rows * s + 4, 300, 20);
                bg.WithChildren(moreB);
                c.AddStaticText(L.F("... and {0} more", lines.Count - rows), CairoFont.WhiteDetailText(), moreB);
            }
            c.AddItemSlotGrid(inv, null, 1, gridB, "items");
            SingleComposer = c.EndChildElements().Compose();
        }

        public override void OnGuiOpened()
        {
            base.OnGuiOpened();
            tickId = capi.Event.RegisterGameTickListener(_ => Compose(), 2000);
        }

        public override void OnGuiClosed()
        {
            base.OnGuiClosed();
            capi.Event.UnregisterGameTickListener(tickId);
        }
    }
}
