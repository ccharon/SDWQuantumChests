using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace QuantumChests.Patching
{
    /// <summary>
    /// Base implementation for the patchers which draw a chest in its pair's color, each for one of vanilla's draw
    /// methods (see ARCHITECTURE.md, "Color rendering").
    /// </summary>
    internal abstract class ChestDrawPatcher : BasePatcher
    {
        private static FieldInfo currentLidFrameField = null!;

        /// <summary>Find the private field needed by <see cref="GetLidFrame"/>.</summary>
        protected static void RequireLidFrame()
        {
            currentLidFrameField = RequireField<Chest, int>("currentLidFrame");
        }

        /// <summary>Get a placed chest's current lid animation frame. The patcher must call <see cref="RequireLidFrame"/> first.</summary>
        protected static int GetLidFrame(Chest chest)
        {
            return (int)currentLidFrameField.GetValue(chest)!;
        }

        /// <summary>Get the lid frame of an item that isn't placed, and so has no lid animation.</summary>
        protected static int GetRestingLidFrame(SObject item)
        {
            return item.ParentSheetIndex + 1;
        }

        /// <summary>Draw a chest with vanilla's layered dye technique.</summary>
        /// <param name="spriteBatch">The sprite batch being drawn.</param>
        /// <param name="item">The chest to draw.</param>
        /// <param name="isLarge">Whether it's the large tier.</param>
        /// <param name="lidFrame">The lid animation frame.</param>
        /// <param name="position">The screen position.</param>
        /// <param name="baseColor">The tint of the recolored base.</param>
        /// <param name="litColor">The tint of the highlight above the base.</param>
        /// <param name="trimColor">The tint of the metal trim and latch, which don't take the pair's color.</param>
        /// <param name="layerDepth">The layer depth of the base.</param>
        /// <param name="depthStep">The distance between two layers.</param>
        /// <param name="latchPosition">The screen position of the separate latch highlight, or <c>null</c> to not draw it.</param>
        /// <param name="centered">Whether <paramref name="position"/> is the sprite's center instead of its top left corner.</param>
        /// <param name="scale">The pixel scale.</param>
        protected static void DrawDyed(SpriteBatch spriteBatch, SObject item, bool isLarge, int lidFrame, Vector2 position, Color baseColor, Color litColor, Color trimColor, float layerDepth, float depthStep = 1E-05f, Vector2? latchPosition = null, bool centered = false, float scale = 4f)
        {
            ParsedItemData data = ItemRegistry.GetDataOrErrorItem(item.QualifiedItemId);
            Texture2D texture = data.GetTexture();
            ChestSpriteFrames frames = ChestSpriteFrames.Get(data, isLarge, lidFrame);
            Vector2 origin = centered ? new Vector2(frames.Base.Width / 2f, frames.Base.Height / 2f) : Vector2.Zero;

            // the trim must end up on top, or the highlight would recolor it
            spriteBatch.Draw(texture, position, frames.Base, baseColor, 0f, origin, scale, SpriteEffects.None, layerDepth);
            spriteBatch.Draw(texture, position, frames.Lit, litColor, 0f, origin, scale, SpriteEffects.None, layerDepth + depthStep);
            if (latchPosition.HasValue)
                spriteBatch.Draw(texture, latchPosition.Value, frames.Latch, trimColor, 0f, Vector2.Zero, scale, SpriteEffects.None, layerDepth + depthStep * 2);
            spriteBatch.Draw(texture, position, frames.Open, trimColor, 0f, origin, scale, SpriteEffects.None, layerDepth + depthStep * 2);
        }

        /// <summary>Handle an error while drawing. An exception which escapes to the game's draw loop would repeat every frame until SMAPI closes the game.</summary>
        /// <returns>Returns true, so that a prefix falls back to vanilla's uncolored sprite.</returns>
        protected static bool FallBackToVanilla(string patcherName, Exception ex)
        {
            LogError(patcherName, "chests are drawn without their color", ex);
            return true;
        }
    }
}
