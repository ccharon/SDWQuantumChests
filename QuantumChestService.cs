using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Netcode;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Internal;
using StardewValley.Inventories;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Mods;
using StardewValley.Objects;
using StardewValley.SpecialOrders;
using SObject = StardewValley.Object;

namespace QuantumChests
{
    /// <summary>
    /// Tracks entangled chest pairs at runtime: keeps their colors in sync, and collapses a pair - destroying the
    /// surviving chest and its contents - if one half is ever irrecoverably lost.
    /// </summary>
    /// <remarks>Only the host decides anything here, since only the host can see the whole world. Farmhands report
    /// possible losses and apply the host's decisions to what they carry (see ARCHITECTURE.md, "Multiplayer").</remarks>
    internal sealed class QuantumChestService
    {
        /// <summary>Farmhand to host: a half left the sender's hands, check whether the pair is still complete.</summary>
        private const string CheckMessage = "CheckPair";

        /// <summary>Host to farmhands: a pair collapsed, remove any half you carry.</summary>
        private const string CollapseMessage = "PairCollapsed";

        /// <summary>Host to farmhands: a pair was recolored, update any half you carry.</summary>
        private const string ColorMessage = "PairRecolored";

        /// <summary>How many ticks to wait between two checks, and how many checks in a row must find a half missing.
        /// A half can be briefly invisible while it's moved, especially over the network.</summary>
        private const int CheckInterval = 40;
        private const int CheckCount = 3;

        private readonly IMonitor monitor;
        private readonly IReflectionHelper reflection;
        private readonly IMultiplayerHelper multiplayer;
        private readonly CollapsedContents collapsedContents;
        private readonly ConditionalWeakTable<Chest, object> wiredForColorSync = new();

        /// <summary>The pairs to check for a missing half, only used on the host's computer.</summary>
        private readonly Dictionary<string, PendingCheck> pendingChecks = new();

        private bool collapseDisabled;

        private sealed class PendingCheck
        {
            public int TicksLeft;
            public int ChecksLeft;
        }

        private sealed record PairColor(string PairId, uint PackedColor);

        public QuantumChestService(IMonitor monitor, IReflectionHelper reflection, IMultiplayerHelper multiplayer)
        {
            this.monitor = monitor;
            this.reflection = reflection;
            this.multiplayer = multiplayer;
            this.collapsedContents = new CollapsedContents(monitor);
        }

        /// <summary>Never collapse a pair in this session, because the mod can't reliably tell whether a half is lost.</summary>
        public void DisableCollapse()
        {
            this.collapseDisabled = true;
        }

        /// <summary>Add the console commands.</summary>
        public void RegisterCommands(ICommandHelper commands)
        {
            this.collapsedContents.RegisterCommands(commands);
        }

        public void RegisterEvents(IModEvents events)
        {
            events.GameLoop.SaveLoaded += this.OnSaveLoaded;
            events.GameLoop.DayStarted += this.OnDayStarted;
            events.GameLoop.ReturnedToTitle += this.OnReturnedToTitle;
            events.GameLoop.UpdateTicked += this.OnUpdateTicked;
            events.Player.Warped += this.OnWarped;
            events.World.ObjectListChanged += this.OnObjectListChanged;
            events.Player.InventoryChanged += this.OnInventoryChanged;
            events.Multiplayer.ModMessageReceived += this.OnModMessageReceived;
        }

        /// <summary>Wire up a freshly-placed or freshly-loaded chest so color changes propagate to its partner.</summary>
        public void EnsureColorSyncWired(Chest chest)
        {
            if (!Context.IsMainPlayer || !chest.TryGetPairId(out _))
                return;
            if (this.wiredForColorSync.TryGetValue(chest, out _))
                return;

            this.wiredForColorSync.Add(chest, new object());
            chest.playerChoiceColor.fieldChangeEvent += (NetColor field, Color oldValue, Color newValue) =>
                this.OnChestColorChanged(chest, newValue);
        }

        /// <summary>Apply a chest's new color to every half of its pair, whether it's placed or not.</summary>
        private void OnChestColorChanged(Chest chest, Color color)
        {
            if (!Context.IsMainPlayer || !chest.TryGetPairId(out string? pairId))
                return;

            foreach (SObject member in this.FindPairMembers(pairId))
                PairColorStorage.Apply(member, color);

            if (Context.IsMultiplayer)
                this.SendToOthers(new PairColor(pairId, color.PackedValue), ColorMessage);
        }

        /// <summary>Find every existing item that belongs to a pair, wherever it is. Note that one item can represent both halves (see <see cref="CountPairMembers"/>).</summary>
        private List<SObject> FindPairMembers(string pairId)
        {
            var members = new List<SObject>();
            foreach (SObject obj in this.EnumerateAllObjectsIncludingNested())
            {
                if (Matches(obj, pairId))
                    members.Add(obj);
            }
            return members;
        }

        /// <summary>Count the halves of a pair that still exist, wherever they are.</summary>
        private int CountPairMembers(string pairId)
        {
            int count = 0;

            // count by Stack, not by a flat +1: a pair's two physical halves can be merged into a single
            // Stack=2 item, which is still one object reference representing both members (see ARCHITECTURE.md)
            foreach (SObject obj in this.FindPairMembers(pairId))
                count += Math.Max(obj.Stack, 1);

            // what a farmhand holds in a menu only exists on their computer, so they announce it
            foreach (Farmer farmer in Game1.getAllFarmers())
            {
                if (farmer == Game1.player || !farmer.modData.TryGetValue(ModConstants.HeldPairKey, out string? held))
                    continue;

                string[] parts = held.Split('/');
                if (parts.Length == 2 && parts[0] == pairId && int.TryParse(parts[1], out int stack))
                    count += stack;
            }

            return count;
        }

        /// <summary>Every object placed on any map, carried by any farmer, stored in any of the game's out-of-the-way item stores (see <see cref="EnumerateAuxiliaryItemLists"/>), or nested inside any container (recursively). Deduplicated by reference, since two entangled chests share one underlying inventory and would otherwise double-count its contents. Only complete on the host's computer. The coverage list mirrors vanilla's own ForEachItemHelper walk; see ARCHITECTURE.md before trimming or extending it.</summary>
        private IEnumerable<SObject> EnumerateAllObjectsIncludingNested()
        {
            var visited = new HashSet<SObject>(ReferenceEqualityComparer.Instance);
            CollapsedContents.MarkItems(visited); // these are gone as far as the player is concerned

            foreach (GameLocation location in GetAllLocations())
            {
                foreach (SObject obj in location.objects.Values)
                {
                    foreach (SObject found in WalkObject(obj, visited))
                        yield return found;
                }

                foreach (Debris debris in location.debris)
                {
                    if (debris.item is SObject obj)
                    {
                        foreach (SObject found in WalkObject(obj, visited))
                            yield return found;
                    }
                }

                // item stores the game keeps outside location.objects: furniture (dresser storage,
                // items placed on tables), the farmhouse/island fridge (a Chest that lives in its own
                // field, not in objects), and building-owned chests (Junimo hut output, mill input/output)
                foreach (Furniture furniture in location.furniture)
                {
                    foreach (SObject found in WalkObject(furniture, visited))
                        yield return found;
                }

                if (location.GetFridge(onlyUnlocked: false) is Chest fridge)
                {
                    foreach (SObject found in WalkObject(fridge, visited))
                        yield return found;
                }

                foreach (Building building in location.buildings)
                {
                    foreach (Chest chest in building.buildingChests)
                    {
                        foreach (SObject found in WalkObject(chest, visited))
                            yield return found;
                    }
                }
            }

            foreach (Farmer farmer in Game1.getAllFarmers())
            {
                foreach (SObject found in WalkList(farmer.Items, visited))
                    yield return found;

                // an item briefly held on the mouse cursor mid-drag (e.g. picking one chest up to
                // swap it with another in the inventory menu) isn't in farmer.Items, but it isn't
                // destroyed either - count it, or the momentary gap looks identical to a real loss.
                if (farmer.CursorSlotItem is SObject cursorObj)
                {
                    foreach (SObject found in WalkObject(cursorObj, visited))
                        yield return found;
                }

                // an item queued for Marlon's item-recovery service after dying
                if (farmer.recoveredItem is SObject recoveredObj)
                {
                    foreach (SObject found in WalkObject(recoveredObj, visited))
                        yield return found;
                }
            }

            // some menus (e.g. the crafting tab) hold their in-progress drag item in their own
            // "heldItem" field instead of Game1.player.CursorSlotItem - swapping a freshly-crafted
            // chest onto a slot there displaces the old occupant into that field, invisible to the
            // checks above, which otherwise looks identical to the chest being destroyed.
            if (this.GetActiveMenuHeldItem() is SObject menuHeldObj)
            {
                foreach (SObject found in WalkObject(menuHeldObj, visited))
                    yield return found;
            }

            foreach (IList<Item> list in this.EnumerateAuxiliaryItemLists())
            {
                foreach (SObject found in WalkList(list, visited))
                    yield return found;
            }

            foreach (SObject found in GetHalvesFromVanillaWalk())
            {
                if (visited.Add(found))
                    yield return found;
            }
        }

        /// <summary>Every half which the game's own item walk can see. This covers item stores this mod doesn't know, e.g. ones added by a game update.</summary>
        private static List<SObject> GetHalvesFromVanillaWalk()
        {
            var halves = new List<SObject>();
            Utility.ForEachItemContext((in ForEachItemContext context) =>
            {
                // a sign only shows a copy of the item (see WalkObject)
                if (context.Item is SObject obj && obj.TryGetPairId(out _) && !context.GetPath().Any(parent => parent is Sign))
                    halves.Add(obj);
                return true;
            });
            return halves;
        }

        /// <summary>Every plain item list the game (or another mod) keeps outside placed objects and farmer backpacks. An item sitting in any of these is stored, not destroyed - if the presence count can't see one of them, moving a chest there falsely collapses its pair (see ARCHITECTURE.md for the full inventory of these stores and how it was derived).</summary>
        private IEnumerable<IList<Item>> EnumerateAuxiliaryItemLists()
        {
            foreach (GameLocation location in GetAllLocations())
            {
                if (location is Farm farm)
                {
                    // one shared bin, or one per farmer with separate wallets; getShippingBin picks.
                    // Duplicates are fine - the enumeration dedups items by reference anyway.
                    foreach (Farmer farmer in Game1.getAllFarmers())
                        yield return farm.getShippingBin(farmer);
                }

                if (location is ShopLocation shop)
                {
                    yield return shop.itemsFromPlayerToSell;
                    yield return shop.itemsToStartSellingTomorrow;
                }
            }

            // items dropped on death, recoverable via Marlon - losing them fires InventoryChanged,
            // so without this list a death while carrying a chest falsely collapses its pair
            foreach (Farmer farmer in Game1.getAllFarmers())
                yield return farmer.itemsLostLastDeath;

            var team = Game1.player.team;

            // any global-inventory-backed storage: vanilla's own (e.g. Junimo chests) or another
            // mod's GetOrCreateGlobalInventory storage with no placed chest to recurse into
            foreach ((string id, Inventory inventory) in team.globalInventories.Pairs)
            {
                if (!CollapsedContents.IsCollapsed(id))
                    yield return inventory;
            }

            yield return team.returnedDonations; // the Lost & Found box
            yield return team.luauIngredients;
            yield return team.grangeDisplay; // Stardew Valley Fair display - items come back after
            foreach (SpecialOrder order in team.specialOrders)
                yield return order.donatedItems;
        }

        /// <summary>The item currently held mid-drag by the active menu, if any. Menus keep it in their own field or property rather than in <see cref="Farmer.CursorSlotItem"/>.</summary>
        private Item? GetActiveMenuHeldItem()
        {
            for (IClickableMenu? menu = Game1.activeClickableMenu; menu != null; menu = menu.GetChildMenu())
            {
                IClickableMenu page = menu is GameMenu gameMenu ? gameMenu.GetCurrentPage() : menu;
                object? held = page switch
                {
                    MenuWithInventory inventoryMenu => inventoryMenu.heldItem,
                    CraftingPage craftingPage => craftingPage.heldItem,
                    JunimoNoteMenu junimoNoteMenu => junimoNoteMenu.heldItem,
                    ShopMenu shopMenu => shopMenu.heldItem,
                    // other mods' menus, following the same naming convention
                    _ => this.reflection.GetField<object>(page, "heldItem", required: false)?.GetValue()
                        ?? this.reflection.GetProperty<object>(page, "heldItem", required: false)?.GetValue()
                };
                if (held is Item item)
                    return item;
            }

            return null;
        }

        /// <summary>Stop the active menu from holding an item mid-drag.</summary>
        private void ClearActiveMenuHeldItem(Item item)
        {
            for (IClickableMenu? menu = Game1.activeClickableMenu; menu != null; menu = menu.GetChildMenu())
            {
                switch (menu is GameMenu gameMenu ? gameMenu.GetCurrentPage() : menu)
                {
                    case MenuWithInventory inventoryMenu when inventoryMenu.heldItem == item:
                        inventoryMenu.heldItem = null;
                        break;
                    case CraftingPage craftingPage when craftingPage.heldItem == item:
                        craftingPage.heldItem = null;
                        break;
                    case JunimoNoteMenu junimoNoteMenu when junimoNoteMenu.heldItem == item:
                        junimoNoteMenu.heldItem = null;
                        break;
                    case ShopMenu shopMenu when shopMenu.heldItem == item:
                        shopMenu.heldItem = null;
                        break;
                }
            }
        }

        /// <summary>Every location in the world. Only meaningful on the host: a farmhand's game only keeps a few locations in sync.</summary>
        private static List<GameLocation> GetAllLocations()
        {
            var locations = new List<GameLocation>();
            Utility.ForEachLocation(location =>
            {
                locations.Add(location);
                return true;
            }, includeInteriors: true, includeGenerated: true);
            return locations;
        }

        private static IEnumerable<SObject> WalkObject(SObject obj, HashSet<SObject> visited)
        {
            if (!visited.Add(obj))
                yield break;
            yield return obj;

            if (obj is Chest chest)
            {
                foreach (SObject found in WalkList(chest.GetItemsForPlayer(), visited))
                    yield return found;
            }
            else if (obj is StorageFurniture storage)
            {
                foreach (SObject found in WalkList(storage.heldItems, visited))
                    yield return found;
            }

            // deliberately NOT Sign.displayItem: a sign shows a getOne() copy (pair ID and all)
            // without consuming the real item, so counting it would inflate the pair count and
            // mask a real loss (see ARCHITECTURE.md)

            // machines, auto-grabbers, and tables hold their content in heldObject (an auto-grabber's
            // whole storage is a Chest sitting in heldObject)
            if (obj.heldObject.Value is SObject held)
            {
                foreach (SObject found in WalkObject(held, visited))
                    yield return found;
            }
        }

        private static IEnumerable<SObject> WalkList(IEnumerable<Item?> items, HashSet<SObject> visited)
        {
            foreach (Item? item in items)
            {
                if (item is SObject obj)
                {
                    foreach (SObject found in WalkObject(obj, visited))
                        yield return found;
                }
            }
        }

        private static bool Matches(SObject obj, string pairId)
        {
            return obj.TryGetPairId(out string? otherPairId) && otherPairId == pairId;
        }

        private void OnObjectListChanged(object? sender, ObjectListChangedEventArgs e)
        {
            // the host gets this event for every location, so farmhands have nothing to add
            if (!Context.IsMainPlayer)
                return;

            var added = new HashSet<string>();
            foreach ((_, SObject obj) in e.Added)
            {
                if (obj is Chest chest)
                    this.EnsureColorSyncWired(chest);
                if (obj.TryGetPairId(out string? pairId))
                    added.Add(pairId);
            }

            foreach ((_, SObject obj) in e.Removed)
            {
                // removed and added at once means the chest was only nudged to another tile
                if (obj.TryGetPairId(out string? pairId) && !added.Contains(pairId))
                    this.RequestCheck(pairId);
            }
        }

        private void OnInventoryChanged(object? sender, InventoryChangedEventArgs e)
        {
            foreach (Item item in e.Removed)
            {
                if (item.TryGetPairId(out string? pairId))
                    this.RequestCheck(pairId);
            }

            foreach (ItemStackSizeChange change in e.QuantityChanged)
            {
                if (change.NewSize < change.OldSize && change.Item.TryGetPairId(out string? pairId))
                    this.RequestCheck(pairId);
            }
        }

        private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
        {
            this.GrantRecipesIfNeeded();
            if (this.collapseDisabled)
                Game1.addHUDMessage(new HUDMessage(I18n.Incompatible_Message(), HUDMessage.error_type));

            if (Context.IsMainPlayer)
            {
                this.WireAllPlacedChests();
                this.RefreshStoredColors();
            }
        }

        private void OnDayStarted(object? sender, DayStartedEventArgs e)
        {
            if (Context.IsMainPlayer)
                this.collapsedContents.RemoveExpired();
        }

        private void OnReturnedToTitle(object? sender, ReturnedToTitleEventArgs e)
        {
            // also raised when a split-screen guest leaves while the host plays on
            if (Context.ScreenId == 0)
                this.pendingChecks.Clear();
        }

        private void OnWarped(object? sender, WarpedEventArgs e)
        {
            foreach (SObject obj in e.NewLocation.objects.Values)
            {
                if (obj is Chest chest)
                    this.EnsureColorSyncWired(chest);
            }
        }

        private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
        {
            if (!Context.IsWorldReady)
                return;

            if (Context.IsMainPlayer)
                this.RunPendingChecks();
            else
                this.AnnounceHeldItem();
        }

        private void OnModMessageReceived(object? sender, ModMessageReceivedEventArgs e)
        {
            if (e.FromModID != ModConstants.ModId || e.FromPlayerID == Game1.player.UniqueMultiplayerID)
                return;

            switch (e.Type)
            {
                case CheckMessage when Context.IsMainPlayer:
                    this.RequestCheck(e.ReadAs<string>());
                    break;

                case CollapseMessage when !Context.IsMainPlayer:
                    this.ApplyCollapseLocally(e.ReadAs<string>());
                    break;

                case ColorMessage when !Context.IsMainPlayer:
                    PairColor message = e.ReadAs<PairColor>();
                    foreach (SObject member in this.GetOwnMembers(message.PairId))
                        PairColorStorage.Apply(member, new Color { PackedValue = message.PackedColor });
                    break;
            }
        }

        private void SendToOthers<TMessage>(TMessage message, string type)
        {
            this.multiplayer.SendMessage(message, type, modIDs: new[] { ModConstants.ModId });
        }

        /// <summary>As a farmhand, tell the host which half is held in a menu, since menus aren't synced. Uses the farmer's own mod data, so it arrives together with the change to their backpack.</summary>
        private void AnnounceHeldItem()
        {
            ModDataDictionary modData = Game1.player.modData;

            if (this.GetActiveMenuHeldItem() is SObject held && held.TryGetPairId(out string? pairId))
            {
                string value = $"{pairId}/{Math.Max(held.Stack, 1)}";
                if (!modData.TryGetValue(ModConstants.HeldPairKey, out string? previous) || previous != value)
                    modData[ModConstants.HeldPairKey] = value;
            }
            else if (modData.ContainsKey(ModConstants.HeldPairKey))
                modData.Remove(ModConstants.HeldPairKey);
        }

        private void WireAllPlacedChests()
        {
            foreach (GameLocation location in GetAllLocations())
            {
                foreach (SObject obj in location.objects.Values)
                {
                    if (obj is Chest chest)
                        this.EnsureColorSyncWired(chest);
                }
            }
        }

        /// <summary>Make every half remember its pair's current color. Saves can contain items whose stored color is out of date.</summary>
        private void RefreshStoredColors()
        {
            var members = new List<(SObject Item, string PairId)>();
            var colors = new Dictionary<string, Color>();
            foreach (SObject obj in this.EnumerateAllObjectsIncludingNested())
            {
                if (!obj.TryGetPairId(out string? pairId))
                    continue;
                members.Add((obj, pairId));
                if (obj is Chest { Location: not null } chest)
                    colors.TryAdd(pairId, chest.playerChoiceColor.Value);
            }

            foreach ((SObject item, string pairId) in members)
            {
                if (colors.TryGetValue(pairId, out Color color))
                    PairColorStorage.Apply(item, color);
            }
        }

        private void GrantRecipesIfNeeded()
        {
            // Game1.player is safe in split-screen: SMAPI raises SaveLoaded once per screen with
            // Game1.player scoped to that screen's player, so every split-screen player is granted
            // the recipes too (remote farmhands get them from their own game instance's SaveLoaded)
            Game1.player.craftingRecipes.TryAdd(ModConstants.ChestId, 0);
            Game1.player.craftingRecipes.TryAdd(ModConstants.LargeChestId, 0);
        }

        /// <summary>A half may be gone for good. Have the host check soon whether the pair is still complete.</summary>
        /// <remarks>The check never runs right away: the caller is often in the middle of moving the item (e.g. a menu's trash can still holds it), and in multiplayer the host may hear about the two sides of a move at different times.</remarks>
        public void RequestCheck(string pairId)
        {
            if (!Context.IsOnHostComputer)
            {
                this.multiplayer.SendMessage(pairId, CheckMessage, modIDs: new[] { ModConstants.ModId }, playerIDs: new[] { Game1.MasterPlayer.UniqueMultiplayerID });
                return;
            }

            if (!this.collapseDisabled)
                this.pendingChecks[pairId] = new PendingCheck { TicksLeft = CheckInterval, ChecksLeft = CheckCount };
        }

        private void RunPendingChecks()
        {
            if (this.pendingChecks.Count == 0 || Game1.newDay)
                return;

            foreach ((string pairId, PendingCheck check) in this.pendingChecks.ToArray())
            {
                if (--check.TicksLeft > 0)
                    continue;

                int remaining = this.CountPairMembers(pairId);
                if (remaining >= 2)
                    this.pendingChecks.Remove(pairId); // just relocated
                else if (--check.ChecksLeft > 0)
                    check.TicksLeft = CheckInterval;
                else
                {
                    this.pendingChecks.Remove(pairId);
                    this.CollapsePair(pairId, hasSurvivor: remaining == 1);
                }
            }
        }

        /// <summary>A half is irrecoverably gone. Make the other vanish too (if there is one), taking the shared contents with it.</summary>
        private void CollapsePair(string pairId, bool hasSurvivor)
        {
            FarmerTeam team = Game1.player.team;

            // other pairs' halves stored inside vanish too, which may leave *their* partners alone
            var storedPairs = new HashSet<string>();
            if (team.globalInventories.TryGetValue(pairId, out Inventory? contents))
            {
                foreach (SObject obj in WalkList(contents, new HashSet<SObject>(ReferenceEqualityComparer.Instance)))
                {
                    if (obj.TryGetPairId(out string? storedPairId) && storedPairId != pairId)
                        storedPairs.Add(storedPairId);
                }
            }

            List<SObject> survivors = this.FindPairMembers(pairId);
            foreach (SObject survivor in survivors)
                this.RemoveObjectFromWherever(survivor);

            // the shared contents vanish along with both chests
            if (contents != null)
                this.collapsedContents.Store(pairId, survivors.FirstOrDefault()?.ItemId, contents);
            team.globalInventories.Remove(pairId);
            team.globalInventoryMutexes.Remove(pairId);

            foreach (string storedPairId in storedPairs)
                this.RequestCheck(storedPairId);

            if (hasSurvivor)
            {
                this.ApplyCollapseLocally(pairId);
                if (Context.IsMultiplayer)
                    this.SendToOthers(pairId, CollapseMessage);
                this.monitor.Log($"A quantum chest pair collapsed: its partner was lost, so the survivor and their shared contents vanished (pair {pairId}).", LogLevel.Info);
            }
        }

        /// <summary>Apply a collapse to what only this player's game controls: their backpack, their cursor, and their screen.</summary>
        private void ApplyCollapseLocally(string pairId)
        {
            // the menu of a vanished chest would show contents which no longer exist
            if (Game1.activeClickableMenu is ItemGrabMenu { sourceItem: SObject source } menu && Matches(source, pairId))
            {
                menu.emergencyShutDown();
                Game1.exitActiveMenu();
            }

            foreach (SObject member in this.GetOwnMembers(pairId))
            {
                if (Game1.player.Items.Contains(member))
                    Game1.player.removeItemFromInventory(member);
                if (Game1.player.CursorSlotItem == member)
                    Game1.player.CursorSlotItem = null;
                this.ClearActiveMenuHeldItem(member);
            }

            Game1.addHUDMessage(new HUDMessage(I18n.Collapse_Message(), 3));
        }

        /// <summary>The halves of a pair which the current player carries or holds on their cursor.</summary>
        private List<SObject> GetOwnMembers(string pairId)
        {
            return Game1.player.Items
                .Append(Game1.player.CursorSlotItem)
                .Append(this.GetActiveMenuHeldItem())
                .OfType<SObject>()
                .Where(obj => Matches(obj, pairId))
                .ToList();
        }

        /// <summary>Remove an object wherever it actually is - placed on a map, held directly in a farmer's inventory, nested inside any container found by <see cref="EnumerateAllObjectsIncludingNested"/>, or sitting in any of the auxiliary item stores from <see cref="EnumerateAuxiliaryItemLists"/>.</summary>
        /// <remarks>Mutating mid-enumeration is safe here only because every removal immediately returns - the lazy enumerators are never advanced past a mutation.</remarks>
        private bool RemoveObjectFromWherever(SObject target)
        {
            foreach (GameLocation location in GetAllLocations())
            {
                foreach (KeyValuePair<Vector2, SObject> pair in location.objects.Pairs)
                {
                    if (ReferenceEquals(pair.Value, target))
                    {
                        location.objects.Remove(pair.Key);
                        return true;
                    }
                }

                foreach (Debris debris in location.debris)
                {
                    if (ReferenceEquals(debris.item, target))
                    {
                        location.debris.Remove(debris);
                        return true;
                    }
                }
            }

            foreach (Farmer farmer in Game1.getAllFarmers())
            {
                // a connected player's game controls what they carry; it's told by CollapseMessage
                if (farmer != Game1.player && Game1.otherFarmers.ContainsKey(farmer.UniqueMultiplayerID))
                    continue;

                if (farmer.Items.Contains(target))
                {
                    farmer.removeItemFromInventory(target);
                    return true;
                }

                if (ReferenceEquals(farmer.recoveredItem, target))
                {
                    farmer.recoveredItem = null;
                    return true;
                }
            }

            foreach (SObject obj in this.EnumerateAllObjectsIncludingNested())
            {
                bool removed = obj switch
                {
                    Chest container => RemoveFromList(container.GetItemsForPlayer(), target),
                    StorageFurniture storage => RemoveFromList(storage.heldItems, target),
                    _ => false,
                };
                if (removed)
                    return true;

                if (ReferenceEquals(obj.heldObject.Value, target))
                {
                    obj.heldObject.Value = null;
                    return true;
                }
            }

            foreach (IList<Item> list in this.EnumerateAuxiliaryItemLists())
            {
                if (RemoveFromList(list, target))
                    return true;
            }

            bool removedByGame = false;
            Utility.ForEachItemContext((in ForEachItemContext context) =>
            {
                if (!ReferenceEquals(context.Item, target))
                    return true;
                context.RemoveItem();
                removedByGame = true;
                return false;
            });
            return removedByGame;
        }

        private static bool RemoveFromList(IList<Item> items, SObject target)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (ReferenceEquals(items[i], target))
                {
                    items.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }
    }
}
