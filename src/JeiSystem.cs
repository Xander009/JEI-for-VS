using System.Collections.Generic;
using System.Diagnostics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace JeiForVS
{
    public class JeiSystem : ModSystem
    {
        private const string ConfigFile = "jeiforvs.json";

        private ICoreClientAPI capi;
        private GuiItemList list;
        private GuiRecipeView view;
        private GuiRecipePreview preview;
        private GuiDialog inventoryDialog;
        private long hookListenerId, hoverListenerId;
        private bool standalone; // list opened by hotkey rather than alongside the inventory

        private ItemSlot hoverSlot;
        private ItemStack hoverStack;
        private long hoverSince;

        private HashSet<CollectibleObject> craftableCache;
        private long craftableAt;

        public JeiConfig Config { get; private set; }
        public ItemIndex Items { get; private set; }
        public RecipeIndex Recipes { get; private set; }

        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Client;

        // After the survival mod, so its handbook hotkeys and stack cache exist when we take them over.
        public override double ExecuteOrder() => 1.0;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            Config = LoadConfig();

            api.Input.RegisterHotKey("jeiforvs-recipes", "JEI: Show recipes of hovered item", GlKeys.R, HotkeyType.GUIOrOtherControls);
            api.Input.SetHotKeyHandler("jeiforvs-recipes", _ => ShowHovered(false));
            api.Input.RegisterHotKey("jeiforvs-uses", "JEI: Show uses of hovered item", GlKeys.U, HotkeyType.GUIOrOtherControls);
            api.Input.SetHotKeyHandler("jeiforvs-uses", _ => ShowHovered(true));
            api.Input.RegisterHotKey("jeiforvs-bookmark", "JEI: Bookmark hovered item", GlKeys.A, HotkeyType.GUIOrOtherControls);
            api.Input.SetHotKeyHandler("jeiforvs-bookmark", _ => BookmarkHovered());
            api.Input.RegisterHotKey("jeiforvs-toggle", "JEI: Toggle item list next to inventory", GlKeys.O, HotkeyType.GUIOrOtherControls, false, true, false);
            api.Input.SetHotKeyHandler("jeiforvs-toggle", _ => ToggleWithInventory());

            api.Event.LevelFinalize += OnLevelFinalize;

            // Debug: lists every stack with its variant group, to find items the grouping misses.
            api.ChatCommands.Create("jeidump").WithDescription("JEI: write all items and their variant groups to jeidump.txt")
                .HandleWith(_ =>
                {
                    if (Items == null) return TextCommandResult.Error("Not indexed yet.");
                    string path = System.IO.Path.Combine(Vintagestory.API.Config.GamePaths.DataPath, "jeidump.txt");
                    Items.Dump(path);
                    return TextCommandResult.Success("Written to " + path);
                });
        }

        private JeiConfig LoadConfig()
        {
            JeiConfig cfg = null;
            try { cfg = capi.LoadModConfig<JeiConfig>(ConfigFile); } catch { }
            cfg ??= new JeiConfig();
            cfg.Sanitize();
            try { capi.StoreModConfig(cfg, ConfigFile); } catch { }
            return cfg;
        }

        public void SaveConfig()
        {
            try { capi.StoreModConfig(Config, ConfigFile); } catch { }
        }

        private void OnLevelFinalize()
        {
            // All indexing happens here, behind the loading screen, never when a dialog opens.
            var sw = Stopwatch.StartNew();
            Items = new ItemIndex(capi);
            long itemsMs = sw.ElapsedMilliseconds;
            Recipes = new RecipeIndex(capi, Items);
            Items.AttachRecipes(Recipes.HasRecipe);
            Mod.Logger.Notification("Indexed {0} stacks in {1} ms and {2} recipes in {3} ms",
                Items.Stacks.Length, itemsMs, Recipes.Count, sw.ElapsedMilliseconds - itemsMs);

            list = new GuiItemList(capi, this);
            view = new GuiRecipeView(capi, this);
            preview = new GuiRecipePreview(capi, this);

            if (Config.HandbookOpensJei)
            {
                if (capi.Input.HotKeys.ContainsKey("handbook")) capi.Input.SetHotKeyHandler("handbook", OnHandbookKey);
                if (capi.Input.HotKeys.ContainsKey("selectionhandbook")) capi.Input.SetHotKeyHandler("selectionhandbook", OnHandbookKey);
            }

            if (!TryHookInventory()) hookListenerId = capi.Event.RegisterGameTickListener(_ => TryHookInventory(), 500);
            hoverListenerId = capi.Event.RegisterGameTickListener(OnHoverTick, 100);
        }

        private bool TryHookInventory()
        {
            if (inventoryDialog != null) return true;
            foreach (GuiDialog d in capi.Gui.LoadedGuis)
            {
                if (d?.ToggleKeyCombinationCode != "inventorydialog") continue;
                inventoryDialog = d;
                d.OnOpened += OnInventoryOpened;
                d.OnClosed += OnInventoryClosed;
                if (hookListenerId != 0) capi.Event.UnregisterGameTickListener(hookListenerId);
                hookListenerId = 0;
                return true;
            }
            return false;
        }

        private void OnInventoryOpened()
        {
            if (!Config.ShowWithInventory || list.IsOpened()) return;
            standalone = false;
            list.TryOpen(false); // inventory keeps keyboard focus
        }

        private void OnInventoryClosed()
        {
            if (standalone) return;
            list.TryClose();
            view.TryClose();
            preview.Hide();
        }

        public void EnsureInventoryOpen()
        {
            if (inventoryDialog != null && !inventoryDialog.IsOpened()) inventoryDialog.TryOpen();
        }

        private bool ToggleWithInventory()
        {
            if (list == null) return true;
            Config.ShowWithInventory = !Config.ShowWithInventory;
            SaveConfig();
            if (!Config.ShowWithInventory) { list.TryClose(); preview.Hide(); }
            else if (inventoryDialog?.IsOpened() == true) OnInventoryOpened();
            capi.ShowChatMessage("[JEI] Item list next to inventory: " + (Config.ShowWithInventory ? "on" : "off"));
            return true;
        }

        private bool OnHandbookKey(KeyCombination kc)
        {
            if (list == null) return true;
            ItemStack stack = capi.World.Player.InventoryManager.CurrentHoveredSlot?.Itemstack;
            if (kc != null && kc.Shift)
            {
                BlockPos pos = capi.World.Player.CurrentBlockSelection?.Position;
                if (pos != null) stack = capi.World.BlockAccessor.GetBlock(pos).OnPickBlock(capi.World, pos);
            }

            if (stack != null)
            {
                if (!view.Show(stack, false) && !view.Show(stack, true)) NoRecipes(stack);
                return true;
            }

            if (list.IsOpened())
            {
                list.TryClose();
                view.TryClose();
                preview.Hide();
            }
            else
            {
                standalone = inventoryDialog?.IsOpened() != true;
                list.TryOpen();
            }
            return true;
        }

        private bool ShowHovered(bool uses)
        {
            ItemStack stack = capi.World.Player?.InventoryManager.CurrentHoveredSlot?.Itemstack;
            if (stack == null || view == null) return false; // let other mods use the key outside inventories
            Show(stack, uses);
            return true;
        }

        public void Show(ItemStack stack, bool uses)
        {
            preview?.Hide();
            if (!view.Show(stack, uses)) NoRecipes(stack, uses);
        }

        private void NoRecipes(ItemStack stack, bool uses = false)
        {
            capi.TriggerIngameError(this, "jeiforvs-none", (uses ? "No uses found for " : "No recipes found for ") + ItemIndex.SafeName(stack));
        }

        // ---- Hover preview -------------------------------------------------------------------------

        private void OnHoverTick(float dt)
        {
            if (!Config.HoverPreview || list == null || !list.IsOpened()) { preview?.Hide(); return; }

            ItemSlot slot = capi.World.Player?.InventoryManager.CurrentHoveredSlot;
            ItemStack stack = slot?.Itemstack;
            bool eligible = stack != null && (list.Owns(slot) || RecipeLayout.ShiftHeld(capi));
            if (!eligible)
            {
                hoverSlot = null;
                hoverStack = null;
                preview.Hide();
                return;
            }

            if (slot != hoverSlot || stack != hoverStack)
            {
                hoverSlot = slot;
                hoverStack = stack;
                hoverSince = capi.ElapsedMilliseconds;
                if (preview.ShownFor != null && preview.ShownFor != stack) preview.Hide();
                return;
            }

            if (preview.ShownFor == null && capi.ElapsedMilliseconds - hoverSince >= Config.HoverPreviewMs)
                preview.Show(stack, list.OuterWidth, capi.Input.MouseY);
        }

        // ---- Bookmarks and history -----------------------------------------------------------------

        public bool IsBookmarked(ItemStack stack)
        {
            string key = ItemIndex.KeyOf(stack);
            return key != null && Config.Bookmarks.Contains(key);
        }

        public void ToggleBookmark(ItemStack stack)
        {
            string key = ItemIndex.KeyOf(stack);
            if (key == null) return;
            bool added = !Config.Bookmarks.Remove(key);
            if (added) Config.Bookmarks.Insert(0, key);
            SaveConfig();
            list?.OnListsChanged();
            capi.ShowChatMessage($"[JEI] {(added ? "Bookmarked" : "Removed bookmark")}: {ItemIndex.SafeName(stack)}");
        }

        private bool BookmarkHovered()
        {
            ItemStack stack = capi.World.Player?.InventoryManager.CurrentHoveredSlot?.Itemstack;
            if (stack == null || list == null) return false;
            ToggleBookmark(stack);
            view?.Refresh();
            return true;
        }

        public void AddHistory(ItemStack stack)
        {
            string key = ItemIndex.KeyOf(stack);
            if (key == null || Config.HistorySize == 0) return;
            if (Config.History.Count > 0 && Config.History[0] == key) return;
            Config.History.Remove(key);
            Config.History.Insert(0, key);
            if (Config.History.Count > Config.HistorySize) Config.History.RemoveRange(Config.HistorySize, Config.History.Count - Config.HistorySize);
            SaveConfig();
            list?.OnListsChanged();
        }

        // ---- Craftable now -------------------------------------------------------------------------

        /// <summary>Collectibles craftable in the grid right now; recomputed at most once a second.</summary>
        public HashSet<CollectibleObject> CraftableNow()
        {
            long now = capi.ElapsedMilliseconds;
            if (craftableCache != null && now - craftableAt < 1000) return craftableCache;
            craftableCache = AutoFill.CraftableNow(capi, Recipes, Sources.Gather(capi, Config.StorageRadius, fresh: true));
            craftableAt = now;
            return craftableCache;
        }

        // ---- Cheat mode ----------------------------------------------------------------------------

        public bool CanCheat => capi.World?.Player?.HasPrivilege(Privilege.give) == true;

        /// <summary>Gives the stack via the server's /giveitem or /giveblock command, so normal privilege checks apply.</summary>
        public void Give(ItemStack stack, int quantity)
        {
            if (stack?.Collectible?.Code == null) return;
            string cmd = stack.Class == EnumItemClass.Block ? "/giveblock" : "/giveitem";
            string line = $"{cmd} {stack.Collectible.Code} {System.Math.Max(1, quantity)}";
            if (stack.Attributes is TreeAttribute ta && ta.Count > 0)
            {
                string json = null;
                try { json = ta.ToJsonToken(); } catch { }
                if (!string.IsNullOrEmpty(json)) line += $" {capi.World.Player.PlayerName} {json}";
            }
            capi.SendChatMessage(line);
        }

        public override void Dispose()
        {
            if (inventoryDialog != null)
            {
                inventoryDialog.OnOpened -= OnInventoryOpened;
                inventoryDialog.OnClosed -= OnInventoryClosed;
            }
            if (hoverListenerId != 0) capi?.Event.UnregisterGameTickListener(hoverListenerId);
            list?.TryClose();
            view?.TryClose();
            preview?.TryClose();
            list?.Dispose();
            view?.Dispose();
            preview?.Dispose();
            base.Dispose();
        }
    }
}
