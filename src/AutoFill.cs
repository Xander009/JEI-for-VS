using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace NeiForVS
{
    /// <summary>
    /// Moves ingredients from the hotbar/backpack into the 3x3 crafting grid using the same
    /// move packets as manual clicks, so the server validates every transfer.
    /// </summary>
    public static class AutoFill
    {
        private const int GridSize = 3;

        private class ItemType
        {
            public ItemStack Sample;
            public readonly List<ItemSlot> Slots = new();
            public int Total;
        }

        /// <summary>Player storage the grid may pull from / return to. Backpack slots 0-3 hold the bags themselves.</summary>
        private static List<ItemSlot> StorageSlots(ICoreClientAPI capi)
        {
            var slots = new List<ItemSlot>();
            IPlayerInventoryManager im = capi.World.Player.InventoryManager;
            IInventory hotbar = im.GetHotbarInventory();
            if (hotbar != null) for (int i = 0; i < Math.Min(10, hotbar.Count); i++) slots.Add(hotbar[i]);
            IInventory backpack = im.GetOwnInventory(GlobalConstants.backpackInvClassName);
            if (backpack != null) for (int i = 4; i < backpack.Count; i++) slots.Add(backpack[i]);
            return slots;
        }

        private static List<ItemType> GroupByType(ICoreClientAPI capi, IEnumerable<ItemSlot> slots)
        {
            var types = new List<ItemType>();
            foreach (ItemSlot slot in slots)
            {
                ItemStack s = slot?.Itemstack;
                if (s == null) continue;
                ItemType t = types.Find(x => x.Sample.Equals(capi.World, s, GlobalConstants.IgnoredStackAttributes));
                if (t == null) types.Add(t = new ItemType { Sample = s });
                t.Slots.Add(slot);
                t.Total += s.StackSize;
            }
            return types;
        }

        /// <summary>
        /// Picks one item type per distinct ingredient (cells sharing an ingredient must hold the same variant)
        /// and returns how many crafts that allows, capped at maxCrafts. 0 means something is missing.
        /// </summary>
        private static int Plan(ICoreClientAPI capi, RecipeEntry e, List<ItemType> types, int maxCrafts,
            out Dictionary<CraftingRecipeIngredient, ItemType> chosen, bool[] missing)
        {
            chosen = new Dictionary<CraftingRecipeIngredient, ItemType>();
            var cellsPerIng = new Dictionary<CraftingRecipeIngredient, int>();
            foreach (Ing ing in e.Inputs)
                if (ing?.Cri != null) cellsPerIng[ing.Cri] = cellsPerIng.TryGetValue(ing.Cri, out int n) ? n + 1 : 1;

            // shortcut: two different ingredients accepting the same item each count its full total; the move step then reports the shortfall
            int crafts = maxCrafts;
            foreach (var kv in cellsPerIng)
            {
                CraftingRecipeIngredient cri = kv.Key;
                int perCraft = cri.IsTool ? 1 : Math.Max(1, cri.Quantity);
                int best = 0;
                ItemType bestType = null;
                foreach (ItemType t in types)
                {
                    if (!Matches(cri, t.Sample)) continue;
                    int stackCap = cri.IsTool ? maxCrafts : t.Sample.Collectible.MaxStackSize / perCraft;
                    int byAmount = cri.IsTool ? (t.Total >= kv.Value ? maxCrafts : 0) : t.Total / (perCraft * kv.Value);
                    int possible = Math.Min(stackCap, byAmount);
                    if (possible > best) { best = possible; bestType = t; }
                }
                if (bestType != null) chosen[cri] = bestType;
                crafts = Math.Min(crafts, best);
                if (best == 0 && missing != null)
                    for (int i = 0; i < e.Inputs.Length; i++) if (e.Inputs[i]?.Cri == cri) missing[i] = true;
            }
            return crafts;
        }

        private static bool Matches(CraftingRecipeIngredient cri, ItemStack s)
        {
            try { return cri.SatisfiesAsIngredient(s, false); } catch { return false; }
        }

        /// <summary>Marks input cells the player cannot currently supply (for red slot tint). Cheap enough for a 1 Hz tick.</summary>
        public static bool[] MissingCells(ICoreClientAPI capi, RecipeEntry e)
        {
            var missing = new bool[e.Inputs.Length];
            if (e.Grid == null) return missing;
            var sources = StorageSlots(capi);
            IInventory grid = capi.World.Player.InventoryManager.GetOwnInventory(GlobalConstants.craftingInvClassName);
            if (grid != null) for (int i = 0; i < GridSize * GridSize; i++) sources.Add(grid[i]);
            Plan(capi, e, GroupByType(capi, sources), 1, out _, missing);
            return missing;
        }

        /// <summary>Returns null on success, otherwise a message for the player.</summary>
        public static string Fill(ICoreClientAPI capi, RecipeEntry e, bool max)
        {
            IClientPlayer player = capi.World.Player;
            if (e.Grid == null) return "Only crafting grid recipes can be filled.";
            if (e.Grid.Width > GridSize || e.Grid.Height > GridSize) return "Recipe is larger than the crafting grid.";
            if (player.WorldData.CurrentGameMode == EnumGameMode.Creative || player.WorldData.CurrentGameMode == EnumGameMode.Spectator)
                return "The crafting grid is only available in survival.";

            IPlayerInventoryManager im = player.InventoryManager;
            IInventory grid = im.GetOwnInventory(GlobalConstants.craftingInvClassName);
            if (grid == null) return "Crafting grid not found.";
            List<ItemSlot> storage = StorageSlots(capi);

            // Check before touching anything, counting what is already in the grid as available.
            var all = new List<ItemSlot>(storage);
            for (int i = 0; i < GridSize * GridSize; i++) all.Add(grid[i]);
            if (Plan(capi, e, GroupByType(capi, all), 1, out _, null) == 0) return "Missing ingredients.";

            // 1. Return current grid contents to storage.
            for (int i = 0; i < GridSize * GridSize; i++)
            {
                ItemSlot src = grid[i];
                if (src.Empty) continue;
                MoveToStorage(capi, src, storage);
                if (!src.Empty) return "Not enough inventory space to clear the crafting grid.";
            }

            // 2. Plan against storage only and move.
            int crafts = Plan(capi, e, GroupByType(capi, storage), max ? 64 : 1, out var chosen, null);
            if (crafts == 0) return "Missing ingredients.";

            int w = e.Grid.Width;
            for (int cell = 0; cell < e.Inputs.Length; cell++)
            {
                Ing ing = e.Inputs[cell];
                if (ing?.Cri == null || !chosen.TryGetValue(ing.Cri, out ItemType type)) continue;
                ItemSlot target = grid[(cell / w) * GridSize + cell % w];
                int need = ing.Cri.IsTool ? 1 : Math.Max(1, ing.Cri.Quantity) * crafts;
                foreach (ItemSlot src in type.Slots)
                {
                    if (need <= 0) break;
                    if (src.Empty || !src.Itemstack.Equals(capi.World, type.Sample, GlobalConstants.IgnoredStackAttributes)) continue;
                    need -= Move(capi, src, target, Math.Min(need, src.StackSize));
                }
                if (need > 0) return "Some ingredients could not be moved.";
            }
            return null;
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
