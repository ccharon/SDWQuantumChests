using System;
using System.Collections.Generic;
using System.Linq;
using QuantumChests.Patching;
using StardewModdingAPI;

namespace QuantumChests
{
    /// <summary>Entry point: wires up the chest-tracking service, content edits, and Harmony patches.</summary>
    internal sealed class ModEntry : Mod
    {
        internal static QuantumChestService Service { get; private set; } = null!;

        internal static IMonitor ModMonitor { get; private set; } = null!;

        /// <summary>The patchers which keep the pair ID on the chests. Without one of them, a chest can be separated from its partner and their contents.</summary>
        private static readonly Type[] PairPatchers =
        {
            typeof(ObjectPlacementPatcher),
            typeof(ChestHitPreservePairPatcher),
            typeof(CraftingRecipePairIdPatcher),
            typeof(ChestPairStackPatcher)
        };

        public override void Entry(IModHelper helper)
        {
            ModMonitor = this.Monitor;
            I18n.Init(helper.Translation);

            Service = new QuantumChestService(this.Monitor, helper.Reflection, helper.Multiplayer);
            Service.RegisterEvents(helper.Events);
            Service.RegisterCommands(helper.ConsoleCommands);

            // each patcher is applied on its own, so one that fails doesn't take down the others
            HashSet<Type> failed = HarmonyPatcher.Apply(this,
                new ObjectPlacementPatcher(),
                new ChestCapacityPatcher(),
                new ChestColorDrawPatcher(),
                new ObjectColorDrawPatcher(),
                new ObjectHeldColorDrawPatcher(),
                new ChestColorMenuDrawPatcher(),
                new ChestColorInventoryDrawPatcher(),
                new ChestHitPreservePairPatcher(),
                new CraftingRecipePairIdPatcher(),
                new ChestPairStackPatcher(),
                new TrashCanDestructionPatcher()
            );
            bool locked = failed.Overlaps(PairPatchers);
            if (locked)
                this.LockChests();

            new ContentProvider(helper, canCraft: !locked).RegisterEvents(helper.Events);

            if (!helper.Translation.GetTranslations().Any())
                this.Monitor.Log("The translation files in this mod's i18n folder seem to be missing. The mod will still work, but you'll see 'missing translation' messages. Try reinstalling the mod to fix this.", LogLevel.Warn);

            this.Monitor.Log("Quantum Chests loaded.", LogLevel.Debug);
        }

        /// <summary>Make the chests unavailable except for opening those already placed, so that nothing in them gets lost.</summary>
        private void LockChests()
        {
            Service.DisableCollapse();
            HarmonyPatcher.Apply(this, new PlacementBlockPatcher(), new PickUpBlockPatcher(), new StackBlockPatcher());
            this.Monitor.Log("This version of Quantum Chests isn't fully compatible with your game version. To keep your items safe, you can open quantum chests which are already placed, but you can't craft, place, move or pick up any until you've updated the mod.", LogLevel.Error);
        }
    }
}
