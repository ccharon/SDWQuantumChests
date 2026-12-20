using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Mods;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace QuantumChests
{
    /// <summary>Reads and writes the color of a pair stored on its items, which is random at first (see <see cref="ModConstants.PairColorKey"/>).</summary>
    internal static class PairColorStorage
    {
        /// <summary>Store a color under <see cref="ModConstants.PairColorKey"/>.</summary>
        public static void Store(ModDataDictionary modData, Color color)
        {
            modData[ModConstants.PairColorKey] = color.PackedValue.ToString();
        }

        /// <summary>Try to read the color previously stored via <see cref="Store"/>.</summary>
        public static bool TryGet(ModDataDictionary modData, out Color color)
        {
            if (modData.TryGetValue(ModConstants.PairColorKey, out string? value) && uint.TryParse(value, out uint packed))
            {
                color = new Color { PackedValue = packed };
                return true;
            }

            color = default;
            return false;
        }

        /// <summary>Set a pair's color on one of its halves: as its stored color, and as its actual color if it's a real chest.</summary>
        public static void Apply(SObject item, Color color)
        {
            Store(item.modData, color);
            if (item is Chest chest && chest.playerChoiceColor.Value != color)
                chest.playerChoiceColor.Value = color;
        }

        /// <summary>The color to show for a still-unplaced item of a pair (carried, previewed, or sitting in
        /// inventory), if any. This runs for every icon in every frame, so it must never search the world for the
        /// partner; instead, recoloring a chest updates the stored color on all halves.</summary>
        public static bool TryGetColorForUnplacedItem(SObject instance, out Color color)
        {
            // vanilla uses black for "no color"
            return TryGet(instance.modData, out color) && color != Color.Black;
        }
    }
}
