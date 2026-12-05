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
    /// storage. Missing intermediates are expanded through a crafting-grid recipe (up to 4 levels deep). Tools (saw,
    /// knife, hammer) are left out: crafting keeps them, so they are neither needed per craft nor ever crafted.
    /// </summary>
    public static class Planner
    {
        public class Line
        {
            public ItemStack Stack;
            public int Need, Have, Craft; // Craft: how many of Need you would craft instead of gather
        }

        /// <param name="steps">If given, gets the grid crafts to do, in order: intermediates before what they go into, the recipe itself last.</param>
        public static List<Line> Plan(JeiSystem jei, ICoreClientAPI capi, RecipeEntry entry, int crafts, List<(RecipeEntry recipe, int crafts)> steps = null)
        {
            Sources src = Sources.Gather(capi, jei.Config.StorageRadius);
            var stock = new Dictionary<CollectibleObject, int>();
            foreach (ItemSlot s in src.Movable.Concat(src.Grid).Concat(src.Nearby))
                if (s?.Itemstack?.Collectible is CollectibleObject c) stock[c] = stock.GetValueOrDefault(c) + s.StackSize;
            return Plan(entry, crafts, stock, ing => ing.Alts(jei.Items), jei.Recipes.RecipesFor, steps);
        }

        /// <summary>The planning itself, on a stock count; alts gives the items an input accepts, recipesFor the recipes of an item.</summary>
        internal static List<Line> Plan(RecipeEntry entry, int crafts, Dictionary<CollectibleObject, int> stock,
            System.Func<Ing, ItemStack[]> alts, System.Func<ItemStack, List<RecipeEntry>> recipesFor, List<(RecipeEntry recipe, int crafts)> steps = null)
        {
            var lines = new List<Line>();
            var spare = new Dictionary<CollectibleObject, int>(); // crafted beyond the need: one log makes 12 boards
            // Items being crafted further up. A recipe that eats one of them would loop: papyrus cut out of a hand basket,
            // planned for that same hand basket.
            var visiting = new HashSet<CollectibleObject>();
            if (entry.Output?.Collectible != null) visiting.Add(entry.Output.Collectible);

            void Expand(RecipeEntry r, int n, int depth)
            {
                foreach (var (ing, qty) in Consumed(r, alts)) Need(ing, qty * n, depth);
            }

            void Need(Ing ing, int qty, int depth)
            {
                // Of the accepted items, plan with one not being crafted further up, then the one you have most of.
                ItemStack pick = alts(ing).OrderBy(a => visiting.Contains(a.Collectible))
                    .ThenByDescending(a => stock.GetValueOrDefault(a.Collectible)).FirstOrDefault();
                if (pick == null) return;
                CollectibleObject c = pick.Collectible;
                Line line = lines.Find(l => l.Stack.Collectible == c);
                if (line == null) lines.Add(line = new Line { Stack = Ing.WithSize(pick, 1) }); // before its ingredients: reads top-down
                line.Need += qty;
                int take = Math.Min(stock.GetValueOrDefault(c), qty);
                stock[c] = stock.GetValueOrDefault(c) - take;
                line.Have += take;
                int fromSpare = Math.Min(spare.GetValueOrDefault(c), qty - take);
                spare[c] = spare.GetValueOrDefault(c) - fromSpare;
                line.Craft += fromSpare;
                int missing = qty - take - fromSpare;
                if (missing <= 0 || depth >= 4 || visiting.Contains(c)) return;

                RecipeEntry r = RecipeFor(pick, recipesFor(pick), alts, stock, visiting);
                if (r == null) return;
                int n = (missing + r.Output.StackSize - 1) / r.Output.StackSize;
                line.Craft += missing;
                spare[c] = spare.GetValueOrDefault(c) + n * r.Output.StackSize - missing;
                visiting.Add(c);
                Expand(r, n, depth + 1);
                visiting.Remove(c);
                steps?.Add((r, n)); // after its own ingredients' steps
            }

            Expand(entry, Math.Max(1, crafts), 0);
            if (entry.Grid != null) steps?.Add((entry, Math.Max(1, crafts)));
            return lines;
        }

        /// <summary>
        /// Consumed inputs per craft: cells taking the same items are summed (a bookshelf's 7 board cells are one need of 7,
        /// so one craft of 12 boards covers them). Tools are left out.
        /// </summary>
        private static List<(Ing ing, int qty)> Consumed(RecipeEntry r, System.Func<Ing, ItemStack[]> alts)
        {
            var result = new List<(Ing ing, int qty)>();
            var keys = new List<string>();
            foreach (Ing ing in r.Inputs)
            {
                if (ing == null || ing.IsTool) continue;
                string key = string.Join(",", alts(ing).Select(ItemIndex.KeyOf));
                int at = keys.IndexOf(key);
                if (at >= 0) { result[at] = (result[at].ing, result[at].qty + ing.Qty); continue; }
                keys.Add(key);
                result.Add((ing, ing.Qty));
            }
            return result;
        }

        /// <summary>
        /// The grid recipe to craft an item with: none that only takes items being crafted further up (that would loop),
        /// and of the rest the one with the fewest inputs you lack, the first on a tie.
        /// </summary>
        private static RecipeEntry RecipeFor(ItemStack item, List<RecipeEntry> recipes, System.Func<Ing, ItemStack[]> alts,
            Dictionary<CollectibleObject, int> stock, HashSet<CollectibleObject> visiting)
        {
            RecipeEntry best = null;
            int bestLacking = int.MaxValue;
            foreach (RecipeEntry r in recipes)
            {
                if (r.Grid == null || r.Output == null || r.Output.StackSize <= 0) continue;
                List<(Ing ing, int qty)> inputs = Consumed(r, alts);
                if (inputs.Any(p => alts(p.ing).All(a => a.Collectible == item.Collectible || visiting.Contains(a.Collectible)))) continue;
                int lacking = inputs.Count(p => !alts(p.ing).Any(a => stock.GetValueOrDefault(a.Collectible) >= p.qty));
                if (lacking < bestLacking) { best = r; bestLacking = lacking; }
            }
            return best;
        }

        /// <summary>Plans the cases from the 1.0.9 screenshots on made-up items. Null when fine, else what failed.</summary>
        public static string SelfCheck()
        {
            int id = 0;
            Item Make(string code) => new Item(++id) { Code = new AssetLocation("game", code) };
            Item board = Make("plank-birch"), log = Make("log-birch"), saw = Make("saw-steel"), blade = Make("sawblade-copper"), stick = Make("stick"),
                shelf = Make("bookshelf"), basket = Make("handbasket"), papyrus = Make("papyrus"), knife = Make("knife-flint"), stool = Make("stool"), table = Make("table");
            Ing Use(Item c, int n = 1) => new Ing(new ItemStack(c), n);
            Ing Tool(Item c) => new Ing(new CraftingRecipeIngredient { Type = EnumItemClass.Item, Code = c.Code, IsTool = true }, 1);
            RecipeEntry Grid(Item output, int n, params Ing[] inputs) => new() { Category = "Crafting", Grid = new GridRecipe(), Inputs = inputs, Output = new ItemStack(output, n) };
            RecipeEntry Cells(Item output, int cells, Item input, int n = 1) => Grid(output, 1, Enumerable.Range(0, cells).Select(_ => Use(input, n)).ToArray());

            var recipes = new Dictionary<CollectibleObject, List<RecipeEntry>>
            {
                [board] = new() { Grid(board, 12, Tool(saw), Use(log)) },
                [saw] = new() { Grid(saw, 1, Use(blade), Use(stick)) },
                [papyrus] = new() { Grid(papyrus, 2, Use(basket), Tool(knife)) }, // cutting a basket back up
                [knife] = new() { Grid(knife, 1, Use(stick)) },
                [stool] = new() { Cells(stool, 3, board) },
            };
            ItemStack[] Alts(Ing ing) => ing.Fixed != null ? new[] { ing.Fixed } : Array.Empty<ItemStack>(); // tools never get here
            List<RecipeEntry> For(ItemStack s) => recipes.GetValueOrDefault(s.Collectible) ?? new List<RecipeEntry>();
            string Run(RecipeEntry e, int crafts, Dictionary<CollectibleObject, int> stock)
            {
                var steps = new List<(RecipeEntry recipe, int crafts)>();
                List<Line> lines = Plan(e, crafts, stock, Alts, For, steps);
                return string.Join("; ", lines.Select(l => $"{l.Stack.Collectible.Code.Path} {l.Have}/{l.Need} craft {l.Craft}"))
                    + " | " + string.Join(", ", steps.Select(x => $"{x.recipe.Output.Collectible.Code.Path} x{x.crafts}"));
            }

            // Seven board cells are one need; one log makes 12; the saw is never planned, let alone crafted.
            string got = Run(Cells(shelf, 7, board), 1, new() { [board] = 1, [log] = 6, [saw] = 1 });
            if (got != "plank-birch 1/7 craft 6; log-birch 1/1 craft 0 | plank-birch x1, bookshelf x1") return "bookshelf: " + got;
            // The only papyrus recipe eats a hand basket, the item being planned: no loop, no knife.
            got = Run(Cells(basket, 5, papyrus, 2), 1, new());
            if (got != "papyrus 0/10 craft 0 | handbasket x1") return "hand basket: " + got;
            // Two bookshelves: 14 boards, 1 held, 13 crafted in two crafts of 12.
            got = Run(Cells(shelf, 7, board), 2, new() { [board] = 1, [log] = 6 });
            if (got != "plank-birch 1/14 craft 13; log-birch 2/2 craft 0 | plank-birch x2, bookshelf x2") return "two bookshelves: " + got;
            // Leftovers carry over: the stool's 3 boards come from the 10 left after crafting the table's 2.
            got = Run(Grid(table, 1, Use(board), Use(board), Use(stool)), 1, new() { [log] = 5 });
            if (got != "plank-birch 0/5 craft 5; log-birch 1/1 craft 0; stool 0/1 craft 1 | plank-birch x1, stool x1, table x1") return "table: " + got;
            return null;
        }
    }

    /// <summary>
    /// Shopping list HUD for one planned recipe; recounts every 2 seconds as you gather. -1 / +1 change how many crafts
    /// it plans; Craft crafts them into the inventory, missing intermediates first.
    /// </summary>
    public class GuiShoppingList : HudElement
    {
        private const int MaxRows = 14;
        private const double Top = 52;       // the item rows start under the title and the button row
        private readonly JeiSystem jei;
        private RecipeEntry entry;
        private int crafts;
        private long tickId;
        private bool crafting;
        private EnumMouseButton lastButton;

        public GuiShoppingList(ICoreClientAPI capi, JeiSystem jei) : base(capi) { this.jei = jei; }

        // Buttons take clicks while the cursor is free (inventory open); while you walk around, clicks go to the world.
        public override bool ShouldReceiveMouseEvents() => IsOpened() && !capi.Input.MouseGrabbed;
        public override bool ShouldReceiveKeyboardEvents() => false;

        public bool Shows(RecipeEntry e) => IsOpened() && entry == e;

        public void Show(RecipeEntry e, int n)
        {
            entry = e;
            crafts = Math.Max(1, n);
            crafting = false;
            Compose();
            if (!IsOpened()) TryOpen();
        }

        public void Hide()
        {
            entry = null;
            crafting = false; // a running Craft stops before its next grid load
            if (IsOpened()) TryClose();
        }

        private void Compose()
        {
            if (entry == null) return;
            List<Planner.Line> lines = Planner.Plan(jei, capi, entry, crafts);
            int rows = Math.Min(MaxRows, lines.Count);
            double s = GuiItemList.SlotStep;
            var inv = new DummyInventory(capi, Math.Max(1, rows));
            CairoFont small = CairoFont.WhiteSmallText();

            ElementBounds bg = ElementBounds.Fill.WithFixedPadding(GuiStyle.ElementToDialogPadding);
            bg.BothSizing = ElementSizing.FitToChildren;
            ElementBounds dialog = ElementStdBounds.AutosizedMainDialog.WithAlignment(EnumDialogArea.LeftTop).WithFixedAlignmentOffset(10, 60);
            ElementBounds headB = ElementBounds.Fixed(0, 0, 300, 20);
            ElementBounds lessB = ElementBounds.Fixed(0, 22, 36, 24), moreB = ElementBounds.Fixed(40, 22, 36, 24), craftB = ElementBounds.Fixed(84, 22, 90, 24);
            ElementBounds gridB = ElementStdBounds.SlotGrid(EnumDialogArea.None, 0, Top, 1, Math.Max(1, rows));
            bg.WithChildren(headB, lessB, moreB, gridB);

            SingleComposer?.Dispose();
            GuiComposer c = capi.Gui.CreateCompo("jeiforvs-shopping", dialog)
                .AddShadedDialogBG(bg, false)
                .BeginChildElements(bg)
                .AddStaticText(L.F("Plan: {0}x {1}", crafts, ItemIndex.SafeName(entry.Output)), small, headB)
                .AddSmallButton("-1", () => { int d = Step(); Defer(() => Change(-d)); return true; }, lessB)
                .AddHoverText(L.T("Fewer crafts (Shift: 10 fewer)"), small, 200, lessB)
                .AddSmallButton("+1", () => { int d = Step(); Defer(() => Change(d)); return true; }, moreB)
                .AddHoverText(L.T("More crafts (Shift: 10 more)"), small, 200, moreB);
            if (entry.Grid != null)
            {
                bg.WithChildren(craftB);
                c.AddSmallButton(crafting ? L.T("Crafting...") : L.T("Craft"), () => { Defer(Craft); return true; }, craftB)
                 .AddHoverText(L.T("Craft the plan into your inventory: missing intermediates first, then this item. Takes from your inventory and open containers (nearby containers too if the server runs JEI). Keep the inventory open."), small, 300, craftB);
            }
            for (int i = 0; i < rows; i++)
            {
                Planner.Line l = lines[i];
                inv[i].Itemstack = l.Stack;
                bool done = l.Have >= l.Need;
                string text = $"{l.Have}/{l.Need}  {ItemIndex.SafeName(l.Stack)}" + (l.Craft > 0 ? $"  (craft {l.Craft})" : "");
                ElementBounds tb = ElementBounds.Fixed(s + 6, Top + i * s + (s - 18) / 2, 260, 20);
                bg.WithChildren(tb);
                c.AddStaticText(text, done ? CairoFont.WhiteSmallText().WithColor(new double[] { 0.6, 0.9, 0.6, 1 }) : CairoFont.WhiteSmallText(), tb);
            }
            if (lines.Count > rows)
            {
                ElementBounds restB = ElementBounds.Fixed(0, Top + rows * s + 4, 300, 20);
                bg.WithChildren(restB);
                c.AddStaticText(L.F("... and {0} more", lines.Count - rows), CairoFont.WhiteDetailText(), restB);
            }
            c.AddItemSlotGrid(inv, null, 1, gridB, "items");
            SingleComposer = c.EndChildElements().Compose();
            // The window takes clicks now: a slot click must never lift the display stack onto the cursor (a client-only ghost item).
            SingleComposer.GetSlotGrid("items").CanClickSlot = index =>
            {
                ItemStack stack = inv[index]?.Itemstack;
                bool uses = lastButton == EnumMouseButton.Right;
                if (stack != null) Defer(() => jei.Show(stack, uses));
                return false;
            };
        }

        public override void OnMouseDown(MouseEvent args)
        {
            lastButton = args.Button;
            base.OnMouseDown(args);
        }

        private int Step() => RecipeLayout.ShiftHeld(capi) ? 10 : 1;

        // Rebuilding the composer from inside one of its own button handlers is unsafe; run it after the event.
        private void Defer(Action a) => capi.Event.EnqueueMainThreadTask(a, "jeiforvs-plan");

        private void Change(int delta)
        {
            crafts = Math.Clamp(crafts + delta, 1, 999);
            Compose();
        }

        private void Craft()
        {
            if (crafting || entry?.Grid == null) return;
            var steps = new List<(RecipeEntry recipe, int crafts)>();
            Planner.Plan(jei, capi, entry, crafts, steps);
            jei.EnsureInventoryOpen();
            crafting = true;
            Compose(); // button reads "Crafting..."
            RunStep(entry, steps, 0, 0);
        }

        /// <summary>
        /// One grid load of steps[i] (done of its crafts made so far): fill the grid with as many crafts as the inventory has room
        /// for, take the output, then wait for the server's answer before the next load, which may need what this one made.
        /// </summary>
        private void RunStep(RecipeEntry planned, List<(RecipeEntry recipe, int crafts)> steps, int i, int done)
        {
            if (!crafting || entry != planned) return; // closed, or another recipe planned meanwhile
            while (i < steps.Count && done >= steps[i].crafts) { i++; done = 0; }
            if (i >= steps.Count) { Finish(null); return; }
            RecipeEntry r = steps[i].recipe;
            if (!jei.InventoryOpen) { Finish(L.T("Crafting stopped: the inventory was closed.")); return; }
            string error = AutoFill.Fill(capi, jei, r, steps[i].crafts - done, false, false, out int filled);
            if (filled == 0) { Finish(L.F("Crafting stopped at {0}: {1}", ItemIndex.SafeName(r.Output), error ?? L.T("Missing ingredients."))); return; }
            // Counted after filling, since the ingredients that left the inventory make room too; a smaller load frees less,
            // so count again until the output fits. Ends: every round lays out fewer crafts.
            for (int fit; (fit = AutoFill.CraftsThatFit(capi, r.Output, filled)) < filled;)
            {
                if (fit > 0) AutoFill.Fill(capi, jei, r, fit, false, false, out filled);
                if (fit == 0 || filled == 0) { Finish(L.F("Crafting stopped: no room in your inventory for {0}.", ItemIndex.SafeName(r.Output))); return; }
            }
            AutoFill.TakeOutput(capi);
            int next = i, made = done + filled;
            AutoFill.AfterServerCraft(capi, r, () => RunStep(planned, steps, next, made));
        }

        private void Finish(string error)
        {
            crafting = false;
            if (error != null) capi.TriggerIngameError(this, "jeiforvs-craft", error);
            else capi.ShowChatMessage(L.F("[JEI] Crafted {0}x {1}", crafts * Math.Max(1, entry.Output.StackSize), ItemIndex.SafeName(entry.Output)));
            Compose();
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
