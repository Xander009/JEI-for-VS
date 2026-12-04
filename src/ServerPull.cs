using System;
using System.Collections.Generic;
using ProtoBuf;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace JeiForVS
{
    /// <summary>Server to client on join: the server runs JEI too, and pulls from containers within this radius.</summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class PullInfo
    {
        public int Radius;
    }

    /// <summary>Client to server: move these container slots into the player's crafting grid.</summary>
    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class PullRequest
    {
        public List<PullMove> Moves = new();
    }

    [ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
    public class PullMove
    {
        public int X, Y, Z;     // container position
        public int Slot;        // slot in the container's inventory
        public string Code;     // expected item code, so a changed slot is skipped
        public int Quantity;
        public int GridSlot;    // 0-8 in the crafting grid
    }

    public class JeiServerConfig
    {
        // Players with JEI can fill the crafting grid from containers within this many blocks (0 = off).
        // Every move is checked: distance, land claim access and reinforcement locks, like opening the container.
        public int PullRadius = 16;
    }

    /// <summary>
    /// Optional server half. Without it JEI is client-only and fills the grid from your inventory and open containers;
    /// with it the server also moves ingredients out of nearby containers you are allowed to use.
    /// </summary>
    public class JeiServerSystem : ModSystem
    {
        public const string Channel = "jeiforvs";
        private ICoreServerAPI sapi;
        private JeiServerConfig config;

        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

        public override void StartServerSide(ICoreServerAPI api)
        {
            sapi = api;
            try { config = api.LoadModConfig<JeiServerConfig>("jeiforvs-server.json"); } catch { }
            config ??= new JeiServerConfig();
            config.PullRadius = Math.Clamp(config.PullRadius, 0, 32);
            try { api.StoreModConfig(config, "jeiforvs-server.json"); } catch { }

            api.Network.RegisterChannel(Channel)
                .RegisterMessageType<PullInfo>()
                .RegisterMessageType<PullRequest>()
                .SetMessageHandler<PullRequest>(OnPull);
            api.Event.PlayerJoin += p => api.Network.GetChannel(Channel).SendPacket(new PullInfo { Radius = config.PullRadius }, p);
        }

        private void OnPull(IServerPlayer player, PullRequest req)
        {
            // Trust boundary: everything in the request is checked as if the player had opened the container by hand.
            if (config.PullRadius <= 0 || req?.Moves == null || req.Moves.Count > 64 || player?.Entity == null) return;
            IInventory grid = player.InventoryManager.GetOwnInventory(GlobalConstants.craftingInvClassName);
            if (grid == null) return;
            var reinforcement = sapi.ModLoader.GetModSystem<ModSystemBlockReinforcement>();
            double max2 = (config.PullRadius + 1.0) * (config.PullRadius + 1.0);

            foreach (PullMove m in req.Moves)
            {
                if (m == null || m.Quantity <= 0 || m.GridSlot < 0 || m.GridSlot >= Math.Min(9, grid.Count)) continue;
                var pos = new BlockPos(m.X, m.Y, m.Z);
                if (player.Entity.Pos.SquareDistanceTo(m.X + 0.5, m.Y + 0.5, m.Z + 0.5) > max2) continue;
                if (sapi.World.Claims.TestAccess(player, pos, EnumBlockAccessFlags.Use) != EnumWorldAccessResponse.Granted) continue;
                if (reinforcement?.IsLockedForInteract(pos, player) == true) continue;
                if (sapi.World.BlockAccessor.GetBlockEntity(pos) is not IBlockEntityContainer bec) continue;
                IInventory inv = bec.Inventory;
                if (inv == null || m.Slot < 0 || m.Slot >= inv.Count) continue;
                ItemSlot from = inv[m.Slot];
                if (from?.Itemstack?.Collectible?.Code?.ToString() != m.Code) continue;
                ItemSlot to = grid[m.GridSlot];
                int moved = from.TryPutInto(sapi.World, to, Math.Min(m.Quantity, from.StackSize));
                if (moved <= 0) continue;
                from.MarkDirty();
                to.MarkDirty();
                (bec as BlockEntity)?.MarkDirty(true);
            }
        }
    }
}
