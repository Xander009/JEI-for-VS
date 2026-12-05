using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace JeiForVS
{
    /// <summary>
    /// Moves ingredients from the hotbar/backpack and any open container into the 3x3 crafting grid using the
    /// same move packets as manual clicks, so the server validates every transfer.
    /// </summary>
    public static class AutoFill
    {
        private const int GridSize = 3;

        /// <summary>Per-cell availability for the slot tint.</summary>
        public enum Have : byte { Yes, NearbyOnly, No }

        private class ItemType
        {
            public ItemStack Sample;
            public readonly List<ItemSlot> Slots = new();
            public int Total;
        }

        private static List<ItemType> GroupByType(ICoreClientAPI capi, IEnumerable<ItemSlot> slots)
        {
            var types = new List<ItemType>();
            foreach (ItemSlot slot in slots)
            {
                ItemStack s = slot?.Itemstack;
                if (s == null) continue;
                ItemType t = types.Find(x => x.Sample.Collectible == s.Collectible && x.Sample.Equals(capi.World, s, GlobalConstants.IgnoredStackAttributes));
                if (t == null) types.Add(t = new ItemType { Sample = s });
                t.Slots.Add(slot);
                t.Total += s.StackSize;
            }
            return types;
        }

        /// <summary>
        /// Picks an item type for every cell (the matching type you hold most of, so cells with the same
        /// ingredient get the same variant), then sums the per-craft demand of all cells sharing a type.
        /// Returns how many crafts that stock allows, capped at maxCrafts and the stack size. 0 means something is missing.
        /// </summary>
        private static int Plan(RecipeEntry e, List<ItemType> types, int maxCrafts,
            out ItemType[] cellType, bool[] missing)
        {
            cellType = new ItemType[e.Inputs.Length];
            var demand = new Dictionary<ItemType, int>();  // items consumed per craft
            var tools = new Dictionary<ItemType, int>();   // tool cells (not consumed, one item each)
            int crafts = maxCrafts;

            for (int cell = 0; cell < e.Inputs.Length; cell++)
            {
                Ing ing = e.Inputs[cell];
                if (ing?.Cri == null) continue;
                ItemType best = null;
                foreach (ItemType t in types)
                    if ((best == null || t.Total > best.Total) && ing.Matches(t.Sample)) best = t;
                if (best == null) { crafts = 0; continue; }
                cellType[cell] = best;

                if (ing.IsTool)
                {
                    tools[best] = tools.GetValueOrDefault(best) + 1;
                    continue;
                }
                int perCraft = ing.Qty;
                demand[best] = demand.GetValueOrDefault(best) + perCraft;
                crafts = Math.Min(crafts, best.Sample.Collectible.MaxStackSize / perCraft);
            }

            foreach (var (t, perCraft) in demand)
                crafts = Math.Min(crafts, (t.Total - tools.GetValueOrDefault(t)) / perCraft);
            foreach (var (t, count) in tools)
                if (t.Total < count) crafts = 0;
            crafts = Math.Max(0, crafts);

            if (crafts == 0 && missing != null)
            {
                for (int cell = 0; cell < e.Inputs.Length; cell++)
                {
                    if (e.Inputs[cell]?.Cri == null) continue;
                    ItemType t = cellType[cell];
                    missing[cell] = t == null
                        || t.Total < demand.GetValueOrDefault(t) + tools.GetValueOrDefault(t);
                }
            }
            return crafts;
        }

        private static List<ItemType> InReach(ICoreClientAPI capi, Sources src) =>
            (List<ItemType>)(src.InReachTypes ??= GroupByType(capi, src.Movable.Concat(src.Grid)));

        private static List<ItemType> Everything(ICoreClientAPI capi, Sources src) =>
            (List<ItemType>)(src.AllTypes ??= GroupByType(capi, src.Movable.Concat(src.Grid).Concat(src.Nearby)));

        /// <summary>Availability of each input cell: in reach (inventory, grid, open containers), only in nearby storage, or not at all.</summary>
        public static Have[] MissingCells(ICoreClientAPI capi, RecipeEntry e, Sources src)
        {
            var result = new Have[e.Inputs.Length];
            var inReach = src.Movable.Concat(src.Grid);

            if (e.Grid != null)
            {
                var missing = new bool[e.Inputs.Length];
                Plan(e, InReach(capi, src), 1, out _, missing);
                if (!missing.Any(m => m)) return result;
                var missingAll = new bool[e.Inputs.Length];
                if (src.Nearby.Count > 0) Plan(e, Everything(capi, src), 1, out _, missingAll);
                else missingAll = missing;
                for (int i = 0; i < result.Length; i++)
                    result[i] = !missing[i] ? Have.Yes : missingAll[i] ? Have.No : Have.NearbyOnly;
                return result;
            }

            // Non-grid recipes: just "do you have any of it". Quantities depend on the station, so they are not checked.
            for (int i = 0; i < e.Inputs.Length; i++)
            {
                Ing ing = e.Inputs[i];
                if (ing == null) continue;
                if (inReach.Any(s => ing.Matches(s?.Itemstack))) result[i] = Have.Yes;
                else if (src.Nearby.Any(s => ing.Matches(s?.Itemstack))) result[i] = Have.NearbyOnly;
                else result[i] = Have.No;
            }
            return result;
        }

        /// <summary>Collectibles with at least one grid recipe craftable from everything in reach plus nearby storage.</summary>
        public static HashSet<CollectibleObject> CraftableNow(ICoreClientAPI capi, RecipeIndex recipes, Sources src)
        {
            var types = Everything(capi, src);
            var set = new HashSet<CollectibleObject>();
            if (types.Count == 0) return set;
            var held = new HashSet<CollectibleObject>(types.Select(t => t.Sample.Collectible));
            foreach (RecipeEntry e in recipes.GridEntries)
            {
                if (set.Contains(e.Output.Collectible)) continue;
                if (e.Grid.Width > GridSize || e.Grid.Height > GridSize) continue;
                // Fast reject: a cell that takes exactly one item you don't have anywhere.
                if (e.Inputs.Any(i => i?.ExactCollectible is CollectibleObject c && !held.Contains(c))) continue;
                if (Plan(e, types, 1, out _, null) > 0) set.Add(e.Output.Collectible);
            }
            return set;
        }

        /// <summary>
        /// Adds count crafts to the grid (topping it up if it already holds this recipe), or as many as
        /// possible when max is set. Returns null on success, otherwise a message for the player.
        /// </summary>
        /// <summary>
        /// Nearby container slots the server may move from (JEI installed on the server, within its pull radius).
        /// Moves from them are batched into one PullRequest; the server checks access and syncs both inventories.
        /// </summary>
        private class Puller
        {
            public readonly Dictionary<ItemSlot, (BlockPos pos, int slot)> Remote = new();
            public readonly Dictionary<ItemSlot, int> Taken = new();  // already requested per slot (the client copy doesn't change)
            public readonly PullRequest Request = new();
            public IList<ItemSlot> Grid;
            public int Available(ItemSlot s) => s.StackSize - Taken.GetValueOrDefault(s);
        }

        private static Puller pull; // set only during Fill

        public static string Fill(ICoreClientAPI capi, JeiSystem jei, RecipeEntry e, int count, bool max) => Fill(capi, jei, e, count, max, true, out _);

        /// <param name="topUp">False: never add to a grid already laid out for this recipe; clear it and lay out count crafts (the plan's Craft).</param>
        /// <param name="filled">Crafts this call laid out in the grid; 0 when it laid out none (and for top-ups).</param>
        public static string Fill(ICoreClientAPI capi, JeiSystem jei, RecipeEntry e, int count, bool max, bool topUp, out int filled)
        {
            pull = null;
            try { return FillInner(capi, jei, e, count, max, topUp, out filled); }
            finally
            {
                if (pull?.Request.Moves.Count > 0) jei.SendPull(pull.Request);
                pull = null;
            }
        }

        /// <summary>
        /// Takes the crafting grid's output like a shift-click: crafts everything the grid holds into the inventory.
        /// The same packet as the click, so the server crafts from its own copy of the grid (also items it pulled from chests,
        /// which the client doesn't show yet).
        /// </summary>
        public static void TakeOutput(ICoreClientAPI capi)
        {
            IInventory grid = capi.World.Player.InventoryManager.GetOwnInventory(GlobalConstants.craftingInvClassName);
            int output = GridSize * GridSize;
            if (grid == null || grid.Count <= output) return;
            var op = new ItemStackMoveOperation(capi.World, EnumMouseButton.Left, EnumModifierKey.SHIFT, EnumMergePriority.AutoMerge)
            {
                ActingPlayer = capi.World.Player,
                RequestedQuantity = grid[output].StackSize
            };
            object packet = grid.ActivateSlot(output, grid[output], ref op);
            if (packet is object[] packets) foreach (object p in packets) capi.Network.SendPacketClient(p);
            else if (packet != null) capi.Network.SendPacketClient(packet);
        }

        /// <summary>
        /// How many of the given crafts' output the hotbar and backpack can take now (into empty slots that accept it, or onto
        /// stacks of the same item). A shift-click on the output drops what doesn't fit, on a server for anyone to pick up.
        /// Open containers aren't counted, so this errs on the safe side.
        /// </summary>
        public static int CraftsThatFit(ICoreClientAPI capi, ItemStack output, int crafts)
        {
            int per = Math.Max(1, output.StackSize), want = per * crafts, room = 0;
            int max = output.Collectible.MaxStackSize;
            var probe = new DummySlot(output);
            foreach (ItemSlot slot in Sources.Gather(capi, 0, fresh: true).Player)
            {
                if (slot.Empty) { if (slot.CanHold(probe)) room += Math.Min(max, slot.MaxSlotStackSize); }
                else if (slot.Itemstack.Equals(capi.World, output, GlobalConstants.IgnoredStackAttributes)) room += Math.Max(0, Math.Min(max, slot.MaxSlotStackSize) - slot.StackSize);
                if (room >= want) return crafts;
            }
            return room / per;
        }

        /// <summary>
        /// Calls done once the server's answer to the craft just sent (TakeOutput) is in, so the next step sees what the server
        /// really made: crafting-grid updates from the server (they fire SlotModified; the client's own guess fired its events
        /// during TakeOutput, before this listens), then 200 ms without more of them (the server may answer the clearing, the
        /// filling and the craft in separate ticks, ~33 ms apart), with the recipe's consumed cells empty. Gives up after maxMs,
        /// e.g. when the server crafted less.
        /// </summary>
        public static void AfterServerCraft(ICoreClientAPI capi, RecipeEntry e, Action done, int maxMs = 5000)
        {
            var grid = capi.World.Player.InventoryManager.GetOwnInventory(GlobalConstants.craftingInvClassName) as InventoryBase;
            if (grid == null) { capi.Event.RegisterCallback(_ => done(), 500); return; }
            bool heard = false;
            long start = capi.ElapsedMilliseconds, last = start, tick = 0;
            void OnSlot(int slotId) { heard = true; last = capi.ElapsedMilliseconds; }
            grid.SlotModified += OnSlot;
            tick = capi.Event.RegisterGameTickListener(_ =>
            {
                long now = capi.ElapsedMilliseconds;
                bool settled = heard && now - last >= 200 && ConsumedCellsEmpty(e, grid);
                if (!settled && now - start < maxMs) return;
                capi.Event.UnregisterGameTickListener(tick);
                grid.SlotModified -= OnSlot;
                done();
            }, 50);
        }

        private static bool ConsumedCellsEmpty(RecipeEntry e, IInventory grid)
        {
            int w = e.Grid.Width;
            for (int cell = 0; cell < e.Inputs.Length; cell++)
            {
                Ing ing = e.Inputs[cell];
                if (ing?.Cri == null || ing.IsTool) continue;
                if (!grid[(cell / w) * GridSize + cell % w].Empty) return false;
            }
            return true;
        }

        private static string FillInner(ICoreClientAPI capi, JeiSystem jei, RecipeEntry e, int count, bool max, bool topUp, out int filled)
        {
            filled = 0;
            IClientPlayer player = capi.World.Player;
            if (e.Grid == null) return L.T("Only crafting grid recipes can be filled.");
            if (e.Grid.Width > GridSize || e.Grid.Height > GridSize) return L.T("Recipe is larger than the crafting grid.");
            if (player.WorldData.CurrentGameMode == EnumGameMode.Creative || player.WorldData.CurrentGameMode == EnumGameMode.Spectator)
                return L.T("The crafting grid is only available in survival.");

            Sources src = Sources.Gather(capi, jei.PullRadius, fresh: true);
            if (src.Grid.Count < GridSize * GridSize) return L.T("Crafting grid not found.");
            List<ItemSlot> storage = src.Movable.ToList();
            if (jei.PullRadius > 0)
            {
                pull = new Puller { Grid = src.Grid };
                foreach (var (pos, inv) in src.NearbyContainers)
                    for (int i = 0; i < inv.Count; i++)
                        if (inv[i] != null && !inv[i].Empty) pull.Remote[inv[i]] = (pos, i);
                storage.AddRange(pull.Remote.Keys); // own inventory first, so it is used before containers
            }

            count = Math.Max(1, count);
            // Grid already laid out for this recipe: top every cell up by count more crafts.
            if (!max && topUp)
            {
                string added = TryAddCrafts(capi, e, src.Grid, storage, count, out bool handled);
                if (handled) { Sources.Invalidate(); return added; }
            }

            // Check before touching anything, counting what is already in the grid as available.
            if (Plan(e, GroupByType(capi, storage.Concat(src.Grid)), 1, out _, null) == 0) return L.T("Missing ingredients.");

            // 1. Return current grid contents to the player's own inventory.
            foreach (ItemSlot slot in src.Grid)
            {
                if (slot.Empty) continue;
                MoveToStorage(capi, slot, src.Player);
                if (!slot.Empty) return L.T("Not enough inventory space to clear the crafting grid.");
            }

            // 2. Plan against storage only and move.
            int crafts = Plan(e, GroupByType(capi, storage), max ? 64 : count, out ItemType[] cellType, null);
            if (crafts == 0) return L.T("Missing ingredients.");

            int w = e.Grid.Width;
            for (int cell = 0; cell < e.Inputs.Length; cell++)
            {
                Ing ing = e.Inputs[cell];
                ItemType type = cellType[cell];
                if (ing?.Cri == null || type == null) continue;
                ItemSlot target = src.Grid[(cell / w) * GridSize + cell % w];
                int need = ing.IsTool ? 1 : ing.Qty * crafts;
                foreach (ItemSlot from in type.Slots)
                {
                    if (need <= 0) break;
                    if (from.Empty || !from.Itemstack.Equals(capi.World, type.Sample, GlobalConstants.IgnoredStackAttributes)) continue;
                    need -= Move(capi, from, target, Math.Min(need, from.StackSize));
                }
                if (need > 0) return L.T("Some ingredients could not be moved.");
            }
            Sources.Invalidate();
            filled = crafts;
            return !max && crafts < count ? L.F("Only had enough for {0} of {1} crafts.", crafts, count) : null;
        }

        /// <summary>
        /// If the grid holds exactly this recipe's layout with at least one craft, adds up to count more crafts' worth
        /// to every consumed cell (fewer if stock or stack size runs out). handled=false means the layout doesn't match
        /// and the caller should clear and refill.
        /// </summary>
        private static string TryAddCrafts(ICoreClientAPI capi, RecipeEntry e, IList<ItemSlot> grid, List<ItemSlot> storage, int count, out bool handled)
        {
            handled = false;
            int w = e.Grid.Width;
            var used = new bool[GridSize * GridSize];
            var cellSlots = new ItemSlot[e.Inputs.Length];
            int current = int.MaxValue;

            for (int cell = 0; cell < e.Inputs.Length; cell++)
            {
                int idx = (cell / w) * GridSize + cell % w;
                used[idx] = true;
                ItemSlot gs = grid[idx];
                Ing ing = e.Inputs[cell];
                if (ing?.Cri == null)
                {
                    if (!gs.Empty) return null;
                    continue;
                }
                if (gs.Empty || !ing.Matches(gs.Itemstack)) return null;
                cellSlots[cell] = gs;
                if (!ing.IsTool) current = Math.Min(current, gs.StackSize / ing.Qty);
            }
            for (int i = 0; i < used.Length; i++) if (!used[i] && !grid[i].Empty) return null;
            if (current == int.MaxValue || current == 0) return null;

            handled = true;
            // Try the full count first, then fewer, until stack sizes and stock allow it.
            List<(ItemSlot slot, int need)> needs = null;
            int added = count;
            for (; added > 0; added--)
            {
                needs = Needs(capi, e, cellSlots, storage, current + added);
                if (needs != null) break;
            }
            if (added == 0) return L.T("Not enough ingredients or grid space for another craft.");

            foreach (var (slot, need0) in needs)
            {
                int need = need0;
                ItemStack sample = slot.Itemstack.Clone();
                foreach (ItemSlot src in storage)
                {
                    if (need <= 0) break;
                    if (src.Empty || !src.Itemstack.Equals(capi.World, sample, GlobalConstants.IgnoredStackAttributes)) continue;
                    need -= Move(capi, src, slot, Math.Min(need, src.StackSize));
                }
                if (need > 0) return L.T("Some ingredients could not be moved.");
            }
            return added < count ? L.F("Only had enough for {0} of {1} more crafts.", added, count) : null;
        }

        /// <summary>What each consumed cell needs to reach target crafts, or null if a stack would overflow or stock is short.</summary>
        private static List<(ItemSlot slot, int need)> Needs(ICoreClientAPI capi, RecipeEntry e, ItemSlot[] cellSlots, List<ItemSlot> storage, int target)
        {
            var needs = new List<(ItemSlot slot, int need)>();
            var perType = new List<(ItemStack sample, int need)>();
            for (int cell = 0; cell < e.Inputs.Length; cell++)
            {
                Ing ing = e.Inputs[cell];
                if (ing?.Cri == null || ing.IsTool) continue;
                ItemSlot gs = cellSlots[cell];
                int want = target * ing.Qty;
                if (want > gs.Itemstack.Collectible.MaxStackSize) return null;
                int need = want - gs.StackSize;
                if (need <= 0) continue;
                needs.Add((gs, need));
                int t = perType.FindIndex(p => p.sample.Equals(capi.World, gs.Itemstack, GlobalConstants.IgnoredStackAttributes));
                if (t < 0) perType.Add((gs.Itemstack, need));
                else perType[t] = (perType[t].sample, perType[t].need + need);
            }
            foreach (var (sample, need) in perType)
            {
                int have = 0;
                foreach (ItemSlot s in storage)
                    if (!s.Empty && s.Itemstack.Equals(capi.World, sample, GlobalConstants.IgnoredStackAttributes)) have += s.StackSize;
                if (have < need) return null;
            }
            return needs;
        }

        private static void MoveToStorage(ICoreClientAPI capi, ItemSlot src, List<ItemSlot> storage)
        {
            // Merge into matching stacks first, then empty slots.
            foreach (ItemSlot dst in storage)
            {
                if (src.Empty) return;
                if (!dst.Empty && dst.Itemstack.Equals(capi.World, src.Itemstack, GlobalConstants.IgnoredStackAttributes))
                    Move(capi, src, dst, src.StackSize);
            }
            foreach (ItemSlot dst in storage)
            {
                if (src.Empty) return;
                if (dst.Empty && dst.CanHold(src)) Move(capi, src, dst, src.StackSize);
            }
        }

        private static int Move(ICoreClientAPI capi, ItemSlot src, ItemSlot dst, int quantity)
        {
            if (quantity <= 0 || src.Empty) return 0;
            if (pull != null && pull.Remote.TryGetValue(src, out var at))
            {
                int gridSlot = pull.Grid.IndexOf(dst);
                quantity = Math.Min(quantity, pull.Available(src));
                if (gridSlot < 0 || quantity <= 0) return 0;
                pull.Taken[src] = pull.Taken.GetValueOrDefault(src) + quantity;
                pull.Request.Moves.Add(new PullMove { X = at.pos.X, Y = at.pos.Y, Z = at.pos.Z, Slot = at.slot,
                    Code = src.Itemstack.Collectible.Code.ToString(), Quantity = quantity, GridSlot = gridSlot });
                return quantity; // optimistic: the server's sync shows the real result
            }
            var op = new ItemStackMoveOperation(capi.World, EnumMouseButton.Left, 0, EnumMergePriority.DirectMerge, quantity)
            {
                ActingPlayer = capi.World.Player
            };
            int before = dst.StackSize;
            object packet = capi.World.Player.InventoryManager.TryTransferTo(src, dst, ref op);
            if (packet != null) capi.Network.SendPacketClient(packet);
            return dst.StackSize - before;
        }
    }
}
