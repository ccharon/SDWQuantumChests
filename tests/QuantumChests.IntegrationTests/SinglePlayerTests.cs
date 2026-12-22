using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Delegates;
using StardewValley.Internal;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Network.ChestHit;
using StardewValley.Objects;
using static QuantumChests.IntegrationTests.World;
using SObject = StardewValley.Object;

namespace QuantumChests.IntegrationTests
{
    internal sealed class SinglePlayerTests
    {
        private readonly IModHelper helper;

        public SinglePlayerTests(IModHelper helper)
        {
            this.helper = helper;
        }

        // the save/load test must stay last: it replaces the whole game state
        public (string, Func<IEnumerable<int>>)[] All => new (string, Func<IEnumerable<int>>)[]
        {
            ("crafting yields an entangled pair", this.Crafting),
            ("placed halves share one inventory", this.SharedInventory),
            ("recipes use the vanilla chests", this.Recipes),
            ("different pairs never stack, halves of one pair do", this.Stacking),
            ("unpaired chests stack like vanilla", this.UnpairedStacking),
            ("picking up an empty chest keeps the pair", this.PickUp),
            ("kicking a full chest keeps the pair", this.Kick),
            ("kicking an orphaned chest keeps its content", this.KickOrphan),
            ("recoloring syncs and survives pick-up", this.Recolor),
            ("recoloring reaches an unplaced half", this.RecolorUnplaced),
            ("resetting the color isn't drawn as black", this.ResetColor),
            ("every draw path shows the pair color", this.DrawPaths),
            ("placed chests look like vanilla chests", this.LooksLikeVanilla),
            ("placement is refused in mine and volcano", this.VolatileLocations),
            ("losing one half removes a placed partner", this.LoseWithPlacedPartner),
            ("losing one half removes an unplaced partner", this.LoseWithUnplacedPartner),
            ("losing one half removes a partner on the ground", this.LoseWithDebrisPartner),
            ("losing one half removes a partner inside a chest", this.LoseWithStoredPartner),
            ("losing part of a stack collapses the rest", this.LosePartOfStack),
            ("trashing from the inventory page collapses", this.TrashInventoryPage),
            ("trashing from the crafting page collapses", this.TrashCraftingPage),
            ("trashing from an item-grab menu collapses", this.TrashItemGrabMenu),
            ("holding a half in any menu doesn't collapse", this.HoldInMenus),
            ("storing a half elsewhere doesn't collapse", this.StoreElsewhere),
            ("a store only the game knows doesn't collapse", this.UnknownStore),
            ("a copy shown on a sign doesn't prevent a collapse", this.SignCopy),
            ("a chest filled while it's hit gets unlocked", this.FilledWhileHit),
            ("collapsed contents can be restored", this.RestoreContents),
            ("collapse cascades to pairs stored inside", this.Cascade),
            ("drawing icons doesn't scan the world", this.DrawPerformance),
            ("pairs survive sleeping and reloading", this.SaveAndLoad),
        };

        internal static IEnumerable<int> Prepare()
        {
            Reset();
            if (Game1.currentLocation is not Farm)
                Game1.warpFarmer("Farm", 60, 50, false);
            foreach (int wait in ModEntry.Until(() => Game1.currentLocation is Farm && Context.IsPlayerFree, 900, "the farm"))
                yield return wait;
            yield return 5; // let the mod digest the reset
            Game1.hudMessages.Clear();
        }

        private IEnumerable<int> Crafting()
        {
            foreach (int wait in Prepare()) yield return wait;
            foreach (string id in new[] { ChestId, LargeChestId })
            {
                SObject pair = Craft(id), other = Craft(id);
                AssertEqual(2, pair.Stack, "stack");
                Assert(!string.IsNullOrEmpty(PairId(pair)), "no pair ID");
                Assert(PairId(pair) != PairId(other), "two crafts share a pair ID");
                Assert(Game1.player.craftingRecipes.ContainsKey(id), "recipe isn't known");
            }
        }

        private IEnumerable<int> Recipes()
        {
            foreach (int wait in Prepare()) yield return wait;
            foreach ((string id, string ingredient) in new[] { (ChestId, "(BC)130"), (LargeChestId, "(BC)BigChest") })
            {
                var recipe = new CraftingRecipe(id);
                Give(ItemRegistry.Create("(O)337", 10), 0);
                Give(ItemRegistry.Create("(O)787", 10), 1);
                Assert(!recipe.doesFarmerHaveIngredientsInInventory(), $"{id} craftable without chests");
                Give(ItemRegistry.Create(ingredient, 2), 2);
                Assert(recipe.doesFarmerHaveIngredientsInInventory(), $"{id} not craftable from {ingredient}");
                recipe.consumeIngredients(null);
                Assert(Game1.player.Items[2] == null, $"{ingredient} wasn't consumed");
            }
        }

        private IEnumerable<int> SharedInventory()
        {
            foreach (int wait in Prepare()) yield return wait;
            foreach ((string id, int capacity) in new[] { (ChestId, 36), (LargeChestId, 70) })
            {
                (Chest a, Chest b, _) = PlacedPair(id);
                a.addItem(ItemRegistry.Create("(O)390", 7));
                AssertEqual(7, b.GetItemsForPlayer().CountId("(O)390"), "stone seen by the partner");
                AssertEqual(capacity, a.GetActualCapacity(), "capacity");
                yield return Settle;
                AssertEqual(7, b.GetItemsForPlayer().CountId("(O)390"), "stone after settling");
            }
        }

        private IEnumerable<int> Stacking()
        {
            foreach (int wait in Prepare()) yield return wait;
            SObject pair = Craft(), other = Craft();
            Assert(!pair.canStackWith(other), "different pairs stack");
            (Chest a, Chest b, _) = PlacedPair();
            Assert(a.canStackWith(b.getOne()), "halves of one pair don't stack");
            Assert(!pair.canStackWith(ItemRegistry.Create("(BC)" + ChestId)), "paired chest stacks with an unpaired one");
        }

        private IEnumerable<int> UnpairedStacking()
        {
            foreach (int wait in Prepare()) yield return wait;
            Assert(ItemRegistry.Create("(BC)" + ChestId).canStackWith(ItemRegistry.Create("(BC)" + ChestId)), "unpaired chests don't stack");
        }

        private IEnumerable<int> PickUp()
        {
            foreach (int wait in Prepare()) yield return wait;
            (Chest a, Chest b, string pairId) = PlacedPair();
            yield return Settle;
            foreach (Chest chest in new[] { a, b })
            {
                Vector2 tile = chest.TileLocation;
                Hit(chest);
                foreach (int wait in ModEntry.Until(() => !Game1.getFarm().objects.ContainsKey(tile), 120, "the chest to break"))
                    yield return wait;
                yield return Settle;
                AssertEqual(2, CountHalves(pairId), "halves after pick-up");
            }
        }

        private IEnumerable<int> Kick()
        {
            foreach (int wait in Prepare()) yield return wait;
            (Chest a, _, string pairId) = PlacedPair();
            a.addItem(ItemRegistry.Create("(O)390", 7));
            Vector2 tile = a.TileLocation;
            yield return Settle;
            for (int i = 0; i < 5 && a.TileLocation == tile; i++)
            {
                Hit(a);
                yield return 20;
            }
            Assert(a.TileLocation != tile, "the chest didn't move");
            yield return Settle;
            AssertEqual(2, CountHalves(pairId), "halves after the kick");
            Assert(ContentExists(pairId), "content lost");
        }

        /// <summary>An orphaned chest must keep its content when it's merely nudged.</summary>
        private IEnumerable<int> KickOrphan()
        {
            foreach (int wait in Prepare()) yield return wait;
            Farm farm = Game1.getFarm();
            SObject pair = Craft();
            string pairId = PairId(pair)!;
            SObject half = (SObject)pair.getOne();
            Vector2 tile = FreeTile(farm);
            half.placementAction(farm, (int)tile.X * 64, (int)tile.Y * 64, Game1.player);
            Chest chest = ChestAt(farm, tile);
            chest.addItem(ItemRegistry.Create("(O)390", 7));
            yield return Settle;
            for (int i = 0; i < 5 && chest.TileLocation == tile; i++)
            {
                Hit(chest);
                yield return 20;
            }
            Assert(chest.TileLocation != tile, "the chest didn't move");
            yield return Settle;
            Assert(ContentExists(pairId), "content lost");
            AssertEqual(1, CountHalves(pairId), "halves after the kick");
        }

        private IEnumerable<int> Recolor()
        {
            foreach (int wait in Prepare()) yield return wait;
            Farm farm = Game1.getFarm();
            (Chest a, Chest b, _) = PlacedPair();
            AssertEqual(a.playerChoiceColor.Value, b.playerChoiceColor.Value, "initial color");
            Color color = new Color(1, 2, 250);
            a.playerChoiceColor.Value = color;
            yield return 2;
            AssertEqual(color, b.playerChoiceColor.Value, "partner color");

            // pick both up; they merge into a single stack, which discards one instance
            farm.objects.Remove(a.TileLocation);
            farm.objects.Remove(b.TileLocation);
            Item merged = b.getOne();
            merged.addToStack(a);
            Give(merged);
            yield return Settle;
            Vector2 tile = FreeTile(farm);
            Place(farm, tile);
            AssertEqual(color, ChestAt(farm, tile).playerChoiceColor.Value, "color after placing again");
        }

        private IEnumerable<int> RecolorUnplaced()
        {
            foreach (int wait in Prepare()) yield return wait;
            Farm farm = Game1.getFarm();
            SObject pair = Craft();
            Give(pair);
            Vector2 tile = FreeTile(farm);
            Place(farm, tile);
            ChestAt(farm, tile).playerChoiceColor.Value = new Color(250, 0, 0);
            yield return 2;
            Color icon = AverageColor(batch => Game1.player.Items[0].drawInMenu(batch, Vector2.Zero, 1f));
            Assert(icon.R > icon.G * 2 && icon.R > icon.B * 2, $"icon isn't red but {icon}");
        }

        private IEnumerable<int> ResetColor()
        {
            foreach (int wait in Prepare()) yield return wait;
            (Chest a, Chest b, _) = PlacedPair();
            a.playerChoiceColor.Value = Color.Black; // how vanilla stores "no color"
            yield return 2;
            AssertEqual(Color.Black, b.playerChoiceColor.Value, "partner color");
            Color icon = AverageColor(batch => a.getOne().drawInMenu(batch, Vector2.Zero, 1f));
            Color vanilla = AverageColor(batch => ItemRegistry.Create("(BC)130").drawInMenu(batch, Vector2.Zero, 1f));
            AssertEqual(vanilla, icon, "icon of an uncolored chest");
        }

        private IEnumerable<int> DrawPaths()
        {
            foreach (int wait in Prepare()) yield return wait;
            foreach (string id in new[] { ChestId, LargeChestId })
            {
                (Chest a, _, _) = PlacedPair(id);
                a.playerChoiceColor.Value = new Color(0, 0, 250);
                yield return 2;
                SObject item = (SObject)a.getOne();
                int viewX = Game1.viewport.X / 64 + 1, viewY = Game1.viewport.Y / 64 + 2;
                var paths = new Dictionary<string, Action<SpriteBatch>>
                {
                    ["placed"] = batch => ((SObject)a).draw(batch, viewX, viewY), // without the cast, C# picks the menu overload
                    ["color picker"] = batch => a.draw(batch, 64, 64, 1f, true),
                    ["icon"] = batch => item.drawInMenu(batch, Vector2.Zero, 1f),
                    ["icon of a picked-up chest"] = batch => a.drawInMenu(batch, Vector2.Zero, 1f),
                    ["placement preview"] = batch => item.draw(batch, viewX, viewY),
                    ["carried"] = batch => item.drawWhenHeld(batch, Vector2.Zero, Game1.player),
                };
                foreach ((string name, Action<SpriteBatch> draw) in paths)
                {
                    Color average = AverageColor(draw);
                    Assert(average.B > average.R && average.B > average.G, $"{id} {name}: expected blue, got {average}");
                }
            }
        }

        private IEnumerable<int> LooksLikeVanilla()
        {
            foreach (int wait in Prepare()) yield return wait;
            int viewX = Game1.viewport.X / 64 + 1, viewY = Game1.viewport.Y / 64 + 2;
            foreach ((string id, string vanillaId) in new[] { (ChestId, "130"), (LargeChestId, "BigChest") })
            {
                (Chest ours, _, _) = PlacedPair(id);
                var vanilla = new Chest(true, ours.TileLocation, vanillaId);
                ours.shakeTimer = 0;
                foreach (Color color in new[] { Color.Black, new Color(0, 0, 250) })
                {
                    foreach (Chest chest in new[] { ours, vanilla })
                        chest.playerChoiceColor.Value = color;
                    AssertSame(chest => batch => ((SObject)chest).draw(batch, viewX, viewY), $"placed, {color}");
                    AssertSame(chest => batch => chest.draw(batch, 64, 64, 1f, true), $"color picker, {color}");

                    foreach (Chest chest in new[] { ours, vanilla })
                    {
                        chest.localKickStartTile = new Vector2(viewX + 1, viewY);
                        chest.kickProgress = 0.3f;
                    }
                    AssertSame(chest => batch => ((SObject)chest).draw(batch, viewX, viewY), $"kicked, {color}");
                    foreach (Chest chest in new[] { ours, vanilla })
                    {
                        chest.localKickStartTile = null;
                        chest.kickProgress = -1f;
                    }
                }

                void AssertSame(Func<Chest, Action<SpriteBatch>> draw, string what)
                {
                    Color[] expected = Render(draw(vanilla));
                    Assert(expected.Any(pixel => pixel.A > 0), $"{vanillaId} {what}: nothing was drawn");
                    Assert(expected.SequenceEqual(Render(draw(ours))), $"{id} {what}: doesn't look like {vanillaId}");
                }
            }
        }

        private IEnumerable<int> VolatileLocations()
        {
            foreach (int wait in Prepare()) yield return wait;
            foreach (GameLocation location in new GameLocation[] { MineShaft.GetMine("UndergroundMine1"), VolcanoDungeon.GetLevel("VolcanoDungeon0") })
            {
                foreach (string id in new[] { "(BC)130", "(BC)" + ChestId, "(BC)" + LargeChestId })
                {
                    Vector2 tile = new Vector2(3, 3);
                    location.objects.Remove(tile);
                    bool placed = ItemRegistry.Create<SObject>(id).placementAction(location, 3 * 64, 3 * 64, Game1.player);
                    Assert(!placed && !location.objects.ContainsKey(tile), $"{id} was placed in {location.Name}");
                }
            }
        }

        private IEnumerable<int> LoseWithPlacedPartner()
        {
            foreach (int wait in Prepare()) yield return wait;
            Farm farm = Game1.getFarm();
            SObject pair = Craft();
            string pairId = PairId(pair)!;
            Give(pair);
            Vector2 tile = FreeTile(farm);
            Place(farm, tile);
            ChestAt(farm, tile).addItem(ItemRegistry.Create("(O)390", 7));
            yield return Settle;
            AssertEqual(2, CountHalves(pairId), "halves before the loss");
            LoseFromBackpack(Game1.player.Items[0]);
            yield return Settle;
            AssertCollapsed(pairId);
        }

        private IEnumerable<int> LoseWithUnplacedPartner()
        {
            foreach (int wait in Prepare()) yield return wait;
            SObject pair = Craft();
            string pairId = PairId(pair)!;
            Item half = pair.getOne(), other = pair.getOne();
            Give(half, 0);
            Give(other, 1);
            yield return Settle;
            LoseFromBackpack(half);
            yield return Settle;
            AssertCollapsed(pairId);
        }

        private IEnumerable<int> LoseWithDebrisPartner()
        {
            foreach (int wait in Prepare()) yield return wait;
            Farm farm = Game1.getFarm();
            SObject pair = Craft();
            string pairId = PairId(pair)!;
            Item half = pair.getOne();
            Give(half);
            farm.debris.Add(new Debris(pair.getOne(), new Vector2(5, 5) * 64f, new Vector2(5, 5) * 64f));
            yield return Settle;
            AssertEqual(2, CountHalves(pairId), "halves before the loss");
            LoseFromBackpack(half);
            yield return Settle;
            AssertCollapsed(pairId);
        }

        private IEnumerable<int> LoseWithStoredPartner()
        {
            foreach (int wait in Prepare()) yield return wait;
            Farm farm = Game1.getFarm();
            SObject pair = Craft();
            string pairId = PairId(pair)!;
            Item half = pair.getOne();
            Give(half);
            Vector2 tile = FreeTile(farm);
            var storage = new Chest(true, tile);
            farm.objects.Add(tile, storage);
            storage.addItem(pair.getOne());
            yield return Settle;
            LoseFromBackpack(half);
            yield return Settle;
            AssertCollapsed(pairId);
        }

        private IEnumerable<int> LosePartOfStack()
        {
            foreach (int wait in Prepare()) yield return wait;
            SObject pair = Craft();
            string pairId = PairId(pair)!;
            Give(pair);
            yield return Settle;
            pair.Stack = 1;
            yield return Settle;
            AssertCollapsed(pairId);
        }

        private static (Vector2 tile, string pairId, Item half) HalfPlacedPair()
        {
            Farm farm = Game1.getFarm();
            SObject pair = Craft();
            Give(pair);
            Vector2 tile = FreeTile(farm);
            Place(farm, tile);
            ChestAt(farm, tile).addItem(ItemRegistry.Create("(O)390", 7));
            return (tile, PairId(pair)!, Game1.player.Items[0]);
        }

        private static void Click(IClickableMenu menu, Rectangle bounds)
        {
            menu.receiveLeftClick(bounds.Center.X, bounds.Center.Y);
        }

        private IEnumerable<int> TrashInventoryPage()
        {
            foreach (int wait in Prepare()) yield return wait;
            string pairId = HalfPlacedPair().pairId;
            var menu = new GameMenu(GameMenu.inventoryTab, playOpeningSound: false);
            Game1.activeClickableMenu = menu;
            yield return Settle;
            var page = (InventoryPage)menu.GetCurrentPage();
            Click(page, page.inventory.inventory[0].bounds);
            yield return Settle;
            Assert(Game1.player.CursorSlotItem != null, "the half wasn't picked up");
            Assert(ContentExists(pairId), "collapsed while merely held");
            Click(menu, page.trashCan.bounds);
            yield return Settle;
            Assert(Game1.player.CursorSlotItem == null, "the half wasn't trashed");
            AssertCollapsed(pairId);
        }

        private IEnumerable<int> TrashCraftingPage()
        {
            foreach (int wait in Prepare()) yield return wait;
            string pairId = HalfPlacedPair().pairId;
            var menu = new GameMenu(GameMenu.craftingTab, playOpeningSound: false);
            Game1.activeClickableMenu = menu;
            yield return Settle;
            var page = (CraftingPage)menu.GetCurrentPage();
            Click(page, page.inventory.inventory[0].bounds);
            yield return Settle;
            Assert(page.heldItem != null, "the half wasn't picked up");
            Assert(ContentExists(pairId), "collapsed while merely held");
            Click(page, page.trashCan.bounds);
            yield return Settle;
            Assert(page.heldItem == null, "the half wasn't trashed");
            AssertCollapsed(pairId);
        }

        /// <summary>The menu for e.g. a fishing treasure or items that didn't fit the backpack, which keeps clicked items on the cursor.</summary>
        private static ItemGrabMenu OpenItemGrabMenu()
        {
            var menu = new ItemGrabMenu(new List<Item> { ItemRegistry.Create("(O)390", 3) });
            Game1.activeClickableMenu = menu;
            return menu;
        }

        private IEnumerable<int> TrashItemGrabMenu()
        {
            foreach (int wait in Prepare()) yield return wait;
            string pairId = HalfPlacedPair().pairId;
            ItemGrabMenu menu = OpenItemGrabMenu();
            yield return Settle;
            Click(menu, menu.inventory.inventory[0].bounds);
            Assert(menu.heldItem != null, "the half wasn't picked up");
            Click(menu, menu.trashCan.bounds);
            Assert(menu.heldItem == null, "the half wasn't trashed");
            yield return Settle;
            AssertCollapsed(pairId);
        }

        private IEnumerable<int> HoldInMenus()
        {
            foreach (int wait in Prepare()) yield return wait;
            string pairId = HalfPlacedPair().pairId;

            ItemGrabMenu grab = OpenItemGrabMenu();
            yield return Settle;
            Click(grab, grab.inventory.inventory[0].bounds);
            Assert(grab.heldItem != null, "the half wasn't picked up");
            yield return Settle;
            Assert(ContentExists(pairId), "collapsed while held in an item-grab menu");
            Click(grab, grab.inventory.inventory[0].bounds);
            yield return Settle;

            var shop = new ShopMenu("Test", new List<ISalable> { ItemRegistry.Create("(O)390") });
            Game1.activeClickableMenu = shop;
            yield return Settle;
            shop.heldItem = Game1.player.Items[0];
            Game1.player.Items[0] = null;
            yield return Settle;
            Assert(ContentExists(pairId), "collapsed while held in a shop menu");
            Game1.player.Items[0] = (Item)shop.heldItem;
            shop.heldItem = null;
            yield return Settle;
            AssertEqual(2, CountHalves(pairId), "halves at the end");
        }

        private IEnumerable<int> StoreElsewhere()
        {
            foreach (int wait in Prepare()) yield return wait;
            (_, string pairId, Item half) = HalfPlacedPair();
            Farmer player = Game1.player;
            FarmHouse house = Utility.getHomeOfFarmer(player);
            var dresser = new StorageFurniture("704", new Vector2(3, 3));
            house.furniture.Add(dresser);
            Vector2 tile = FreeTile(Game1.getFarm());
            var chest = new Chest(true, tile);
            Game1.getFarm().objects.Add(tile, chest);

            var stores = new Dictionary<string, IList<Item>>
            {
                ["chest"] = chest.Items,
                ["own partner"] = player.team.GetOrCreateGlobalInventory(pairId),
                ["fridge"] = house.fridge.Value.Items,
                ["dresser"] = dresser.heldItems,
                ["lost and found"] = player.team.returnedDonations,
                ["lost on death"] = player.itemsLostLastDeath,
                ["another mod's global inventory"] = player.team.GetOrCreateGlobalInventory("SomeOtherMod"),
            };
            foreach ((string name, IList<Item> store) in stores)
            {
                player.Items[0] = null;
                store.Add(half);
                yield return Settle;
                Assert(ContentExists(pairId), $"collapsed when stored in: {name}");
                Utility.ForEachItem(_ => true); // the game's own item walk must survive it too
                store.Remove(half);
                player.Items[0] = half;
                yield return Settle;
                Assert(ContentExists(pairId), $"collapsed when taken back from: {name}");
            }
            house.furniture.Remove(dresser);
        }

        /// <summary>Stores an item where only the game's own item walk finds it.</summary>
        private sealed class UnknownStorage : SObject
        {
            public Item? Hidden;

            public UnknownStorage(Vector2 tile) : base(tile, "130") { }

            public override bool ForEachItem(ForEachItemDelegate handler, GetForEachItemPathDelegate getPath)
            {
                return base.ForEachItem(handler, getPath)
                    && ForEachItemHelper.ApplyToItem(this.Hidden, handler, () => this.Hidden = null, item => this.Hidden = item, getPath);
            }
        }

        private IEnumerable<int> UnknownStore()
        {
            foreach (int wait in Prepare()) yield return wait;
            Farm farm = Game1.getFarm();
            (Vector2 chestTile, string pairId, Item half) = HalfPlacedPair();
            var storage = new UnknownStorage(FreeTile(farm)) { Hidden = half };
            yield return Settle;
            farm.objects.Add(storage.TileLocation, storage);
            Game1.player.Items[0] = null;
            yield return Settle;
            Assert(ContentExists(pairId), "collapsed when moved to the unknown store");

            farm.objects.Remove(chestTile);
            yield return Settle;
            AssertCollapsed(pairId);
            Assert(storage.Hidden == null, "the survivor is still in the unknown store");
        }

        private IEnumerable<int> SignCopy()
        {
            foreach (int wait in Prepare()) yield return wait;
            Farm farm = Game1.getFarm();
            (_, string pairId, Item half) = HalfPlacedPair();
            var sign = new Sign(FreeTile(farm), "37");
            sign.displayItem.Value = half.getOne();
            farm.objects.Add(sign.TileLocation, sign);
            yield return Settle;
            LoseFromBackpack(half);
            yield return Settle;
            AssertCollapsed(pairId);
        }

        private IEnumerable<int> FilledWhileHit()
        {
            foreach (int wait in Prepare()) yield return wait;
            (Chest a, _, string pairId) = PlacedPair();
            yield return Settle;
            a.HandleChestHit(new ChestHitArgs { Location = a.Location, ChestTile = Utility.Vector2ToPoint(a.TileLocation), ToolCanHit = true });
            a.addItem(ItemRegistry.Create("(O)390", 7)); // before the lock is granted
            yield return Settle;
            Assert(!a.GetMutex().IsLocked(), "the chest is still locked");
            AssertEqual(2, CountHalves(pairId), "halves");
            Assert(ContentExists(pairId), "content lost");
        }

        private IEnumerable<int> RestoreContents()
        {
            foreach (int wait in Prepare()) yield return wait;
            (_, string pairId, Item half) = HalfPlacedPair();
            SObject inner = Craft(LargeChestId);
            string innerId = PairId(inner)!;
            Give(inner, 1);
            yield return Settle;
            LoseFromBackpack(half);
            yield return Settle;
            AssertCollapsed(pairId);
            RunRestoreCommand(); // only lists the pairs
            RunRestoreCommand(pairId);
            Chest first = PlaceRestored(pairId), second = PlaceRestored(pairId);
            AssertEqual(7, first.GetItemsForPlayer().CountId("(O)390"), "restored stone");
            yield return Settle;
            AssertEqual(2, CountHalves(pairId), "restored halves");

            // a half among collapsed contents is lost, although it's kept for the command
            first.addItem(inner.getOne());
            inner.Stack = 1;
            Game1.getFarm().objects.Remove(second.TileLocation);
            yield return Settle;
            yield return Settle;
            AssertCollapsed(pairId);
            AssertEqual(0, CountHalves(innerId), "halves of the pair stored inside");

            Assert(RemainingBackups() > 0, "the contents weren't kept");
            Game1.year++;
            InvokeOnMod("RemoveExpired");
            Game1.year--;
            AssertEqual(0, RemainingBackups(), "expired contents");

            static int RemainingBackups() => Game1.player.team.globalInventories.Keys.Count(key => key.StartsWith(ModId + "/Collapsed/"));

            static Chest PlaceRestored(string pairId)
            {
                Item? item = Game1.player.Items.FirstOrDefault(item => item != null && PairId(item) == pairId);
                Assert(item != null, "the pair wasn't restored");
                Game1.player.CurrentToolIndex = Game1.player.Items.IndexOf(item);
                Vector2 tile = FreeTile(Game1.getFarm());
                Assert(Place(Game1.getFarm(), tile), "the restored chest couldn't be placed");
                return ChestAt(Game1.getFarm(), tile);
            }

            static void RunRestoreCommand(params string[] args) => InvokeOnMod("OnRestoreCommand", new object[] { args });

            static void InvokeOnMod(string method, params object[] args)
            {
                object service = AccessTools.Property(AccessTools.TypeByName("QuantumChests.ModEntry"), "Service").GetValue(null)!;
                object contents = AccessTools.Field(service.GetType(), "collapsedContents").GetValue(service)!;
                AccessTools.Method(contents.GetType(), method).Invoke(contents, args);
            }
        }

        private IEnumerable<int> Cascade()
        {
            foreach (int wait in Prepare()) yield return wait;
            Farm farm = Game1.getFarm();
            (_, string outerId, Item outerHalf) = HalfPlacedPair();
            SObject inner = Craft();
            string innerId = PairId(inner)!;
            Vector2 tile = FreeTile(farm);
            ((SObject)inner.getOne()).placementAction(farm, (int)tile.X * 64, (int)tile.Y * 64, Game1.player);
            ChestAt(farm, tile).addItem(ItemRegistry.Create("(O)390", 7));
            Game1.player.team.GetOrCreateGlobalInventory(outerId).Add(inner.getOne());
            yield return Settle;
            AssertEqual(2, CountHalves(innerId), "inner halves before the loss");
            LoseFromBackpack(outerHalf);
            yield return Settle;
            AssertCollapsed(outerId);
            yield return Settle;
            AssertCollapsed(innerId);
        }

        private IEnumerable<int> DrawPerformance()
        {
            foreach (int wait in Prepare()) yield return wait;
            Farm farm = Game1.getFarm();
            SObject pair = Craft();
            SObject vanilla = ItemRegistry.Create<SObject>("(BC)130");
            for (int i = 0; i < 300; i++)
            {
                var chest = new Chest(true, new Vector2(i % 60, 100 + i / 60));
                for (int j = 0; j < 36; j++)
                    chest.Items.Add(ItemRegistry.Create("(O)390"));
                farm.objects[chest.TileLocation] = chest;
            }
            double ours = Measure(pair), baseline = Measure(vanilla);
            ours = Math.Min(ours, Measure(pair));
            Assert(ours < baseline * 10 + 0.02, $"one icon takes {ours:0.000} ms, a vanilla chest {baseline:0.000} ms");

            static double Measure(SObject item)
            {
                double ms = 0;
                AverageColor(batch =>
                {
                    Stopwatch timer = Stopwatch.StartNew();
                    for (int i = 0; i < 200; i++)
                        item.drawInMenu(batch, Vector2.Zero, 1f);
                    ms = timer.Elapsed.TotalMilliseconds / 200;
                });
                return ms;
            }
        }

        private IEnumerable<int> SaveAndLoad()
        {
            foreach (int wait in Prepare()) yield return wait;
            Farm farm = Game1.getFarm();
            (Chest a, Chest b, string pairId) = PlacedPair(LargeChestId);
            a.playerChoiceColor.Value = new Color(250, 0, 0);
            a.addItem(ItemRegistry.Create("(O)390", 7));
            Vector2 tileA = a.TileLocation, tileB = b.TileLocation;
            SObject unplaced = Craft();
            string unplacedId = PairId(unplaced)!;
            Give(unplaced, 1);
            yield return Settle;

            void Verify(string when)
            {
                Farm current = Game1.getFarm();
                Chest first = ChestAt(current, tileA), second = ChestAt(current, tileB);
                AssertEqual(7, first.GetItemsForPlayer().CountId("(O)390"), $"stone {when}");
                Assert(ReferenceEquals(first.GetItemsForPlayer(), second.GetItemsForPlayer()), $"inventory not shared {when}");
                AssertEqual(new Color(250, 0, 0), first.playerChoiceColor.Value, $"color {when}");
                AssertEqual(2, CountHalves(pairId), $"halves {when}");
                AssertEqual(2, CountHalves(unplacedId), $"unplaced halves {when}");
            }

            int day = Game1.dayOfMonth;
            Game1.warpHome();
            foreach (int wait in ModEntry.Until(() => Game1.currentLocation is FarmHouse && Context.IsPlayerFree, 900, "the farmhouse"))
                yield return wait;
            Game1.player.isInBed.Value = true;
            Game1.NewDay(0f);
            foreach (int wait in ModEntry.Until(() => Game1.dayOfMonth != day && Context.IsPlayerFree, 3600, "the next day"))
                yield return wait;
            yield return Settle;
            Verify("after sleeping");

            string save = Constants.SaveFolderName!;
            Game1.ExitToTitle();
            foreach (int wait in ModEntry.Until(() => !Context.IsWorldReady && Game1.activeClickableMenu is TitleMenu, 3600, "the title screen"))
                yield return wait;
            yield return 60;
            SaveGame.Load(save);
            Game1.exitActiveMenu();
            foreach (int wait in ModEntry.Until(() => Context.IsPlayerFree, 3600, "the save to load"))
                yield return wait;
            yield return Settle;
            Verify("after reloading");

            // color sync has to be wired up again for loaded chests
            ChestAt(Game1.getFarm(), tileA).playerChoiceColor.Value = new Color(0, 250, 0);
            yield return 2;
            AssertEqual(new Color(0, 250, 0), ChestAt(Game1.getFarm(), tileB).playerChoiceColor.Value, "partner color after reloading");
        }

        private static void AssertCollapsed(string pairId)
        {
            AssertEqual(0, CountHalves(pairId), "remaining halves");
            Assert(!ContentExists(pairId), "shared content still exists");
            Assert(Game1.hudMessages.Count > 0, "no HUD message");
        }

        /// <summary>Render something off-screen and average its opaque pixels.</summary>
        internal static Color AverageColor(Action<SpriteBatch> draw)
        {
            Color[] opaque = Render(draw).Where(pixel => pixel.A > 200).ToArray();
            Assert(opaque.Length > 0, "nothing was drawn");
            return new Color((int)opaque.Average(p => p.R), (int)opaque.Average(p => p.G), (int)opaque.Average(p => p.B));
        }

        private static Color[] Render(Action<SpriteBatch> draw)
        {
            GraphicsDevice device = Game1.graphics.GraphicsDevice;
            RenderTargetBinding[] previous = device.GetRenderTargets();
            using var target = new RenderTarget2D(device, 256, 256);
            using var batch = new SpriteBatch(device);
            device.SetRenderTarget(target);
            device.Clear(Color.Transparent);
            batch.Begin(SpriteSortMode.FrontToBack, BlendState.AlphaBlend, SamplerState.PointClamp);
            draw(batch);
            batch.End();
            device.SetRenderTargets(previous);

            var pixels = new Color[256 * 256];
            target.GetData(pixels);
            return pixels;
        }
    }
}
