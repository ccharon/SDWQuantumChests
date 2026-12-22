using System;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using QuantumChests.Patching;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Extensions;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Network.ChestHit;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace QuantumChests
{
    /// <summary>
    /// Vanilla's placement logic only builds a real, working <see cref="Chest"/> (inventory, mutex, menu) for a
    /// hardcoded list of vanilla chest IDs; anything else falls through to a plain, non-functional placed object.
    /// This builds the real <see cref="Chest"/> ourselves for our two item IDs instead.
    /// </summary>
    internal sealed class ObjectPlacementPatcher : BasePatcher
    {
        public override void Apply(Harmony harmony, IMonitor monitor)
        {
            harmony.Patch(
                original: RequireMethod<SObject>(nameof(SObject.placementAction)),
                prefix: this.GetHarmonyMethod(nameof(Prefix))
            );
        }

        private static bool Prefix(SObject __instance, GameLocation location, int x, int y, Farmer? who, ref bool __result)
        {
            if (!ModConstants.TryGetTier(__instance.QualifiedItemId, out _))
                return true;

            Vector2 tile = new Vector2(x / 64, y / 64);
            Chest? chest = null;

            try
            {
                // same condition and message as vanilla's own chests: mine and volcano levels are discarded with
                // everything in them, which would silently destroy this half
                if (location.objects.ContainsKey(tile) || location is MineShaft or VolcanoDungeon)
                {
                    Game1.showRedMessage(Game1.content.LoadString("Strings\\StringsFromCSFiles:Object.cs.13053"));
                    __result = false;
                    return false;
                }

                chest = new Chest(playerChest: true, tile, __instance.ItemId)
                {
                    name = __instance.Name,
                    shakeTimer = 50
                };

                foreach (string key in __instance.modData.Keys)
                    chest.modData[key] = __instance.modData[key];

                if (chest.TryGetPairId(out string? pairId))
                    chest.GlobalInventoryId = pairId;

                chest.playerChoiceColor.Value = PairColorStorage.TryGet(chest.modData, out Color storedColor) ? storedColor : ModConstants.DefaultTint;

                location.objects.Add(tile, chest);
                location.playSound("axe");

                ModEntry.Service.EnsureColorSyncWired(chest);

                __result = true;
            }
            catch (Exception ex)
            {
                // vanilla's code would place an object without an inventory. The result decides whether the item is
                // used up, so it must match what's on the map.
                LogError(nameof(ObjectPlacementPatcher), "a chest may not have been placed", ex);
                __result = chest != null && location.objects.TryGetValue(tile, out SObject? placed) && ReferenceEquals(placed, chest);
            }
            return false;
        }
    }

    /// <summary>
    /// Stops our chests from being placed. Only applied when the chests are locked (see <see cref="ModEntry"/>).
    /// </summary>
    internal sealed class PlacementBlockPatcher : BasePatcher
    {
        public override void Apply(Harmony harmony, IMonitor monitor)
        {
            harmony.Patch(
                original: RequireMethod<SObject>(nameof(SObject.canBePlacedHere)),
                postfix: this.GetHarmonyMethod(nameof(Postfix))
            );
        }

        private static void Postfix(SObject __instance, ref bool __result)
        {
            if (ModConstants.TryGetTier(__instance.QualifiedItemId, out _))
                __result = false;
        }
    }

    /// <summary>
    /// Stops our chests from being hit, and so from being moved or picked up. Only applied when the chests are locked
    /// (see <see cref="ModEntry"/>).
    /// </summary>
    internal sealed class PickUpBlockPatcher : BasePatcher
    {
        public override void Apply(Harmony harmony, IMonitor monitor)
        {
            harmony.Patch(
                original: RequireMethod<Chest>(nameof(Chest.performToolAction)),
                prefix: this.GetHarmonyMethod(nameof(Prefix))
            );
        }

        private static bool Prefix(Chest __instance, ref bool __result)
        {
            if (!ModConstants.TryGetTier(__instance.QualifiedItemId, out _))
                return true;

            __result = false;
            return false;
        }
    }

    /// <summary>
    /// Stops different pairs from being merged into one stack, by acting like the stack is full. Only applied when the
    /// chests are locked (see <see cref="ModEntry"/>), as <see cref="ChestPairStackPatcher"/> may be missing then.
    /// </summary>
    internal sealed class StackBlockPatcher : BasePatcher
    {
        public override void Apply(Harmony harmony, IMonitor monitor)
        {
            harmony.Patch(
                original: RequireMethod<Item>(nameof(Item.addToStack)),
                prefix: this.GetHarmonyMethod(nameof(Prefix))
            );
        }

        private static bool Prefix(Item __instance, Item otherStack, ref int __result)
        {
            if (!ModConstants.TryGetTier(__instance.QualifiedItemId, out _))
                return true;

            __instance.TryGetPairId(out string? pairId);
            otherStack.TryGetPairId(out string? otherPairId);
            if (pairId == otherPairId)
                return true;

            __result = otherStack.Stack;
            return false;
        }
    }

    /// <summary>
    /// Vanilla only grants the larger 70-slot capacity to chests flagged
    /// <see cref="Chest.SpecialChestTypes.BigChest"/>, which we deliberately never set (to avoid inheriting
    /// unrelated BigChest behavior elsewhere) - so this grants the large tier's capacity directly by item ID instead.
    /// </summary>
    internal sealed class ChestCapacityPatcher : BasePatcher
    {
        public override void Apply(Harmony harmony, IMonitor monitor)
        {
            harmony.Patch(
                original: RequireMethod<Chest>(nameof(Chest.GetActualCapacity)),
                postfix: this.GetHarmonyMethod(nameof(Postfix))
            );
        }

        private static void Postfix(Chest __instance, ref int __result)
        {
            if (__instance.ItemId == ModConstants.LargeChestId)
                __result = Math.Max(__result, ModConstants.LargeChestCapacity);
        }
    }

    /// <summary>
    /// Vanilla only renders <see cref="Chest.playerChoiceColor"/> for a hardcoded list of vanilla chest IDs;
    /// everything else is drawn with a plain, uncolored sprite. This replicates that colored-rendering logic
    /// for our chest IDs. Covers world rendering; <see cref="ChestColorMenuDrawPatcher"/> covers the separate
    /// menu/preview draw overload.
    /// </summary>
    internal sealed class ChestColorDrawPatcher : ChestDrawPatcher
    {
        public override void Apply(Harmony harmony, IMonitor monitor)
        {
            RequireLidFrame();

            harmony.Patch(
                original: RequireMethod<Chest>(nameof(Chest.draw), new[] { typeof(SpriteBatch), typeof(int), typeof(int), typeof(float) }),
                prefix: this.GetHarmonyMethod(nameof(Prefix))
            );
        }

        private static bool Prefix(Chest __instance, SpriteBatch spriteBatch, int x, int y, float alpha)
        {
            if (!ModConstants.TryGetTier(__instance.QualifiedItemId, out bool isLarge))
                return true;
            if (!__instance.playerChest.Value)
                return true;

            try
            {
                int lidFrame = GetLidFrame(__instance);
                int shakeOffset = __instance.shakeTimer > 0 ? Game1.random.Next(-1, 2) : 0;

                float posX = x;
                float posY = y;
                if (__instance.localKickStartTile is Vector2 kickStart)
                {
                    posX = Utility.Lerp(kickStart.X, posX, __instance.kickProgress);
                    posY = Utility.Lerp(kickStart.Y, posY, __instance.kickProgress);
                }

                float layerDepth = Math.Max(0f, ((posY + 1f) * 64f - 24f) / 10000f) + posX * 1E-05f;

                if (__instance.localKickStartTile.HasValue)
                {
                    Rectangle shadow = Game1.shadowTexture.Bounds;
                    spriteBatch.Draw(Game1.shadowTexture, Game1.GlobalToLocal(Game1.viewport, new Vector2((posX + 0.5f) * 64f, (posY + 0.5f) * 64f)), shadow, Color.Black * 0.5f, 0f, new Vector2(shadow.Center.X, shadow.Center.Y), 4f, SpriteEffects.None, 0.0001f);
                    posY -= (float)Math.Sin(__instance.kickProgress * Math.PI) * 0.5f;
                }

                if (__instance.playerChoiceColor.Value.Equals(Color.Black))
                {
                    ParsedItemData data = ItemRegistry.GetDataOrErrorItem(__instance.QualifiedItemId);
                    Texture2D texture = data.GetTexture();
                    Vector2 plainPosition = Game1.GlobalToLocal(Game1.viewport, new Vector2(posX * 64f + shakeOffset, (posY - 1f) * 64f));
                    spriteBatch.Draw(texture, plainPosition, data.GetSourceRect(), __instance.Tint * alpha, 0f, Vector2.Zero, 4f, SpriteEffects.None, layerDepth);
                    spriteBatch.Draw(texture, plainPosition, data.GetSourceRect(0, lidFrame), __instance.Tint * alpha * alpha, 0f, Vector2.Zero, 4f, SpriteEffects.None, layerDepth + 1E-05f);
                    return false;
                }

                Color color = __instance.playerChoiceColor.Value;
                DrawDyed(
                    spriteBatch, __instance, isLarge, lidFrame,
                    position: Game1.GlobalToLocal(Game1.viewport, new Vector2(posX * 64f, (posY - 1f) * 64f + shakeOffset)),
                    baseColor: color * alpha,
                    litColor: color * alpha * alpha,
                    trimColor: Color.White * alpha,
                    layerDepth: layerDepth,
                    latchPosition: Game1.GlobalToLocal(Game1.viewport, new Vector2(posX * 64f, posY * 64f + 20f))
                );
                return false;
            }
            catch (Exception ex)
            {
                return FallBackToVanilla(nameof(ChestColorDrawPatcher), ex);
            }
        }
    }

    /// <summary>
    /// Vanilla shows a translucent "about to place" preview of the currently-selected, not-yet-placed item via
    /// <c>Object.drawPlacementBounds</c> → <c>this.draw(...)</c>. Since it's still a plain <see cref="SObject"/>
    /// at that point, this dispatches to the base <see cref="SObject"/> draw override, not <c>Chest.draw</c> -
    /// a distinct rendering path <see cref="ChestColorDrawPatcher"/> (placed), <see cref="ObjectHeldColorDrawPatcher"/>
    /// (carried overhead), and <see cref="ChestColorInventoryDrawPatcher"/> (backpack icon) don't cover. A real
    /// placed <see cref="Chest"/> never reaches this method (its own override takes over polymorphically), so
    /// there's no overlap with those.
    /// </summary>
    internal sealed class ObjectColorDrawPatcher : ChestDrawPatcher
    {
        public override void Apply(Harmony harmony, IMonitor monitor)
        {
            harmony.Patch(
                original: RequireMethod<SObject>(nameof(SObject.draw), new[] { typeof(SpriteBatch), typeof(int), typeof(int), typeof(float) }),
                prefix: this.GetHarmonyMethod(nameof(Prefix))
            );
        }

        private static bool Prefix(SObject __instance, SpriteBatch spriteBatch, int x, int y, float alpha)
        {
            if (!ModConstants.TryGetTier(__instance.QualifiedItemId, out bool isLarge))
                return true;

            try
            {
                // this is always a still-unplaced plain Object, which has no playerChoiceColor of its own to read
                if (!PairColorStorage.TryGetColorForUnplacedItem(__instance, out Color tint))
                    return true; // no color to show yet, draw the plain default sprite

                DrawDyed(
                    spriteBatch, __instance, isLarge, GetRestingLidFrame(__instance),
                    position: Game1.GlobalToLocal(Game1.viewport, new Vector2(x * 64f, (y - 1f) * 64f)),
                    baseColor: tint * alpha,
                    litColor: tint * alpha * alpha,
                    trimColor: Color.White * alpha,
                    layerDepth: Math.Max(0f, ((y + 1) * 64f - 24f) / 10000f) + x * 1E-05f,
                    latchPosition: Game1.GlobalToLocal(Game1.viewport, new Vector2(x * 64f, y * 64f + 20f))
                );
                return false;
            }
            catch (Exception ex)
            {
                return FallBackToVanilla(nameof(ObjectColorDrawPatcher), ex);
            }
        }
    }

    /// <summary>
    /// While a placeable item is selected in the toolbar, vanilla shows it carried above the farmer's head via
    /// <c>Game1.drawPlayerHeldObject</c> → <see cref="SObject.drawWhenHeld"/> - a fourth rendering path, distinct
    /// from placement (<see cref="ObjectColorDrawPatcher"/>), placed (<see cref="ChestColorDrawPatcher"/>), and
    /// backpack icon (<see cref="ChestColorInventoryDrawPatcher"/>), that also never looks at any color.
    /// </summary>
    internal sealed class ObjectHeldColorDrawPatcher : ChestDrawPatcher
    {
        public override void Apply(Harmony harmony, IMonitor monitor)
        {
            harmony.Patch(
                original: RequireMethod<SObject>(nameof(SObject.drawWhenHeld)),
                prefix: this.GetHarmonyMethod(nameof(Prefix))
            );
        }

        private static bool Prefix(SObject __instance, SpriteBatch spriteBatch, Vector2 objectPosition, Farmer f)
        {
            if (!ModConstants.TryGetTier(__instance.QualifiedItemId, out bool isLarge))
                return true;

            try
            {
                if (!PairColorStorage.TryGetColorForUnplacedItem(__instance, out Color tint))
                    return true; // no color to show yet, draw the plain default sprite

                DrawDyed(
                    spriteBatch, __instance, isLarge, GetRestingLidFrame(__instance),
                    position: objectPosition,
                    baseColor: tint,
                    litColor: tint,
                    trimColor: Color.White,
                    layerDepth: Math.Max(0f, (f.StandingPixel.Y + 3) / 10000f)
                );
                return false;
            }
            catch (Exception ex)
            {
                return FallBackToVanilla(nameof(ObjectHeldColorDrawPatcher), ex);
            }
        }
    }

    /// <summary>
    /// Same problem as <see cref="ChestColorDrawPatcher"/>, but for the second draw overload vanilla uses for
    /// menu/preview rendering (e.g. the color picker's preview icon) - it also hardcodes sprite offsets per
    /// vanilla ID and falls back to nonsensical offsets for anything else.
    /// </summary>
    internal sealed class ChestColorMenuDrawPatcher : ChestDrawPatcher
    {
        public override void Apply(Harmony harmony, IMonitor monitor)
        {
            RequireLidFrame();

            harmony.Patch(
                original: RequireMethod<Chest>(nameof(Chest.draw), new[] { typeof(SpriteBatch), typeof(int), typeof(int), typeof(float), typeof(bool) }),
                prefix: this.GetHarmonyMethod(nameof(Prefix))
            );
        }

        private static bool Prefix(Chest __instance, SpriteBatch spriteBatch, int x, int y, float alpha, bool local)
        {
            if (!ModConstants.TryGetTier(__instance.QualifiedItemId, out bool isLarge))
                return true;
            if (!__instance.playerChest.Value)
                return true;

            try
            {
                int shakeOffset = __instance.shakeTimer > 0 ? Game1.random.Next(-1, 2) : 0;

                if (__instance.playerChoiceColor.Value.Equals(Color.Black))
                {
                    ParsedItemData data = ItemRegistry.GetDataOrErrorItem(__instance.QualifiedItemId);
                    spriteBatch.Draw(data.GetTexture(), local ? new Vector2(x, y - 64) : Game1.GlobalToLocal(Game1.viewport, new Vector2(x * 64 + shakeOffset, (y - 1) * 64)), data.GetSourceRect(), __instance.Tint * alpha, 0f, Vector2.Zero, 4f, SpriteEffects.None, local ? 0.89f : (y * 64 + 4) / 10000f);
                    return false;
                }

                Color color = __instance.playerChoiceColor.Value;
                DrawDyed(
                    spriteBatch, __instance, isLarge, GetLidFrame(__instance),
                    position: local ? new Vector2(x, y - 64) : Game1.GlobalToLocal(Game1.viewport, new Vector2(x * 64, (y - 1) * 64 + shakeOffset)),
                    baseColor: color * alpha,
                    litColor: color * alpha * alpha,
                    trimColor: Color.White * alpha,
                    layerDepth: local ? 0.9f : (y * 64 + 4) / 10000f,
                    depthStep: local ? 0.005f : 0.0001f,
                    latchPosition: local ? new Vector2(x, y + 20) : Game1.GlobalToLocal(Game1.viewport, new Vector2(x * 64, y * 64 + 20))
                );
                return false;
            }
            catch (Exception ex)
            {
                return FallBackToVanilla(nameof(ChestColorMenuDrawPatcher), ex);
            }
        }
    }

    /// <summary>
    /// Vanilla's inventory-slot icon rendering draws a single plain sprite and never looks at
    /// <see cref="Chest.playerChoiceColor"/> at all - even a placed, dyed chest loses its color the moment
    /// it's picked back up. This shows the pair's chosen color on the icon instead, so entangled partners
    /// still sitting in your inventory can be told apart by color before you place them.
    /// </summary>
    internal sealed class ChestColorInventoryDrawPatcher : ChestDrawPatcher
    {
        public override void Apply(Harmony harmony, IMonitor monitor)
        {
            harmony.Patch(
                original: RequireMethod<SObject>(nameof(SObject.drawInMenu), new[] { typeof(SpriteBatch), typeof(Vector2), typeof(float), typeof(float), typeof(float), typeof(StackDrawType), typeof(Color), typeof(bool) }),
                prefix: this.GetHarmonyMethod(nameof(Prefix))
            );
        }

        private static bool Prefix(SObject __instance, SpriteBatch spriteBatch, Vector2 location, float scaleSize, float transparency, float layerDepth, StackDrawType drawStackNumber, Color color, bool drawShadow)
        {
            if (!ModConstants.TryGetTier(__instance.QualifiedItemId, out bool isLarge))
                return true;

            try
            {
                if (GetChosenColor(__instance) is not Color tint)
                    return true; // no color to show yet, draw the plain default sprite

                // drawShadow is ignored because vanilla's drawInMenu never draws a shadow for bigCraftables either
                __instance.AdjustMenuDrawForRecipes(ref transparency, ref scaleSize);

                float scale = scaleSize > 0.2f ? scaleSize / 2f : scaleSize; // bigCraftables are drawn at half the requested icon scale, same as vanilla
                Color blendedTint = new Color(tint.R * color.R / 255, tint.G * color.G / 255, tint.B * color.B / 255, tint.A * color.A / 255);
                DrawDyed(
                    spriteBatch, __instance, isLarge, GetRestingLidFrame(__instance),
                    position: location + new Vector2(32f, 32f),
                    baseColor: blendedTint * transparency,
                    litColor: blendedTint * transparency,
                    trimColor: color * transparency,
                    layerDepth: layerDepth,
                    centered: true,
                    scale: 4f * scale
                );

                __instance.DrawMenuIcons(spriteBatch, location, scaleSize, transparency, layerDepth, drawStackNumber, color);
                return false;
            }
            catch (Exception ex)
            {
                return FallBackToVanilla(nameof(ChestColorInventoryDrawPatcher), ex);
            }
        }

        /// <summary>
        /// The color to show for this chest icon: its own chosen color if it's a placed-then-picked-up
        /// <see cref="Chest"/> instance, or otherwise the color stored for its pair.
        /// </summary>
        private static Color? GetChosenColor(SObject instance)
        {
            if (instance is Chest chest && chest.playerChoiceColor.Value != Color.Black)
                return chest.playerChoiceColor.Value;

            if (PairColorStorage.TryGetColorForUnplacedItem(instance, out Color color))
                return color;

            return null;
        }
    }

    /// <summary>
    /// Vanilla picks up an emptied chest by discarding the actual item instance and reconstructing a brand new
    /// one from just its item ID - silently stripping our pair ID the moment a quantum chest is emptied and
    /// retrieved. Preserves identity by handing off the real instance instead.
    /// </summary>
    internal sealed class ChestHitPreservePairPatcher : BasePatcher
    {
        private static FieldInfo chestHitField = null!;

        public override void Apply(Harmony harmony, IMonitor monitor)
        {
            chestHitField = RequireField<FarmerTeam, ChestHitSynchronizer>("chestHit");

            harmony.Patch(
                original: RequireMethod<Chest>(nameof(Chest.HandleChestHit)),
                prefix: this.GetHarmonyMethod(nameof(Prefix))
            );
        }

        private static bool Prefix(Chest __instance, ChestHitArgs args)
        {
            if (!ModConstants.TryGetTier(__instance.QualifiedItemId, out _))
                return true;

            try
            {
                if (!__instance.isEmpty())
                    return true; // not empty: let vanilla's normal "kick the chest" behavior run unmodified

                __instance.GetMutex().RequestLock(() => PickUp(__instance, args));
            }
            catch (Exception ex)
            {
                OnError(ex);
            }
            return false;
        }

        /// <summary>Turn an empty chest into an item on the ground, and release its lock.</summary>
        private static void PickUp(Chest chest, ChestHitArgs args)
        {
            try
            {
                chest.clearNulls();
                if (!chest.isEmpty())
                    return; // became non-empty while waiting for the lock

                GameLocation location = args.Location;
                Vector2 tile = Utility.PointToVector2(args.ChestTile);

                // everything that can fail comes before the removal, so an error leaves the chest where it is
                chest.performRemoveAction();
                Debris debris = new(chest, args.ToolPosition, Utility.PointToVector2(args.StandingPixel));
                if (location.objects.Remove(tile) && chest.Type == "Crafting" && chest.Fragility != 2)
                    location.debris.Add(debris);

                var chestHit = (ChestHitSynchronizer)chestHitField.GetValue(Game1.player.team)!;
                chestHit.SignalDelete(location, args.ChestTile.X, args.ChestTile.Y);
            }
            catch (Exception ex)
            {
                OnError(ex);
            }
            finally
            {
                chest.GetMutex().ReleaseLock();
            }
        }

        /// <summary>Handle an error. Vanilla's code must not run instead, since it would drop a chest without its pair ID.</summary>
        private static void OnError(Exception ex)
        {
            LogError(nameof(ChestHitPreservePairPatcher), "a chest may not have been picked up", ex);
        }
    }

    /// <summary>
    /// Stamps a fresh, shared pair ID into <c>modData</c> the moment a chest pair is crafted, so the two physical
    /// chests produced by one recipe craft are recognized as entangled partners. Also assigns a random color
    /// from vanilla's own predefined chest palette, so a freshly-crafted pair is already visually distinct from
    /// other pairs before either half is ever placed or dyed.
    /// </summary>
    internal sealed class CraftingRecipePairIdPatcher : BasePatcher
    {
        public override void Apply(Harmony harmony, IMonitor monitor)
        {
            harmony.Patch(
                original: RequireMethod<CraftingRecipe>(nameof(CraftingRecipe.createItem)),
                postfix: this.GetHarmonyMethod(nameof(Postfix))
            );
        }

        private static void Postfix(Item __result)
        {
            if (__result == null)
                return;
            if (!ModConstants.TryGetTier(__result.QualifiedItemId, out _))
                return;
            if (__result.TryGetPairId(out _))
                return;

            __result.modData[ModConstants.PairIdKey] = Guid.NewGuid().ToString("N");

            try
            {
                // selection 0 is Color.Black ("no color"), so only pick among the 20 real predefined swatches
                int selection = Game1.random.Next(1, DiscreteColorPicker.totalColors);
                PairColorStorage.Store(__result.modData, DiscreteColorPicker.getColorFromSelection(selection));
            }
            catch (Exception ex)
            {
                LogError(nameof(CraftingRecipePairIdPatcher), "new pairs have the default color", ex);
            }
        }
    }

    /// <summary>
    /// Vanilla stacking only compares item ID/name/quality, so two different pairs would otherwise merge into
    /// one stack the moment they share an item ID - corrupting both pairs. Forces our chest items to stack
    /// only when they share the exact same pair ID - and forces them <em>to</em> stack when they do, even if
    /// vanilla's own check disagrees: vanilla requires both items to be the exact same .NET type, but a
    /// placed-then-collected chest is a real <see cref="Chest"/> instance while a never-placed one is still a
    /// plain <see cref="SObject"/>. See ARCHITECTURE.md for why both directions are necessary.
    /// </summary>
    internal sealed class ChestPairStackPatcher : BasePatcher
    {
        public override void Apply(Harmony harmony, IMonitor monitor)
        {
            harmony.Patch(
                original: RequireMethod<Item>(nameof(Item.canStackWith)),
                postfix: this.GetHarmonyMethod(nameof(Postfix))
            );
        }

        private static void Postfix(Item __instance, ISalable other, ref bool __result)
        {
            if (!ModConstants.TryGetTier(__instance.QualifiedItemId, out _))
                return;
            if (other is not Item otherItem || otherItem.QualifiedItemId != __instance.QualifiedItemId)
                return;

            try
            {
                bool isPaired = __instance.TryGetPairId(out string? pairId);
                bool isOtherPaired = otherItem.TryGetPairId(out string? otherPairId);
                if (isPaired || isOtherPaired) // unpaired chests (e.g. from an item spawner) are left to vanilla
                    __result = pairId == otherPairId;
            }
            catch (Exception ex)
            {
                LogError(nameof(ChestPairStackPatcher), "quantum chests don't stack", ex);
                __result = false; // merging two different pairs would lose one of them
            }
        }
    }

    /// <summary>
    /// Every inventory menu's trash can (<c>MenuWithInventory</c>, <c>InventoryPage</c>, <c>CraftingPage</c>,
    /// <c>JunimoNoteMenu</c>) discards its held item by calling <see cref="Utility.trashItem"/> directly - which
    /// never touches <see cref="Farmer.Items"/> or <see cref="GameLocation.objects"/>, so neither event
    /// <see cref="QuantumChestService"/> listens for (<c>Player.InventoryChanged</c>, <c>World.ObjectListChanged</c>)
    /// ever fires. Without this patch, trashing one half of a pair leaves its partner behind until some unrelated
    /// event (e.g. picking the partner up) happens to trigger a rescan.
    /// </summary>
    internal sealed class TrashCanDestructionPatcher : BasePatcher
    {
        public override void Apply(Harmony harmony, IMonitor monitor)
        {
            harmony.Patch(
                original: RequireMethod<Utility>(nameof(Utility.trashItem)),
                postfix: this.GetHarmonyMethod(nameof(Postfix))
            );
        }

        private static void Postfix(Item item)
        {
            try
            {
                if (item.TryGetPairId(out string? pairId))
                    ModEntry.Service.RequestCheck(pairId);
            }
            catch (Exception ex)
            {
                LogError(nameof(TrashCanDestructionPatcher), "the partner of a trashed chest may stay behind", ex);
            }
        }
    }
}
