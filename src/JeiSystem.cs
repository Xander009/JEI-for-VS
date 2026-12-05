using System.Collections.Generic;
using System.Linq;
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
        private GuiShoppingList shopping;
        private GuiSettings settings;
        private GuiDialog inventoryDialog;
        private long hookListenerId, hoverListenerId;
        private bool standalone; // list opened by hotkey rather than alongside the inventory

        private ItemSlot hoverSlot;
        private ItemStack hoverStack;
        private long hoverSince;

        private HashSet<CollectibleObject> craftableCache;
        private long craftableAt;

        public JeiConfig Config { get; private set; }

        private IClientNetworkChannel pullChannel;

        /// <summary>Radius the server pulls ingredients from; 0 when the server doesn't run JEI.</summary>
        public int PullRadius { get; private set; }

        public void SendPull(PullRequest req)
        {
            if (pullChannel?.Connected == true && PullRadius > 0) pullChannel.SendPacket(req);
        }

        // ---- Public API for other mods -------------------------------------------------------------
        // Get it with capi.ModLoader.GetModSystem<JeiForVS.JeiSystem>() (or by reflection, to keep JEI optional).
        // Recipes can be added once Indexed has fired (it fires behind the loading screen, at LevelFinalize).

        /// <summary>Fires once the item and recipe indexes exist; add your recipes from here.</summary>
        public event System.Action<JeiSystem> Indexed;

        /// <summary>Shows a recipe in JEI. Inputs may contain nulls for empty cells; width = inputs per row.</summary>
        public void AddRecipe(string category, ItemStack[] inputs, ItemStack output, string info = null, int width = 0)
        {
            if (Recipes == null || inputs == null || output == null) return;
            var ins = new Ing[inputs.Length];
            for (int i = 0; i < inputs.Length; i++) if (inputs[i] != null) ins[i] = new Ing(inputs[i], inputs[i].StackSize);
            Recipes.AddExternal(new RecipeEntry { Category = category, Width = width > 0 ? width : System.Math.Min(4, System.Math.Max(1, ins.Length)), Inputs = ins, Output = output, Info = info });
        }

        /// <summary>Adds an "Info" page (description text) for an item, like JEI's Information tab.</summary>
        public void AddInfo(ItemStack stack, string text) => AddRecipe("Info", new[] { stack }, stack, text);

        /// <summary>Sets the workstation slot shown next to a category; clicking it lists everything made there.</summary>
        public void SetCatalyst(string category, ItemStack station) => Recipes?.SetCatalyst(category, station);

        /// <summary>Hides an item from the Items tab for this player (e.g. technical blocks of your mod).</summary>
        public void Hide(ItemStack stack)
        {
            string key = ItemIndex.KeyOf(stack);
            if (key == null || Config.Hidden.Contains(key)) return;
            Config.Hidden.Add(key);
            SaveConfig();
        }
        public ItemIndex Items { get; private set; }
        public RecipeIndex Recipes { get; private set; }

        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Client;

        // After the survival mod, so its handbook hotkeys and stack cache exist when we take them over.
        public override double ExecuteOrder() => 1.0;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            Config = LoadConfig();

            api.Input.RegisterHotKey("jeiforvs-recipes", L.T("JEI: Show recipes of hovered item"), GlKeys.R, HotkeyType.GUIOrOtherControls);
            api.Input.SetHotKeyHandler("jeiforvs-recipes", _ => ShowHovered(false));
            api.Input.RegisterHotKey("jeiforvs-uses", L.T("JEI: Show uses of hovered item"), GlKeys.U, HotkeyType.GUIOrOtherControls);
            api.Input.SetHotKeyHandler("jeiforvs-uses", _ => ShowHovered(true));
            api.Input.RegisterHotKey("jeiforvs-bookmark", L.T("JEI: Bookmark hovered item"), GlKeys.A, HotkeyType.GUIOrOtherControls);
            api.Input.SetHotKeyHandler("jeiforvs-bookmark", _ => BookmarkHovered());
            api.Input.RegisterHotKey("jeiforvs-toggle", L.T("JEI: Toggle item list next to inventory"), GlKeys.O, HotkeyType.GUIOrOtherControls, false, true, false);
            api.Input.SetHotKeyHandler("jeiforvs-toggle", _ => ToggleWithInventory());
            api.Input.RegisterHotKey("jeiforvs-search", L.T("JEI: Focus the item list search"), GlKeys.F, HotkeyType.GUIOrOtherControls, false, true, false);
            api.Input.SetHotKeyHandler("jeiforvs-search", _ => { if (list?.IsOpened() != true) return false; list.FocusSearch(); return true; });

            api.Event.LevelFinalize += OnLevelFinalize;

            // Optional server half (JeiServerSystem): when present it tells us its pull radius on join.
            pullChannel = api.Network.RegisterChannel(JeiServerSystem.Channel)
                .RegisterMessageType<PullInfo>()
                .RegisterMessageType<PullRequest>()
                .SetMessageHandler<PullInfo>(info => PullRadius = System.Math.Max(0, info.Radius));

            string spaceError = DialogSpace.SelfCheck();
            if (spaceError != null) Mod.Logger.Warning("Dialog placement self-check failed ({0}); dialogs may still cover the item list.", spaceError);
            string alloyError = RecipeIndex.AlloySelfCheck();
            if (alloyError != null) Mod.Logger.Warning("Alloy calculator self-check failed ({0}); nugget counts may be wrong.", alloyError);
            string groupError = ItemIndex.GroupingSelfCheck();
            if (groupError != null) Mod.Logger.Warning("Variant grouping self-check failed ({0}); variants may be grouped wrongly.", groupError);
            string planError = Planner.SelfCheck();
            if (planError != null) Mod.Logger.Warning("Planner self-check failed ({0}); Plan lists may be wrong.", planError);

            // Debug: lists every stack with its variant group, to find items the grouping misses.
            api.ChatCommands.Create("jeidump").WithDescription(L.T("JEI: write all items and their variant groups to jeidump.txt"))
                .HandleWith(_ =>
                {
                    if (Items == null) return TextCommandResult.Error(L.T("Not indexed yet."));
                    string path = System.IO.Path.Combine(Vintagestory.API.Config.GamePaths.DataPath, "jeidump.txt");
                    Items.Dump(path);
                    return TextCommandResult.Success(L.T("Written to ") + path);
                });
            api.ChatCommands.Create("jeiconfig").WithDescription(L.T("JEI: open the settings window"))
                .HandleWith(_ => { OpenSettings(); return TextCommandResult.Success(); });
            api.ChatCommands.Create("jeiunhide").WithDescription(L.T("JEI: show all hidden items again"))
                .HandleWith(_ =>
                {
                    int n = Config.Hidden.Count;
                    Config.Hidden.Clear();
                    SaveConfig();
                    list?.OnListsChanged(force: true);
                    return TextCommandResult.Success(L.F("{0} hidden item(s) shown again.", n));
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
            long recipesMs = sw.ElapsedMilliseconds;
            Items.AttachRecipes(Recipes.HasRecipe);
            Mod.Logger.Notification("Indexed {0} stacks in {1} ms ({2}) and {3} recipes in {4} ms ({5}; has-recipe flags {6} ms)",
                Items.Stacks.Length, itemsMs, Items.Timing, Recipes.Count, sw.ElapsedMilliseconds - itemsMs, Recipes.Timing, sw.ElapsedMilliseconds - recipesMs);

            try { Indexed?.Invoke(this); }
            catch (System.Exception ex) { Mod.Logger.Warning("A mod's JEI Indexed handler failed: {0}", ex); }

            list = new GuiItemList(capi, this);
            view = new GuiRecipeView(capi, this);
            preview = new GuiRecipePreview(capi, this);
            shopping = new GuiShoppingList(capi, this);
            settings = new GuiSettings(capi, this);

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

        /// <summary>False once the player closed the inventory (and with it the crafting grid). True if it was never found.</summary>
        public bool InventoryOpen => inventoryDialog?.IsOpened() != false;

        private bool ToggleWithInventory()
        {
            if (list == null) return true;
            Config.ShowWithInventory = !Config.ShowWithInventory;
            SaveConfig();
            if (!Config.ShowWithInventory) { list.TryClose(); preview.Hide(); }
            else if (inventoryDialog?.IsOpened() == true) OnInventoryOpened();
            capi.ShowChatMessage(L.T("[JEI] Item list next to inventory: ") + (Config.ShowWithInventory ? "on" : "off"));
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
            capi.TriggerIngameError(this, "jeiforvs-none", uses ? L.F("No uses found for {0}", ItemIndex.SafeName(stack)) : L.F("No recipes found for {0}", ItemIndex.SafeName(stack)));
        }

        // ---- Hover preview -------------------------------------------------------------------------

        private void OnHoverTick(float dt)
        {
            Sources.RememberOpened(capi);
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

        public void OpenSettings() => settings?.TryOpen();

        /// <summary>Applies settings changed in the settings window.</summary>
        public void OnSettingsChanged()
        {
            Sources.Invalidate();
            if (!Config.HoverPreview) preview?.Hide();
            list?.Recompose();
        }

        /// <summary>Shows the shopping list for this recipe, or closes it if it already shows it.</summary>
        public void TogglePlan(RecipeEntry e, int crafts)
        {
            if (shopping.Shows(e)) shopping.Hide();
            else shopping.Show(e, crafts);
        }

        public bool CyclePreview(int dir) => preview != null && preview.Cycle(dir);

        // ---- Hidden items and Find -----------------------------------------------------------------

        /// <summary>Hides the stacks (several: a whole variant group), or shows them again when all are hidden already.</summary>
        public void ToggleHidden(params ItemStack[] stacks)
        {
            var keys = stacks.Select(ItemIndex.KeyOf).Where(k => k != null).Distinct().ToList();
            if (keys.Count == 0) return;
            bool hide = !keys.All(Config.Hidden.Contains);
            foreach (string key in keys)
            {
                Config.Hidden.Remove(key);
                if (hide) Config.Hidden.Add(key);
            }
            SaveConfig();
            string what = NameOf(stacks);
            capi.ShowChatMessage(L.F("[JEI] {0}: {1}", (hide ? "Hidden" : "Shown again"), what)
                + (!hide ? "" : keys.Count > 1 ? " (.jeiunhide shows them again)" : " (Ctrl+Shift+click it in Recent, or .jeiunhide, to show it again)"));
        }

        /// <summary>"Copper pickaxe head", or "Copper pickaxe head and 15 variants" for a group.</summary>
        private static string NameOf(ItemStack[] stacks) =>
            ItemIndex.SafeName(stacks[0]) + (stacks.Length > 1 ? L.F(" and {0} variants", stacks.Length - 1) : "");

        private const int HighlightSlot = 5317; // own highlight slot id, so other mods' highlights stay

        /// <summary>Highlights nearby containers that hold the item, or any of several (a variant group), for 15 seconds (Ctrl+click).</summary>
        public void Find(params ItemStack[] stacks)
        {
            stacks = stacks.Where(s => s?.Collectible != null).ToArray();
            if (stacks.Length == 0) return;
            if (Config.StorageRadius <= 0) { capi.ShowChatMessage(L.T("[JEI] Find needs StorageRadius above 0 in the config.")); return; }
            var wanted = new HashSet<CollectibleObject>(stacks.Select(s => s.Collectible));
            Sources src = Sources.Gather(capi, Config.StorageRadius, fresh: true);
            var found = new List<BlockPos>();
            foreach (var (pos, inv) in src.NearbyContainers)
                foreach (ItemSlot slot in inv)
                    if (slot?.Itemstack?.Collectible != null && wanted.Contains(slot.Itemstack.Collectible)) { found.Add(pos.Copy()); break; }
            IPlayer player = capi.World.Player;
            capi.World.HighlightBlocks(player, HighlightSlot, found, EnumHighlightBlocksMode.Absolute, EnumHighlightShape.Arbitrary);
            if (found.Count == 0)
            {
                capi.ShowChatMessage(L.F("[JEI] No {0} in containers within {1} blocks", NameOf(stacks), Config.StorageRadius) + (capi.IsSinglePlayer ? "." : " that you opened this session."));
                return;
            }
            capi.ShowChatMessage(L.F("[JEI] {0}: {1} container(s) highlighted.", NameOf(stacks), found.Count));
            capi.Event.RegisterCallback(_ => capi.World.HighlightBlocks(player, HighlightSlot, new List<BlockPos>()), 15000);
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
            capi.ShowChatMessage(L.F("[JEI] {0}: {1}", (added ? "Bookmarked" : "Removed bookmark"), ItemIndex.SafeName(stack)));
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
            Sources.ForgetOpened(); // static: must not leak into the next world
            if (inventoryDialog != null)
            {
                inventoryDialog.OnOpened -= OnInventoryOpened;
                inventoryDialog.OnClosed -= OnInventoryClosed;
            }
            if (hoverListenerId != 0) capi?.Event.UnregisterGameTickListener(hoverListenerId);
            list?.TryClose();
            view?.TryClose();
            preview?.TryClose();
            shopping?.TryClose();
            shopping?.Dispose();
            settings?.TryClose();
            settings?.Dispose();
            list?.Dispose();
            view?.Dispose();
            preview?.Dispose();
            base.Dispose();
        }
    }
}
