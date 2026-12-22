using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.Objects;
using static QuantumChests.IntegrationTests.World;
using SObject = StardewValley.Object;

namespace QuantumChests.IntegrationTests
{
    /// <summary>Checks that nothing is lost when a part of the mod stops working, e.g. after a game update. Each test runs in a game of its own.</summary>
    internal static class BrokenPatchTests
    {
        private static readonly Harmony Harmony = new(ModId + ".IntegrationTests");

        /// <summary>Make a class of the mod throw an exception: a patcher when it's applied, or the sprite frames when they're drawn.</summary>
        public static void Break(string name)
        {
            if (name == "Runtime")
                return; // breaks and repairs things during the test

            Type type = AccessTools.TypeByName("QuantumChests." + name);
            BreakMethod(AccessTools.Method(type, "Apply") ?? AccessTools.Method(type, "Get"));
        }

        private static void BreakMethod(MethodInfo method)
        {
            Harmony.Patch(method, prefix: new HarmonyMethod(typeof(BrokenPatchTests), nameof(Throw)));
        }

        private static void RepairMethod(MethodInfo method)
        {
            Harmony.Unpatch(method, AccessTools.Method(typeof(BrokenPatchTests), nameof(Throw)));
        }

        private static void Throw()
        {
            throw new InvalidOperationException("Broken by the test.");
        }

        public static (string, Func<IEnumerable<int>>) Get(string name)
        {
            return name switch
            {
                "ObjectPlacementPatcher" or "ChestPairStackPatcher" or "ChestHitPreservePairPatcher" or "CraftingRecipePairIdPatcher"
                    => ($"without {name}, chests are locked and keep their content", Locked),
                "ChestSpriteFrames" => ("an error while drawing falls back to vanilla", Drawing),
                "Runtime" => ("an error in a patch doesn't lose a chest", Runtime),
                _ => throw new ArgumentException($"No test for {name}.")
            };
        }

        /// <summary>Create one half of a pair without the mod's help.</summary>
        private static SObject Half(string pairId, string id = ChestId)
        {
            SObject half = ItemRegistry.Create<SObject>("(BC)" + id);
            half.modData[PairIdKey] = pairId;
            return half;
        }

        /// <summary>Put a chest on the farm like one loaded from a save.</summary>
        private static Chest PlacedHalf(string pairId)
        {
            Farm farm = Game1.getFarm();
            Vector2 tile = FreeTile(farm);
            var chest = new Chest(true, tile, ChestId) { GlobalInventoryId = pairId };
            chest.modData[PairIdKey] = pairId;
            farm.objects.Add(tile, chest);
            return chest;
        }

        private static IEnumerable<int> Locked()
        {
            foreach (int wait in SinglePlayerTests.Prepare()) yield return wait;
            Farm farm = Game1.getFarm();
            Vector2 free = FreeTile(farm);
            Assert(ItemRegistry.Create("(BC)130").canBePlacedHere(farm, free), "a vanilla chest can't be placed either");
            foreach (string id in new[] { ChestId, LargeChestId })
            {
                Assert(!CraftingRecipe.craftingRecipes.ContainsKey(id), $"{id} can be crafted");
                Assert(Game1.player.craftingRecipes.ContainsKey(id), $"the player forgot the recipe for {id}");
                Assert(!Half("placing", id).canBePlacedHere(farm, free), $"{id} can be placed");
            }

            // placed chests stay where they are, whether empty or not, and can be used
            Chest a = PlacedHalf("placed"), b = PlacedHalf("placed");
            Vector2 tile = a.TileLocation;
            yield return Settle;
            for (int i = 0; i < 3; i++)
            {
                Hit(a);
                yield return 20;
            }
            Assert(ReferenceEquals(ChestAt(farm, tile), a), "the empty chest was picked up");
            a.addItem(ItemRegistry.Create("(O)390", 7));
            AssertEqual(7, b.GetItemsForPlayer().CountId("(O)390"), "stone seen by the partner");
            for (int i = 0; i < 3; i++)
            {
                Hit(a);
                yield return 20;
            }
            Assert(ReferenceEquals(ChestAt(farm, tile), a), "the full chest was moved");
            AssertEqual(2, CountHalves("placed"), "placed halves");

            // different pairs aren't merged, a pair's own halves still are
            SObject stack = Half("carried");
            stack.addToStack(Half("carried"));
            AssertEqual(2, stack.Stack, "stack of one pair");
            Give(stack);
            Assert(Game1.player.addItemToInventoryBool(Half("other")), "the other pair wasn't added");
            AssertEqual(2, CountHalves("carried"), "carried halves");
            AssertEqual(1, CountHalves("other"), "halves of the other pair");

            // nothing collapses
            farm.objects.Remove(b.TileLocation);
            yield return Settle;
            Assert(ContentExists("placed"), "content lost");
            AssertEqual(1, CountHalves("placed"), "halves after losing one");
        }

        private static IEnumerable<int> Runtime()
        {
            foreach (int wait in SinglePlayerTests.Prepare()) yield return wait;
            Farm farm = Game1.getFarm();
            Type colors = AccessTools.TypeByName("QuantumChests.PairColorStorage");

            // crafting
            MethodInfo store = AccessTools.Method(colors, "Store");
            BreakMethod(store);
            SObject pair = Craft();
            RepairMethod(store);
            string? pairId = PairId(pair);
            Assert(pairId != null, "no pair ID");

            // placing, before and after the chest is on the map
            Give(pair);
            Vector2 tile = FreeTile(farm);
            MethodInfo read = AccessTools.Method(colors, "TryGet");
            BreakMethod(read);
            bool placed = Place(farm, tile);
            RepairMethod(read);
            Assert(!placed && !farm.objects.ContainsKey(tile), "a broken chest was placed");
            AssertEqual(2, pair.Stack, "stack after the failed placement");
            MethodInfo wire = AccessTools.Method(AccessTools.TypeByName("QuantumChests.QuantumChestService"), "EnsureColorSyncWired");
            BreakMethod(wire);
            placed = Place(farm, tile);
            RepairMethod(wire);
            Assert(placed, "the placed chest wasn't used up");
            AssertEqual(2, CountHalves(pairId!), "halves after placing");

            // picking up
            Chest chest = ChestAt(farm, tile);
            MethodInfo remove = AccessTools.Method(typeof(SObject), nameof(SObject.performRemoveAction));
            BreakMethod(remove);
            Hit(chest);
            yield return 30;
            RepairMethod(remove);
            Assert(ReferenceEquals(ChestAt(farm, tile), chest), "the chest was removed");
            Assert(!chest.GetMutex().IsLocked(), "the chest is still locked");

            // stacking and trashing
            MethodInfo getPairId = AccessTools.Method(AccessTools.TypeByName("QuantumChests.ItemExtensions"), "TryGetPairId");
            SObject half = (SObject)pair.getOne();
            BreakMethod(getPairId);
            bool stacks = half.canStackWith(ItemRegistry.Create("(BC)" + ChestId));
            Utility.trashItem(ItemRegistry.Create("(O)390"));
            RepairMethod(getPairId);
            Assert(!stacks, "chests stack although their pairs are unknown");

            yield return Settle;
            AssertEqual(2, CountHalves(pairId!), "halves");
        }

        private static IEnumerable<int> Drawing()
        {
            foreach (int wait in SinglePlayerTests.Prepare()) yield return wait;
            (Chest a, _, _) = PlacedPair();
            SObject item = (SObject)a.getOne();
            int viewX = Game1.viewport.X / 64 + 1, viewY = Game1.viewport.Y / 64 + 2;
            foreach (Action<SpriteBatch> draw in new Action<SpriteBatch>[]
            {
                batch => ((SObject)a).draw(batch, viewX, viewY),
                batch => a.draw(batch, 64, 64, 1f, true),
                batch => item.drawInMenu(batch, Vector2.Zero, 1f),
                batch => item.draw(batch, viewX, viewY),
                batch => item.drawWhenHeld(batch, Vector2.Zero, Game1.player),
            })
                SinglePlayerTests.AverageColor(draw); // fails if nothing is drawn
        }
    }
}
