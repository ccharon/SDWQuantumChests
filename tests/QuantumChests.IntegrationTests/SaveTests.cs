using System;
using System.Collections.Generic;
using System.Linq;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Objects;
using static QuantumChests.IntegrationTests.World;

namespace QuantumChests.IntegrationTests
{
    /// <summary>Loads a copy of an existing save, and checks that simply playing on doesn't change its pairs.</summary>
    internal sealed class SaveTests
    {
        private readonly string save;

        public SaveTests(string save)
        {
            this.save = save;
        }

        public (string, Func<IEnumerable<int>>)[] All => new (string, Func<IEnumerable<int>>)[]
        {
            ($"save {this.save}: pairs stay intact", this.PlayOn),
        };

        /// <summary>Each pair's number of halves and its shared content.</summary>
        private static Dictionary<string, string> Snapshot()
        {
            var pairs = new Dictionary<string, string>();
            foreach (string pairId in AllPairIds())
            {
                string content = Game1.player.team.globalInventories.TryGetValue(pairId, out var items)
                    ? string.Join(",", items.Where(item => item != null).Select(item => $"{item.QualifiedItemId}x{item.Stack}"))
                    : "";
                pairs[pairId] = $"{CountHalves(pairId)} halves, content: {content}";
            }
            return pairs;
        }

        private static void AssertSame(Dictionary<string, string> before, string when)
        {
            Dictionary<string, string> after = Snapshot();
            foreach (string pairId in before.Keys.Union(after.Keys))
                AssertEqual(before.GetValueOrDefault(pairId), after.GetValueOrDefault(pairId), $"pair {pairId} {when}");
        }

        private IEnumerable<int> PlayOn()
        {
            SaveGame.Load(this.save);
            Game1.exitActiveMenu();
            foreach (int wait in ModEntry.Until(() => Context.IsPlayerFree, 7200, "the save to load"))
                yield return wait;
            Game1.options.pauseWhenOutOfFocus = false;

            Dictionary<string, string> before = Snapshot();
            Assert(before.Count > 0, "the save has no quantum chests");
            Console.WriteLine("PAIRS\n" + string.Join("\n", before.Select(pair => $"{pair.Key}: {pair.Value}")));
            yield return 300;
            AssertSame(before, "after loading");

            // carry every placed chest of a complete pair around once, like a player rearranging them
            foreach (Chest chest in PlacedQuantumChests())
            {
                GameLocation location = chest.Location;
                var tile = chest.TileLocation;
                location.objects.Remove(tile);
                Game1.player.CursorSlotItem = chest;
                yield return 10;
                Game1.player.CursorSlotItem = null;
                location.objects.Add(tile, chest);
                yield return 10;
            }
            AssertSame(before, "after moving each chest");

            int day = Game1.dayOfMonth;
            Game1.player.isInBed.Value = true;
            Game1.NewDay(0f);
            foreach (int wait in ModEntry.Until(() => Game1.dayOfMonth != day && Context.IsWorldReady && Game1.activeClickableMenu is not SaveGameMenu && !Game1.newDay, 7200, "the next day"))
                yield return wait;
            yield return 300;

            // content may change overnight through Automate and the like, but no half may vanish
            Dictionary<string, string> after = Snapshot();
            foreach ((string pairId, string state) in before)
                AssertEqual(state.Split(',')[0], after.GetValueOrDefault(pairId)?.Split(',')[0], $"pair {pairId} after sleeping");
        }

        private static List<Chest> PlacedQuantumChests()
        {
            var chests = new List<Chest>();
            Utility.ForEachLocation(location =>
            {
                chests.AddRange(location.objects.Values.OfType<Chest>().Where(chest => PairId(chest) is { } id && CountHalves(id) == 2));
                return true;
            });
            return chests;
        }
    }
}
