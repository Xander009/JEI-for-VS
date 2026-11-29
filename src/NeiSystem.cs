using System.Diagnostics;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace NeiForVS
{
    public class NeiSystem : ModSystem
    {
        private const string ConfigFile = "neiforvs.json";

        private ICoreClientAPI capi;
        private GuiItemList list;
        private GuiRecipeView view;
        private GuiDialog inventoryDialog;
        private long hookListenerId;
        private bool standalone; // list opened by hotkey rather than alongside the inventory

        public NeiConfig Config { get; private set; }
        public ItemIndex Items { get; private set; }
        public RecipeIndex Recipes { get; private set; }

        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Client;

        // After the survival mod, so its handbook hotkeys and stack cache exist when we take them over.
        public override double ExecuteOrder() => 1.0;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            Config = LoadConfig();

            api.Input.RegisterHotKey("neiforvs-recipes", "NEI: Show recipes of hovered item", GlKeys.R, HotkeyType.GUIOrOtherControls);
            api.Input.SetHotKeyHandler("neiforvs-recipes", _ => ShowHovered(false));
            api.Input.RegisterHotKey("neiforvs-uses", "NEI: Show uses of hovered item", GlKeys.U, HotkeyType.GUIOrOtherControls);
            api.Input.SetHotKeyHandler("neiforvs-uses", _ => ShowHovered(true));
            api.Input.RegisterHotKey("neiforvs-toggle", "NEI: Toggle item list next to inventory", GlKeys.O, HotkeyType.GUIOrOtherControls, false, true, false);
            api.Input.SetHotKeyHandler("neiforvs-toggle", _ => ToggleWithInventory());

            api.Event.LevelFinalize += OnLevelFinalize;
        }

        private NeiConfig LoadConfig()
        {
            NeiConfig cfg = null;
            try { cfg = capi.LoadModConfig<NeiConfig>(ConfigFile); } catch { }
            cfg ??= new NeiConfig();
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
            Items.SetCraftable(Recipes.HasRecipe);
            Mod.Logger.Notification("Indexed {0} stacks in {1} ms and {2} recipes in {3} ms",
                Items.Stacks.Length, itemsMs, Recipes.Count, sw.ElapsedMilliseconds - itemsMs);

            list = new GuiItemList(capi, this);
            view = new GuiRecipeView(capi, this);

            if (Config.ReplaceHandbook)
            {
                if (capi.Input.HotKeys.ContainsKey("handbook")) capi.Input.SetHotKeyHandler("handbook", OnHandbookKey);
                if (capi.Input.HotKeys.ContainsKey("selectionhandbook")) capi.Input.SetHotKeyHandler("selectionhandbook", OnHandbookKey);
            }

            if (!TryHookInventory()) hookListenerId = capi.Event.RegisterGameTickListener(_ => TryHookInventory(), 500);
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
            if (!Config.ShowWithInventory) list.TryClose();
            else if (inventoryDialog?.IsOpened() == true) OnInventoryOpened();
            capi.ShowChatMessage("[NEI] Item list next to inventory: " + (Config.ShowWithInventory ? "on" : "off"));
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
            if (!view.Show(stack, uses)) NoRecipes(stack, uses);
        }

        private void NoRecipes(ItemStack stack, bool uses = false)
        {
            capi.TriggerIngameError(this, "neiforvs-none", (uses ? "No uses found for " : "No recipes found for ") + ItemIndex.SafeName(stack));
        }

        public override void Dispose()
        {
            if (inventoryDialog != null)
            {
                inventoryDialog.OnOpened -= OnInventoryOpened;
                inventoryDialog.OnClosed -= OnInventoryClosed;
            }
            list?.TryClose();
            view?.TryClose();
            list?.Dispose();
            view?.Dispose();
            base.Dispose();
        }
    }
}
