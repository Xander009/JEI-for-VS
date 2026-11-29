using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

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
        /// Picks one item type per distinct ingredient (cells sharing an ingredient must hold the same variant)
        /// and returns how many crafts that allows, capped at maxCrafts. 0 means something is missing.
        /// </summary>
        private static int Plan(RecipeEntry e, List<ItemType> types, int maxCrafts,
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
                if (best == 0)
                {
                    if (missing == null) return 0; // caller only wants yes/no
                    for (int i = 0; i < e.Inputs.Length; i++) if (e.Inputs[i]?.Cri == cri) missing[i] = true;
                }
            }
            return crafts;
        }

        private static bool Matches(CraftingRecipeIngredient cri, ItemStack s)
        {
            // Cheap reject before the attribute / wildcard check; this runs for every recipe in "craftable now".
            if (cri.MatchingType == EnumRecipeMatchType.Exact && cri.ResolvedItemStack != null && cri.ResolvedItemStack.Collectible != s.Collectible) return false;
            try { return cri.SatisfiesAsIngredient(s, false); } catch { return false; }
        }

        /// <summary>Availability of each input cell: in reach (inventory, grid, open containers), only in nearby storage, or not at all.</summary>
        public static Have[] MissingCells(ICoreClientAPI capi, RecipeEntry e, Sources src)
        {
            var result = new Have[e.Inputs.Length];
            var inReach = src.Movable.Concat(src.Grid);

            if (e.Grid != null)
            {
                var missing = new bool[e.Inputs.Length];
                Plan(e, GroupByType(capi, inReach), 1, out _, missing);
                if (!missing.Any(m => m)) return result;
                var missingAll = new bool[e.Inputs.Length];
                if (src.Nearby.Count > 0) Plan(e, GroupByType(capi, inReach.Concat(src.Nearby)), 1, out _, missingAll);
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
            var types = GroupByType(capi, src.Movable.Concat(src.Grid).Concat(src.Nearby));
            var set = new HashSet<CollectibleObject>();
            if (types.Count == 0) return set;
            foreach (RecipeEntry e in recipes.GridEntries)
            {
                if (set.Contains(e.Output.Collectible)) continue;
                if (e.Grid.Width > GridSize || e.Grid.Height > GridSize) continue;
                if (Plan(e, types, 1, out _, null) > 0) set.Add(e.Output.Collectible);
            }
            return set;
        }

        /// <summary>Returns null on success, otherwise a message for the player.</summary>
        public static string Fill(ICoreClientAPI capi, RecipeEntry e, bool max)
        {
            IClientPlayer player = capi.World.Player;
            if (e.Grid == null) return "Only crafting grid recipes can be filled.";
            if (e.Grid.Width > GridSize || e.Grid.Height > GridSize) return "Recipe is larger than the crafting grid.";
            if (player.WorldData.CurrentGameMode == EnumGameMode.Creative || player.WorldData.CurrentGameMode == EnumGameMode.Spectator)
                return "The crafting grid is only available in survival.";

            Sources src = Sources.Gather(capi, 0, fresh: true);
            if (src.Grid.Count < GridSize * GridSize) return "Crafting grid not found.";
            List<ItemSlot> storage = src.Movable.ToList();

            // Check before touching anything, counting what is already in the grid as available.
            if (Plan(e, GroupByType(capi, storage.Concat(src.Grid)), 1, out _, null) == 0) return "Missing ingredients.";

            // 1. Return current grid contents to the player's own inventory.
            foreach (ItemSlot slot in src.Grid)
            {
                if (slot.Empty) continue;
                MoveToStorage(capi, slot, src.Player);
                if (!slot.Empty) return "Not enough inventory space to clear the crafting grid.";
            }

            // 2. Plan against storage only and move.
            int crafts = Plan(e, GroupByType(capi, storage), max ? 64 : 1, out var chosen, null);
            if (crafts == 0) return "Missing ingredients.";

            int w = e.Grid.Width;
            for (int cell = 0; cell < e.Inputs.Length; cell++)
            {
                Ing ing = e.Inputs[cell];
                if (ing?.Cri == null || !chosen.TryGetValue(ing.Cri, out ItemType type)) continue;
                ItemSlot target = src.Grid[(cell / w) * GridSize + cell % w];
                int need = ing.Cri.IsTool ? 1 : Math.Max(1, ing.Cri.Quantity) * crafts;
                foreach (ItemSlot from in type.Slots)
                {
                    if (need <= 0) break;
                    if (from.Empty || !from.Itemstack.Equals(capi.World, type.Sample, GlobalConstants.IgnoredStackAttributes)) continue;
                    need -= Move(capi, from, target, Math.Min(need, from.StackSize));
                }
                if (need > 0) return "Some ingredients could not be moved.";
            }
            Sources.Invalidate();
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
