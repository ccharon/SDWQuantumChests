using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Inventories;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace QuantumChests
{
    /// <summary>
    /// Keeps the contents of collapsed pairs in the save for a while, so that a collapse caused by an error can be
    /// undone with a console command. Only used on the host's computer.
    /// </summary>
    internal sealed class CollapsedContents
    {
        private const string RestoreCommand = "quantumchests_restore";

        private const int DaysToKeep = 28;

        /// <summary>The start of the global inventory IDs used here, followed by <c>day/itemId/pairId</c>.</summary>
        private const string KeyPrefix = ModConstants.ModId + "/Collapsed/";

        private readonly IMonitor monitor;

        private sealed record Entry(string Key, int Day, string ItemId, string PairId);

        public CollapsedContents(IMonitor monitor)
        {
            this.monitor = monitor;
        }

        public void RegisterCommands(ICommandHelper commands)
        {
            commands.Add(
                RestoreCommand,
                $"Restores a collapsed pair of quantum chests with its contents.\n\nUsage: {RestoreCommand}\nLists the pairs which collapsed in the last {DaysToKeep} days.\n\nUsage: {RestoreCommand} <pair ID>\nGives you the pair back.",
                (_, args) => this.OnRestoreCommand(args)
            );
        }

        /// <summary>Whether a global inventory holds the contents of a collapsed pair.</summary>
        public static bool IsCollapsed(string globalInventoryId)
        {
            return globalInventoryId.StartsWith(KeyPrefix);
        }

        /// <summary>Add every item kept here to a set.</summary>
        public static void MarkItems(HashSet<SObject> items)
        {
            foreach ((string id, Inventory inventory) in Game1.player.team.globalInventories.Pairs)
            {
                if (IsCollapsed(id))
                    MarkAll(inventory);
            }

            void MarkAll(IEnumerable<Item?> list)
            {
                foreach (SObject obj in list.OfType<SObject>())
                    Mark(obj);
            }

            void Mark(SObject obj)
            {
                if (!items.Add(obj))
                    return;
                if (obj is Chest { GlobalInventoryId: null } chest) // a shared inventory may still be in use
                    MarkAll(chest.Items);
                if (obj.heldObject.Value is SObject held)
                    Mark(held);
            }
        }

        /// <summary>Move the contents of a collapsed pair here.</summary>
        /// <param name="pairId">The pair ID.</param>
        /// <param name="itemId">The unqualified item ID of the chests, if known.</param>
        /// <param name="contents">The shared inventory, which will be emptied.</param>
        public void Store(string pairId, string? itemId, Inventory contents)
        {
            List<Item> items = contents.Where(item => item != null).ToList();
            if (items.Count == 0)
                return;

            itemId ??= items.Count > Chest.capacity ? ModConstants.LargeChestId : ModConstants.ChestId;
            contents.Clear();
            Game1.player.team.GetOrCreateGlobalInventory($"{KeyPrefix}{Game1.Date.TotalDays}/{itemId}/{pairId}").AddRange(items);

            this.monitor.Log($"The contents of collapsed pair {pairId} were: {Describe(items)}. If this wasn't supposed to happen, enter '{RestoreCommand} {pairId}' in this console within {DaysToKeep} days to get them back.", LogLevel.Info);
        }

        /// <summary>Delete contents which were kept long enough.</summary>
        public void RemoveExpired()
        {
            foreach (Entry entry in GetEntries())
            {
                if (Game1.Date.TotalDays - entry.Day > DaysToKeep)
                    Game1.player.team.globalInventories.Remove(entry.Key);
            }
        }

        private void OnRestoreCommand(string[] args)
        {
            if (!Context.IsWorldReady || !Context.IsMainPlayer)
            {
                this.monitor.Log("You need to load a save first, and only the host can use this command.", LogLevel.Error);
                return;
            }

            List<Entry> entries = GetEntries();
            if (args.Length == 0)
            {
                if (entries.Count == 0)
                    this.monitor.Log($"No pair with contents collapsed in the last {DaysToKeep} days.", LogLevel.Info);
                foreach (Entry entry in entries)
                    this.monitor.Log($"{entry.PairId}, {Game1.Date.TotalDays - entry.Day} days ago: {Describe(Game1.player.team.globalInventories[entry.Key])}", LogLevel.Info);
                return;
            }

            entries.RemoveAll(entry => entry.PairId != args[0]);
            if (entries.Count == 0)
            {
                this.monitor.Log($"There's no collapsed pair with the ID '{args[0]}'. Enter '{RestoreCommand}' for a list.", LogLevel.Error);
                return;
            }

            Restore(args[0], entries);
            this.monitor.Log($"Restored pair {args[0]}. The chests are in your inventory, or on the ground if it's full.", LogLevel.Info);
        }

        private static void Restore(string pairId, List<Entry> entries)
        {
            FarmerTeam team = Game1.player.team;
            foreach (Entry entry in entries)
            {
                Inventory stored = team.globalInventories[entry.Key];
                List<Item> items = stored.Where(item => item != null).ToList();
                stored.Clear();
                team.globalInventories.Remove(entry.Key);
                team.GetOrCreateGlobalInventory(pairId).AddRange(items);
            }

            Item pair = ItemRegistry.Create("(BC)" + entries[0].ItemId, 2);
            pair.modData[ModConstants.PairIdKey] = pairId;
            if (!Game1.player.addItemToInventoryBool(pair))
                Game1.createItemDebris(pair, Game1.player.getStandingPosition(), Game1.player.FacingDirection, Game1.player.currentLocation);
        }

        private static List<Entry> GetEntries()
        {
            var entries = new List<Entry>();
            foreach (string key in Game1.player.team.globalInventories.Keys)
            {
                if (TryParse(key, out Entry? entry))
                    entries.Add(entry);
            }
            return entries;
        }

        private static bool TryParse(string key, [NotNullWhen(true)] out Entry? entry)
        {
            entry = null;
            if (!IsCollapsed(key))
                return false;

            string[] parts = key[KeyPrefix.Length..].Split('/');
            if (parts.Length == 3 && int.TryParse(parts[0], out int day))
                entry = new Entry(key, day, parts[1], parts[2]);
            return entry != null;
        }

        private static string Describe(IEnumerable<Item?> items)
        {
            return string.Join(", ", items.Where(item => item != null).Select(item => $"{item!.Stack}x {item.DisplayName}"));
        }
    }
}
