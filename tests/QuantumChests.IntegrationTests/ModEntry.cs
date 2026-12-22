using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Network;

namespace QuantumChests.IntegrationTests
{
    /// <summary>
    /// Drives the real game without a human: creates a farm (or joins one over localhost), runs every test as a
    /// coroutine whose yielded numbers are ticks to wait, writes the results to a file, and quits the game.
    /// Configured through environment variables set by <c>tests/run.sh</c>.
    /// </summary>
    internal sealed class ModEntry : Mod
    {
        private readonly string role = Environment.GetEnvironmentVariable("QC_TEST_ROLE") ?? "";
        private readonly string resultPath = Environment.GetEnvironmentVariable("QC_TEST_RESULTS") ?? "";
        private readonly string filter = Environment.GetEnvironmentVariable("QC_TEST_FILTER") ?? "";

        private readonly List<string> results = new();
        
        /// <summary>The running coroutine per split-screen player, by screen ID. Only the split role has more than one.</summary>
        private readonly Dictionary<int, Routine> routines = new();

        private sealed class Routine
        {
            public Routine(IEnumerable<int> steps) => this.Steps = steps.GetEnumerator();

            public readonly IEnumerator<int> Steps;
            public int WaitTicks;
        }

        /// <summary>The start of a role which breaks a part of the mod, followed by the class to break.</summary>
        private const string BrokenRole = "broken-";

        public ModEntry()
        {
            // SMAPI creates every mod before it starts the first one, so this is early enough to break a patcher
            if (this.role.StartsWith(BrokenRole))
                BrokenPatchTests.Break(this.role[BrokenRole.Length..]);
        }

        public override void Entry(IModHelper helper)
        {
            if (this.role is not ("single" or "host" or "farmhand" or "split" or "save") && !this.role.StartsWith(BrokenRole))
            {
                this.Monitor.Log("Not started by tests/run.sh, so no tests will run.", LogLevel.Warn);
                return;
            }

            helper.Events.GameLoop.GameLaunched += (_, _) => this.routines[0] = new Routine(this.Main());
            helper.Events.GameLoop.UpdateTicked += (_, _) => this.Advance();
        }

        private void Advance()
        {
            if (!this.routines.TryGetValue(Context.ScreenId, out Routine? routine) || routine.WaitTicks-- > 0)
                return;

            try
            {
                if (routine.Steps.MoveNext())
                    routine.WaitTicks = routine.Steps.Current;
                else
                    this.routines.Remove(Context.ScreenId);
            }
            catch (Exception ex)
            {
                this.Report("FAIL", $"{this.role}: harness", ex.ToString());
                this.routines.Clear();
                this.Finish();
            }
        }

        private IEnumerable<int> Main()
        {
            for (int i = 0; i < 1200 && Game1.activeClickableMenu is not TitleMenu; i++)
                yield return 1;
            yield return 30;

            Game1.options.pauseWhenOutOfFocus = false;

            if (this.role == "farmhand")
            {
                var farmhand = new FarmhandSide(this.Helper);
                foreach (int wait in farmhand.Join())
                    yield return wait;
                foreach (int wait in farmhand.Serve())
                    yield return wait;
                this.Finish();
                yield break;
            }

            if (this.role == "save")
            {
                foreach (int wait in this.RunAll(new SaveTests(Environment.GetEnvironmentVariable("QC_TEST_SAVE")!).All))
                    yield return wait;
                this.Finish();
                yield break;
            }

            foreach (int wait in StartNewFarm(multiplayer: this.role is "host" or "split"))
                yield return wait;

            if (this.role == "split")
            {
                this.routines[1] = new Routine(SecondScreen(new FarmhandSide(this.Helper)));
                GameRunner.instance.AddGameInstance(PlayerIndex.Two);
            }

            (string name, Func<IEnumerable<int>> run)[] tests = this.role is "host" or "split"
                ? new MultiplayerTests(this.Helper).All
                : this.role.StartsWith(BrokenRole)
                    ? new[] { BrokenPatchTests.Get(this.role[BrokenRole.Length..]) }
                    : new SinglePlayerTests(this.Helper).All;

            foreach (int wait in this.RunAll(tests))
                yield return wait;

            if (this.role is "host" or "split")
                FarmhandLink.Quit(this.Helper);
            yield return 30;
            this.Finish();
        }

        private IEnumerable<int> RunAll((string name, Func<IEnumerable<int>> run)[] tests)
        {
            foreach ((string name, Func<IEnumerable<int>> run) in tests)
            {
                if (this.filter.Length > 0 && name != MultiplayerTests.JoinTest && !name.Contains(this.filter, StringComparison.OrdinalIgnoreCase))
                    continue;

                this.Monitor.Log($"TEST {name}", LogLevel.Info);
                string? error = null;
                using IEnumerator<int> test = run().GetEnumerator();
                while (true)
                {
                    try
                    {
                        if (!test.MoveNext())
                            break;
                    }
                    catch (Exception ex)
                    {
                        error = ex is TestFailedException ? ex.Message : ex.ToString();
                        break;
                    }
                    yield return test.Current;
                }
                this.Report(error == null ? "PASS" : "FAIL", name, error);
                if (error != null && name == MultiplayerTests.JoinTest)
                    break; // nothing else can work
            }
        }

        private static IEnumerable<int> SecondScreen(FarmhandSide farmhand)
        {
            foreach (int wait in farmhand.JoinSplitScreen())
                yield return wait;
            foreach (int wait in farmhand.Serve())
                yield return wait;
        }

        private void Report(string outcome, string name, string? detail)
        {
            this.Monitor.Log($"{outcome} {name} {detail}", outcome == "PASS" ? LogLevel.Info : LogLevel.Warn);
            this.results.Add($"{outcome}\t{name}\t{detail?.Replace("\r", "").Replace("\n", " | ")}");
        }

        private void Finish()
        {
            // the trailing DONE line tells run.sh that the suite got to its end instead of crashing halfway
            File.WriteAllLines(this.resultPath, this.results.Append("DONE"));
            Game1.quit = true;
            GameRunner.instance.Exit();
        }

        private static IEnumerable<int> StartNewFarm(bool multiplayer)
        {
            Game1.resetPlayer();
            Game1.player.Name = Game1.player.displayName = "Host";
            Game1.player.farmName.Value = "QcTest";
            Game1.player.favoriteThing.Value = "Tests";
            Game1.player.isCustomized.Value = true;
            Game1.player.ConvertClothingOverrideToClothesItems();
            Game1.whichFarm = 0;
            if (multiplayer)
            {
                Game1.startingCabins = 1;
                Game1.multiplayerMode = 2;
            }

            ((TitleMenu)Game1.activeClickableMenu).createdNewCharacter(skipIntro: true);

            foreach (int wait in Until(() => Context.IsPlayerFree, 3600, "the new farm to load"))
                yield return wait;

            Game1.options.pauseWhenOutOfFocus = false;
            yield return 60;
        }

        /// <summary>Wait until a condition is met, or fail.</summary>
        public static IEnumerable<int> Until(Func<bool> condition, int maxTicks, string what)
        {
            for (int i = 0; i < maxTicks; i++)
            {
                if (condition())
                    yield break;
                yield return 1;
            }
            throw new TestFailedException($"Timed out waiting for {what} (menu: {Game1.activeClickableMenu}, event: {Game1.CurrentEvent?.id}, location: {Game1.currentLocation?.NameOrUniqueName}).");
        }
    }

    internal sealed class TestFailedException : Exception
    {
        public TestFailedException(string message) : base(message) { }
    }
}
