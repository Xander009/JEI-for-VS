using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace JeiForVS
{
    /// <summary>
    /// Where ingredients can come from. Player and Opened slots can be moved from (the server knows those
    /// inventories are open); Nearby slots are only counted, for "craftable now" and the missing tints.
    /// </summary>
    public class Sources
    {
        public readonly List<ItemSlot> Player = new();  // hotbar + backpack contents
        public readonly List<ItemSlot> Opened = new();  // open chests, vessels, ...
        public readonly List<ItemSlot> Nearby = new();  // containers within the configured radius
        public readonly List<(BlockPos pos, IInventory inv)> NearbyContainers = new(); // where Nearby comes from (Find)
        public readonly List<ItemSlot> Grid = new();    // the player's 3x3 crafting grid
        internal object InReachTypes, AllTypes;          // AutoFill's item grouping, made once per snapshot

        private static Sources cached;
        private static long cachedAt;
        private static int cachedRadius;

        private static readonly HashSet<string> PlayerInvClasses = new()
        {
            GlobalConstants.hotBarInvClassName, GlobalConstants.backpackInvClassName, GlobalConstants.craftingInvClassName,
            GlobalConstants.mousecursorInvClassName, GlobalConstants.characterInvClassName, GlobalConstants.creativeInvClassName,
            GlobalConstants.groundInvClassName
        };

        public IEnumerable<ItemSlot> Movable { get { foreach (var s in Player) yield return s; foreach (var s in Opened) yield return s; } }

        /// <summary>Snapshot of all sources, reused for up to 1.5 s so per-tick callers (recipe view, list) stay cheap.</summary>
        public static Sources Gather(ICoreClientAPI capi, int radius, bool fresh = false)
        {
            long now = capi.ElapsedMilliseconds;
            if (!fresh && cached != null && cachedRadius == radius && now - cachedAt < 1500) return cached;

            var src = new Sources();
            IPlayerInventoryManager im = capi.World.Player.InventoryManager;
            IInventory hotbar = im.GetHotbarInventory();
            if (hotbar != null) for (int i = 0; i < Math.Min(10, hotbar.Count); i++) src.Player.Add(hotbar[i]);
            IInventory backpack = im.GetOwnInventory(GlobalConstants.backpackInvClassName);
            // Backpack slots 0-3 hold the bags themselves.
            if (backpack != null) for (int i = 4; i < backpack.Count; i++) src.Player.Add(backpack[i]);
            IInventory grid = im.GetOwnInventory(GlobalConstants.craftingInvClassName);
            if (grid != null) for (int i = 0; i < Math.Min(9, grid.Count); i++) src.Grid.Add(grid[i]);

            var seen = new HashSet<IInventory>();
            foreach (IInventory inv in im.OpenedInventories)
            {
                if (inv == null || PlayerInvClasses.Contains(inv.ClassName) || !seen.Add(inv)) continue;
                foreach (ItemSlot slot in inv) if (slot != null) src.Opened.Add(slot);
            }

            if (radius > 0) ScanNearby(capi, radius, seen, src.Nearby, src.NearbyContainers);

            cached = src;
            cachedAt = now;
            cachedRadius = radius;
            return src;
        }

        public static void Invalidate() => cached = null;

        // Containers the player opened this session. On a server only these count as nearby storage: the client also
        // receives the contents of other players' locked chests, and the tints must not reveal them.
        private static readonly HashSet<BlockPos> openedPositions = new();

        /// <summary>Remembers where the player's open containers are. Cheap; called from a 100 ms tick.</summary>
        public static void RememberOpened(ICoreClientAPI capi)
        {
            var im = capi.World?.Player?.InventoryManager;
            if (im == null) return;
            foreach (IInventory inv in im.OpenedInventories)
                if (inv is InventoryBase ib && ib.Pos != null && !PlayerInvClasses.Contains(inv.ClassName)) openedPositions.Add(ib.Pos.Copy());
        }

        public static void ForgetOpened() => openedPositions.Clear();

        private static void ScanNearby(ICoreClientAPI capi, int radius, HashSet<IInventory> seen, List<ItemSlot> into, List<(BlockPos, IInventory)> containers)
        {
            BlockPos p = capi.World.Player.Entity?.Pos?.AsBlockPos;
            if (p == null) return;
            const int cs = GlobalConstants.ChunkSize;
            int r2 = radius * radius;
            IBlockAccessor ba = capi.World.BlockAccessor;
            for (int cx = (p.X - radius) / cs; cx <= (p.X + radius) / cs; cx++)
            for (int cy = Math.Max(0, p.Y - radius) / cs; cy <= (p.Y + radius) / cs; cy++)
            for (int cz = (p.Z - radius) / cs; cz <= (p.Z + radius) / cs; cz++)
            {
                IWorldChunk chunk;
                try { chunk = ba.GetChunk(cx, cy, cz); } catch { continue; }
                var bes = chunk?.BlockEntities;
                if (bes == null) continue;
                foreach (var kv in bes)
                {
                    BlockPos bp = kv.Key;
                    if (bp == null || kv.Value is not IBlockEntityContainer bec) continue;
                    int dx = bp.X - p.X, dy = bp.Y - p.Y, dz = bp.Z - p.Z;
                    if (dx * dx + dy * dy + dz * dz > r2) continue;
                    if (!capi.IsSinglePlayer && !openedPositions.Contains(bp)) continue;
                    IInventory inv;
                    try { inv = bec.Inventory; } catch { continue; }
                    if (inv == null || !seen.Add(inv)) continue;
                    containers.Add((bp, inv));
                    foreach (ItemSlot slot in inv) if (slot != null && !slot.Empty) into.Add(slot);
                }
            }
        }
    }
}
