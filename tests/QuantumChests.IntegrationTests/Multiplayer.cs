using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Network;
using StardewValley.Objects;
using static QuantumChests.IntegrationTests.World;
using SObject = StardewValley.Object;

namespace QuantumChests.IntegrationTests
{
    /// <summary>A command from the host to the farmhand's game, and its answer.</summary>
    internal sealed record Command(int Id, string Name, string[] Args);

    internal sealed record Reply(int Id, string? Error, string? Value);

    /// <summary>The host's handle on the second game instance.</summary>
    internal sealed class FarmhandLink
    {
        private readonly IModHelper helper;
        private readonly Dictionary<int, Reply> replies = new();
        private int nextId;

        public string? Value { get; private set; }

        public FarmhandLink(IModHelper helper)
        {
            this.helper = helper;
            helper.Events.Multiplayer.ModMessageReceived += (_, e) =>
            {
                if (e.FromModID == helper.ModContent.ModID && e.Type == nameof(Reply))
                {
                    Reply reply = e.ReadAs<Reply>();
                    this.replies[reply.Id] = reply;
                }
            };
        }

        /// <summary>Run a command in the farmhand's game and wait for its answer, which ends up in <see cref="Value"/>.</summary>
        public IEnumerable<int> Do(string name, params object[] args)
        {
            int id = ++this.nextId;
            this.helper.Multiplayer.SendMessage(new Command(id, name, args.Select(arg => arg.ToString()!).ToArray()), nameof(Command), new[] { this.helper.ModContent.ModID });
            foreach (int wait in ModEntry.Until(() => this.replies.ContainsKey(id), 1800, $"the farmhand to do '{name}'"))
                yield return wait;
            Reply reply = this.replies[id];
            Assert(reply.Error == null, $"farmhand failed to do '{name}': {reply.Error}");
            this.Value = reply.Value;
        }

        public static void Quit(IModHelper helper)
        {
            helper.Multiplayer.SendMessage(new Command(0, "quit", Array.Empty<string>()), nameof(Command), new[] { helper.ModContent.ModID });
        }
    }

    /// <summary>Runs in the second game instance: joins the host and executes its commands.</summary>
    internal sealed class FarmhandSide
    {
        private readonly IModHelper helper;
        private readonly Queue<Command> commands = new();

        public FarmhandSide(IModHelper helper)
        {
            this.helper = helper;
            helper.Events.Multiplayer.ModMessageReceived += (_, e) =>
            {
                if (e.FromModID == helper.ModContent.ModID && e.Type == nameof(Command))
                    this.commands.Enqueue(e.ReadAs<Command>());
            };
        }

        public IEnumerable<int> Join()
        {
            object multiplayer = typeof(Game1).GetField("multiplayer", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(null)!;
            MethodInfo initClient = multiplayer.GetType().GetMethod("InitClient")!;

            FarmhandMenu? menu = null;
            for (int attempt = 0; attempt < 60; attempt++)
            {
                menu = new FarmhandMenu((Client)initClient.Invoke(multiplayer, new object[] { new LidgrenClient("127.0.0.1") })!);
                TitleMenu.subMenu = menu;
                for (int i = 0; i < 300 && menu.MenuSlots.Count == 0 && !menu.client.timedOut; i++)
                    yield return 1;
                if (menu.MenuSlots.Count > 0)
                    break;
            }
            foreach (int wait in Enter(menu!))
                yield return wait;
        }

        /// <summary>Join as the second split-screen player, whose game opens the farmhand menu by itself.</summary>
        public IEnumerable<int> JoinSplitScreen()
        {
            foreach (int wait in ModEntry.Until(() => Game1.activeClickableMenu is FarmhandMenu { MenuSlots.Count: > 0 }, 3600, "the split-screen farmhand menu"))
                yield return wait;
            foreach (int wait in Enter((FarmhandMenu)Game1.activeClickableMenu))
                yield return wait;
        }

        private static IEnumerable<int> Enter(FarmhandMenu menu)
        {
            Assert(menu.MenuSlots.Count > 0, "the host never offered a farmhand slot");

            var slot = (FarmhandMenu.FarmhandSlot)menu.MenuSlots[0];
            slot.Farmer.Name = slot.Farmer.displayName = "Farmhand";
            slot.Farmer.favoriteThing.Value = "Tests";
            slot.Farmer.isCustomized.Value = true;
            slot.Activate();
            foreach (int wait in ModEntry.Until(() => Context.IsWorldReady, 3600, "the farmhand to join"))
                yield return wait;
            yield return 60;
            Game1.options.pauseWhenOutOfFocus = false;
            foreach (int wait in ModEntry.Until(() => Context.IsPlayerFree, 3600, "the farmhand to be free"))
                yield return wait;
        }

        public IEnumerable<int> Serve()
        {
            for (int idle = 0; idle < 18000 && Context.IsWorldReady; idle++)
            {
                while (this.commands.TryDequeue(out Command? command))
                {
                    if (command.Name == "quit")
                        yield break;
                    idle = 0;
                    string? error = null, value = null;
                    try
                    {
                        value = this.Execute(command.Name, command.Args);
                    }
                    catch (Exception ex)
                    {
                        error = ex.ToString();
                    }
                    this.helper.Multiplayer.SendMessage(new Reply(command.Id, error, value), nameof(Reply), new[] { this.helper.ModContent.ModID });
                }
                yield return 1;
            }
        }

        private string? Execute(string name, string[] args)
        {
            Farmer player = Game1.player;
            switch (name)
            {
                case "ready":
                    return $"{Game1.currentLocation.NameOrUniqueName}";

                case "warp":
                    Game1.warpFarmer(args[0], int.Parse(args[1]), int.Parse(args[2]), false);
                    return null;

                case "reset":
                    Game1.activeClickableMenu = null;
                    for (int i = 0; i < player.Items.Count; i++)
                        player.Items[i] = null;
                    Game1.hudMessages.Clear();
                    return null;

                case "give": // pair ID, stack size
                    Item half = ItemRegistry.Create("(BC)" + ChestId, args.Length > 1 ? int.Parse(args[1]) : 1);
                    half.modData[PairIdKey] = args[0];
                    Give(half);
                    return null;

                case "place": // tile in the current location
                    return Place(Game1.currentLocation, new Vector2(int.Parse(args[0]), int.Parse(args[1]))).ToString();

                case "lose":
                    LoseFromBackpack(player.Items[0]);
                    return null;

                case "hold": // pick the half up with the crafting page's own cursor, which isn't synced to the host
                    var menu = new GameMenu(GameMenu.craftingTab, playOpeningSound: false);
                    Game1.activeClickableMenu = menu;
                    var page = (CraftingPage)menu.GetCurrentPage();
                    Rectangle bounds = page.inventory.inventory[0].bounds;
                    page.receiveLeftClick(bounds.Center.X, bounds.Center.Y);
                    Assert(page.heldItem != null, "nothing held");
                    return null;

                case "trash-held":
                    page = (CraftingPage)((GameMenu)Game1.activeClickableMenu).GetCurrentPage();
                    page.receiveLeftClick(page.trashCan.bounds.Center.X, page.trashCan.bounds.Center.Y);
                    Assert(page.heldItem == null, "not trashed");
                    return null;

                case "put-back":
                    page = (CraftingPage)((GameMenu)Game1.activeClickableMenu).GetCurrentPage();
                    bounds = page.inventory.inventory[0].bounds;
                    page.receiveLeftClick(bounds.Center.X, bounds.Center.Y);
                    Game1.activeClickableMenu = null;
                    return null;

                case "recolor": // tile in the current location, packed color
                    ChestAt(Game1.currentLocation, new Vector2(int.Parse(args[0]), int.Parse(args[1]))).playerChoiceColor.Value = new Color { PackedValue = uint.Parse(args[2]) };
                    return null;

                case "backpack-color":
                    return player.Items[0]?.modData.TryGetValue(ModId + "/PairColor", out string? color) == true ? color : "none";

                case "leave":
                    // late enough for the host to get the reply and act on it first
                    DelayedAction.functionAfterDelay(() => Game1.ExitToTitle(), 1500);
                    return null;

                case "has-item":
                    return (player.Items[0] != null).ToString();

                case "hud":
                    return Game1.hudMessages.Count.ToString();

                default:
                    throw new InvalidOperationException($"unknown command {name}");
            }
        }
    }

    /// <summary>Runs in the host's game, with a farmhand connected over localhost.</summary>
    internal sealed class MultiplayerTests
    {
        /// <summary>Generous compared to <see cref="World.Settle"/>: the mod waits for the network before it declares a half lost.</summary>
        private const int NetSettle = 300;

        public const string JoinTest = "mp: farmhand joins";

        private readonly FarmhandLink farmhand;

        public MultiplayerTests(IModHelper helper)
        {
            this.farmhand = new FarmhandLink(helper);
        }

        public (string, Func<IEnumerable<int>>)[] All => new (string, Func<IEnumerable<int>>)[]
        {
            (JoinTest, this.Join),
            ("mp: farmhand places a half while the partner is on an unsynced map", this.PartnerUnsynced),
            ("mp: host kicks a full chest next to the farmhand, partner unsynced", this.KickNearFarmhand),
            ("mp: farmhand holding a half in a menu isn't a loss", this.HeldByFarmhand),
            ("mp: farmhand holding a whole pair in a menu isn't a loss", this.PairHeldByFarmhand),
            ("mp: farmhand loses a half", this.FarmhandLoses),
            ("mp: farmhand trashes a held half", this.FarmhandTrashes),
            ("mp: host loses a half, partner in the farmhand's backpack", this.HostLoses),
            ("mp: farmhand recolors, partner on an unsynced map", this.FarmhandRecolors),
            ("mp: host recolors, partner in the farmhand's backpack", this.HostRecolors),
            ("mp: farmhand leaves with a half while another check is pending", this.FarmhandLeaves), // must stay last
        };

        private IEnumerable<int> Join()
        {
            foreach (int wait in ModEntry.Until(() => Game1.otherFarmers.Count > 0, 18000, "the farmhand"))
                yield return wait;
            yield return 300;
            foreach (int wait in this.farmhand.Do("ready")) yield return wait;
            foreach (int wait in this.farmhand.Do("warp", "FarmHouse", 5, 8)) yield return wait;
            yield return 180;
            foreach (int wait in this.farmhand.Do("ready")) yield return wait;
            AssertEqual("FarmHouse", this.farmhand.Value, "farmhand location");
        }

        private IEnumerable<int> Prepare()
        {
            foreach (int wait in this.farmhand.Do("reset")) yield return wait;
            Town().objects.Remove(TownTile);
            FarmHouse house = Utility.getHomeOfFarmer(Game1.player);
            foreach (Vector2 tile in house.objects.Keys.ToArray())
                house.objects.Remove(tile);
            Reset();
            yield return NetSettle;
            Game1.hudMessages.Clear();
        }

        // Town isn't synced to a farmhand who's elsewhere; the farmhouse is where the farmhand stands
        private static readonly Vector2 TownTile = new(29, 60);
        private static readonly Vector2 HouseTile = new(7, 7);

        private static GameLocation Town() => Game1.getLocationFromName("Town");

        private static Chest PlaceHalf(GameLocation location, Vector2 tile, Item pair)
        {
            location.objects.Remove(tile);
            ((SObject)pair.getOne()).placementAction(location, (int)tile.X * 64, (int)tile.Y * 64, Game1.player);
            return ChestAt(location, tile);
        }

        /// <summary>One half with content in Town, the other in the farmhand's backpack.</summary>
        private IEnumerable<int> SplitPair(SObject pair)
        {
            PlaceHalf(Town(), TownTile, pair).addItem(ItemRegistry.Create("(O)390", 7));
            foreach (int wait in this.farmhand.Do("give", PairId(pair)!)) yield return wait;
            yield return NetSettle;
            AssertIntact(PairId(pair)!, "after setup");
        }

        private static void AssertIntact(string pairId, string when)
        {
            AssertEqual(2, CountHalves(pairId), $"halves {when}");
            Assert(ContentExists(pairId), $"content lost {when}");
        }

        private static void AssertGone(string pairId)
        {
            AssertEqual(0, CountHalves(pairId), "remaining halves");
            Assert(!ContentExists(pairId), "shared content still exists");
        }

        private IEnumerable<int> PartnerUnsynced()
        {
            foreach (int wait in this.Prepare()) yield return wait;
            SObject pair = Craft();
            foreach (int wait in this.SplitPair(pair)) yield return wait;
            foreach (int wait in this.farmhand.Do("place", HouseTile.X, HouseTile.Y)) yield return wait;
            AssertEqual("True", this.farmhand.Value, "placed");
            yield return NetSettle;
            AssertIntact(PairId(pair)!, "after the farmhand placed theirs");
        }

        private IEnumerable<int> KickNearFarmhand()
        {
            foreach (int wait in this.Prepare()) yield return wait;
            SObject pair = Craft();
            PlaceHalf(Town(), TownTile, pair);
            Chest near = PlaceHalf(Utility.getHomeOfFarmer(Game1.player), HouseTile, pair);
            near.addItem(ItemRegistry.Create("(O)390", 7));
            yield return NetSettle;
            Assert(near.TryMoveToSafePosition(), "the chest can't move");
            Assert(near.TileLocation != HouseTile, "the chest didn't move");
            yield return NetSettle;
            AssertIntact(PairId(pair)!, "after the kick");
        }

        private IEnumerable<int> HeldByFarmhand()
        {
            foreach (int wait in this.Prepare()) yield return wait;
            SObject pair = Craft();
            string pairId = PairId(pair)!;
            foreach (int wait in this.SplitPair(pair)) yield return wait;
            foreach (int wait in this.farmhand.Do("hold")) yield return wait;
            yield return NetSettle;
            Assert(ContentExists(pairId), "content lost while the farmhand held a half");

            // make the host recheck the pair on its own account too, by carrying its half around
            SObject half = Town().objects[TownTile];
            Town().objects.Remove(TownTile);
            Give(half);
            yield return NetSettle;
            Assert(Game1.player.Items[0] == half, "the host's half vanished while the farmhand held the other");
            Assert(ContentExists(pairId), "content lost after the host moved their half");
            foreach (int wait in this.farmhand.Do("put-back")) yield return wait;
            yield return NetSettle;
            AssertIntact(pairId, "at the end");
        }

        private IEnumerable<int> PairHeldByFarmhand()
        {
            foreach (int wait in this.Prepare()) yield return wait;
            string pairId = PairId(Craft())!;
            foreach (int wait in this.farmhand.Do("give", pairId, 2)) yield return wait;
            yield return NetSettle;
            foreach (int wait in this.farmhand.Do("hold")) yield return wait;
            yield return NetSettle;
            foreach (int wait in this.farmhand.Do("put-back")) yield return wait;
            yield return NetSettle;
            AssertEqual(2, CountHalves(pairId), "halves at the end");
        }

        private IEnumerable<int> FarmhandLoses()
        {
            foreach (int wait in this.Prepare()) yield return wait;
            SObject pair = Craft();
            foreach (int wait in this.SplitPair(pair)) yield return wait;
            foreach (int wait in this.farmhand.Do("lose")) yield return wait;
            yield return NetSettle;
            AssertGone(PairId(pair)!);
            Assert(Game1.hudMessages.Count > 0, "no HUD message for the host");
            foreach (int wait in this.farmhand.Do("hud")) yield return wait;
            Assert(this.farmhand.Value != "0", "no HUD message for the farmhand");
        }

        private IEnumerable<int> FarmhandTrashes()
        {
            foreach (int wait in this.Prepare()) yield return wait;
            SObject pair = Craft();
            foreach (int wait in this.SplitPair(pair)) yield return wait;
            foreach (int wait in this.farmhand.Do("hold")) yield return wait;
            yield return NetSettle;
            Assert(ContentExists(PairId(pair)!), "content lost while merely held");
            foreach (int wait in this.farmhand.Do("trash-held")) yield return wait;
            yield return NetSettle;
            AssertGone(PairId(pair)!);
        }

        private IEnumerable<int> HostLoses()
        {
            foreach (int wait in this.Prepare()) yield return wait;
            SObject pair = Craft();
            Give(pair.getOne());
            foreach (int wait in this.farmhand.Do("give", PairId(pair)!)) yield return wait;
            yield return NetSettle;
            LoseFromBackpack(Game1.player.Items[0]);
            yield return NetSettle;
            AssertGone(PairId(pair)!);
            foreach (int wait in this.farmhand.Do("has-item")) yield return wait;
            AssertEqual("False", this.farmhand.Value, "farmhand still has their half");
        }

        private IEnumerable<int> FarmhandRecolors()
        {
            foreach (int wait in this.Prepare()) yield return wait;
            SObject pair = Craft();
            Chest town = PlaceHalf(Town(), TownTile, pair);
            PlaceHalf(Utility.getHomeOfFarmer(Game1.player), HouseTile, pair);
            yield return NetSettle;
            Color color = new Color(1, 2, 250);
            foreach (int wait in this.farmhand.Do("recolor", HouseTile.X, HouseTile.Y, color.PackedValue)) yield return wait;
            yield return NetSettle;
            AssertEqual(color, town.playerChoiceColor.Value, "color of the partner in Town");
        }

        private IEnumerable<int> FarmhandLeaves()
        {
            foreach (int wait in this.Prepare()) yield return wait;
            SObject kept = Craft(), lost = Craft();
            foreach (int wait in this.SplitPair(kept)) yield return wait;
            Give(lost.getOne(), 0);
            Give(lost.getOne(), 1);
            yield return NetSettle;
            foreach (int wait in this.farmhand.Do("leave")) yield return wait;
            for (int i = 0; i < 3600 && Game1.getOnlineFarmers().Count > 1; i++)
            {
                // keep the check pending until the farmhand is gone
                if (i == 0 || i % 60 == 0)
                {
                    Game1.player.Items[0] ??= lost.getOne();
                    yield return 2;
                    LoseFromBackpack(Game1.player.Items[0]);
                }
                yield return 1;
            }
            AssertEqual(1, Game1.getOnlineFarmers().Count, "online players");
            yield return NetSettle;
            AssertIntact(PairId(kept)!, "after the farmhand left");
            AssertGone(PairId(lost)!);
        }

        private IEnumerable<int> HostRecolors()
        {
            foreach (int wait in this.Prepare()) yield return wait;
            SObject pair = Craft();
            foreach (int wait in this.SplitPair(pair)) yield return wait;
            Color color = new Color(1, 2, 250);
            ChestAt(Town(), TownTile).playerChoiceColor.Value = color;
            yield return NetSettle;
            foreach (int wait in this.farmhand.Do("backpack-color")) yield return wait;
            AssertEqual(color.PackedValue.ToString(), this.farmhand.Value, "color stored on the farmhand's half");
        }
    }
}
