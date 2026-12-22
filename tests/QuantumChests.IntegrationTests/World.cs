using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Objects;
using StardewValley.Tools;
using SObject = StardewValley.Object;

namespace QuantumChests.IntegrationTests
{
    /// <summary>
    /// Helpers that act on the game the way a player does, and assertions about the result. Deliberately doesn't
    /// reference the mod's own code, so the suite can be run against any build of it.
    /// </summary>
    internal static class World
    {
        public const string ModId = "Nukulartechniker.QuantumChests";
        public const string ChestId = ModId + "_Chest";
        public const string LargeChestId = ModId + "_BigChest";
        public const string PairIdKey = ModId + "/PairId";

        /// <summary>Ticks to wait until the mod must have reacted to a lost chest.</summary>
        public const int Settle = 150;

        private static int nextTile;

        public static void Assert(bool condition, string message)
        {
            if (!condition)
                throw new TestFailedException(message);
        }

        public static void AssertEqual<T>(T expected, T actual, string what)
        {
            Assert(EqualityComparer<T>.Default.Equals(expected, actual), $"{what}: expected {expected}, got {actual}");
        }

        public static string? PairId(Item item)
        {
            return item.modData.TryGetValue(PairIdKey, out string? id) ? id : null;
        }

        /// <summary>Craft a pair the way the crafting menu does.</summary>
        public static SObject Craft(string id = ChestId)
        {
            return (SObject)new CraftingRecipe(id).createItem();
        }

        /// <summary>An unused, cleared 3x3 area on the given map.</summary>
        public static Vector2 FreeTile(GameLocation location)
        {
            int index = nextTile++;
            Vector2 tile = location is Farm
                ? new Vector2(60 + index % 6 * 3, 20 + index / 6 * 3)
                : new Vector2(5, 5);
            for (int x = -1; x <= 1; x++)
            {
                for (int y = -1; y <= 1; y++)
                {
                    Vector2 near = tile + new Vector2(x, y);
                    location.objects.Remove(near);
                    location.terrainFeatures.Remove(near);
                    location.resourceClumps.RemoveWhere(clump => clump.occupiesTile((int)near.X, (int)near.Y));
                    location.largeTerrainFeatures.RemoveWhere(feature => feature.getBoundingBox().Intersects(new Rectangle((int)near.X * 64, (int)near.Y * 64, 64, 64)));
                }
            }
            return tile;
        }

        public static void Give(Item item, int slot = 0)
        {
            Game1.player.Items[slot] = item;
            Game1.player.CurrentToolIndex = slot;
        }

        /// <summary>Place one chest from the active slot, with the same call the game makes for a click.</summary>
        public static bool Place(GameLocation location, Vector2 tile)
        {
            SObject item = Game1.player.ActiveObject;
            if (!item.placementAction(location, (int)tile.X * 64, (int)tile.Y * 64, Game1.player))
                return false;
            Game1.player.reduceActiveItemByOne();
            return true;
        }

        public static Chest ChestAt(GameLocation location, Vector2 tile)
        {
            Assert(location.objects.TryGetValue(tile, out SObject? obj) && obj is Chest, $"no chest at {tile} in {location.NameOrUniqueName}");
            return (Chest)location.objects[tile];
        }

        /// <summary>Craft a pair and place both halves on the farm.</summary>
        public static (Chest a, Chest b, string pairId) PlacedPair(string id = ChestId)
        {
            Farm farm = Game1.getFarm();
            SObject pair = Craft(id);
            Give(pair);
            Vector2 tileA = FreeTile(farm), tileB = FreeTile(farm);
            Assert(Place(farm, tileA), "first half couldn't be placed");
            Assert(Place(farm, tileB), "second half couldn't be placed");
            return (ChestAt(farm, tileA), ChestAt(farm, tileB), PairId(pair)!);
        }

        /// <summary>Hit a chest with an axe, like a player standing next to it.</summary>
        public static void Hit(Chest chest)
        {
            var axe = new Axe { lastUser = Game1.player };
            chest.performToolAction(axe);
        }

        /// <summary>Remove an item from the backpack without putting it anywhere, as selling it does.</summary>
        public static void LoseFromBackpack(Item item)
        {
            Game1.player.removeItemFromInventory(item);
        }

        public static bool ContentExists(string pairId)
        {
            return Game1.player.team.globalInventories.TryGetValue(pairId, out var inventory) && inventory.HasAny();
        }

        /// <summary>Count a pair's halves in everything the tests use as storage, independently of the mod's own scan.</summary>
        public static int CountHalves(string pairId)
        {
            return AllItems().Where(item => PairId(item) == pairId).Sum(item => Math.Max(1, item.Stack));
        }

        public static string[] AllPairIds()
        {
            return AllItems().Select(PairId).OfType<string>().Distinct().ToArray();
        }

        private static HashSet<Item> AllItems()
        {
            var seen = new HashSet<Item>(ReferenceEqualityComparer.Instance);
            void Visit(Item? item)
            {
                if (item == null || !seen.Add(item))
                    return;
                if (item is Chest chest)
                {
                    foreach (Item? inner in chest.GetItemsForPlayer())
                        Visit(inner);
                }
            }

            Utility.ForEachLocation(location =>
            {
                foreach (SObject obj in location.objects.Values)
                    Visit(obj);
                foreach (Debris debris in location.debris)
                    Visit(debris.item);
                Visit(location.GetFridge(false));
                return true;
            });
            foreach (Farmer farmer in Game1.getAllFarmers())
            {
                foreach (Item? item in farmer.Items)
                    Visit(item);
                Visit(farmer.CursorSlotItem);
            }
            return seen;
        }

        /// <summary>Remove everything the previous test left behind.</summary>
        public static void Reset()
        {
            Game1.activeClickableMenu = null;
            Game1.player.CursorSlotItem = null;
            Farm farm = Game1.getFarm();
            foreach (Vector2 tile in farm.objects.Keys.ToArray())
                farm.objects.Remove(tile);
            farm.debris.Clear();
            for (int i = 0; i < Game1.player.Items.Count; i++)
                Game1.player.Items[i] = null;
            Game1.player.team.globalInventories.Clear();
            Game1.hudMessages.Clear();
            nextTile = 0;
        }
    }
}
