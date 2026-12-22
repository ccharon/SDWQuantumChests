# Modder Guide checklist

The rules from the [Modder Guide](https://stardewvalleywiki.com/Modding:Modder_Guide) that apply to this mod, summarized for QA. The full pages are in `SdwWikiDump/`, which isn't part of the repository. Look there if a rule here isn't precise enough.

| Page | Last edited |
|---|---|
| Get Started | 12 May 2025 |
| Game Fundamentals | 31 May 2025 |
| Test and Troubleshoot | 2 January 2026 |
| Common data field types | 3 January 2026 |
| APIs/Manifest | 7 January 2026 |
| APIs/Multiplayer | 7 January 2026 |
| APIs/Translation | 7 January 2026 |
| APIs/Events | 7 January 2026 |
| APIs/Mod structure | 7 January 2026 |
| APIs/Data | 7 January 2026 |
| APIs/Logging | 7 January 2026 |
| APIs/Reflection | 7 January 2026 |
| APIs/Update checks | 7 January 2026 |
| APIs/Harmony | 9 January 2026 |
| APIs/Utilities | 9 January 2026 |
| APIs/Console | 9 January 2026 |
| Release | 20 February 2026 |
| APIs/Content | 21 May 2026 |
| APIs/Integrations | 2 August 2026 |

## Harmony

- Harmony is a last resort. Use SMAPI's events and APIs where they can do the job.
- Set `EnableHarmony` in the `.csproj`, so that the Harmony version bundled with SMAPI is used.
- Create the instance with the mod's unique ID.
- Register patches with the code API (`harmony.Patch`). Annotations and `PatchAll` can't be rewritten by SMAPI for compatibility.
- Prefer postfixes. Avoid transpilers.
- Patch methods must be static.
- Handle errors inside each patch, log them, and fall back to the original code.
- Small methods can be inlined by the JIT, which silently disables a patch on them. This differs between platforms, and macOS inlines more than Windows.

## Manifest

- Required: `Name`, `Author`, `Version`, `Description` (one or two sentences), `UniqueID`, `EntryDll`.
- `Version` is semantic and increases with every release. `%ProjectVersion%` takes it from the `.csproj`.
- `UniqueID` is `<author>.<mod>` without spaces or special characters, and never changes after publication.
- `MinimumApiVersion` and `MinimumGameVersion` give players a clear message if their version is too old. Both are optional.
- `UpdateKeys` enables update alerts.
- `Dependencies` lists other mods, with `IsRequired: false` for optional ones.

## Events

- Handlers run synchronously, and `UpdateTicked` runs about 60 times per second. Cache expensive work there.
- An event describes a snapshot. Another mod may have changed the state since, so read the current state if it matters.
- Player events are only raised for the current player at the moment. That may change, so check `e.IsLocalPlayer` if only that player is meant.
- `SaveLoaded` is raised right before `DayStarted`, also when joining a multiplayer world. `Context.IsWorldReady` is true by then.
- `ObjectListChanged` doesn't cover debris or furniture, and isn't raised for objects already present when a location is added.
- `LocaleChanged` can be raised during startup for players who don't use English.
- In `AssetRequested`, use `Edit` to change an existing asset. `LoadFrom` conflicts with other mods that load the same asset.

## Content

- `AssetRequested` can be raised several times per asset. Edits are applied later, in the order they were registered.
- Invalidating an asset is expensive. For languages other than English, a localized version can be cached separately.
- Don't load assets repeatedly in draw code.

## Entry, logging and commands

- Game fields aren't reliably available in `Entry`. APIs of other mods are available from `GameLaunched` on.
- Log levels: `Trace` for developers, `Debug` for troubleshooting, `Info` for players (sparingly), `Warn` for potential problems (rarely), `Error` if something went wrong. Leave `Alert` to SMAPI.
- `LogOnce` logs a message once per game launch.
- A console command's description explains what it does and its arguments, with a `Usage:` line.
- Keep the object returned by SMAPI's reflection API if the member is used often.

## Multiplayer and split-screen

- Farmhands only receive their current location, the farm, the farmhouse and the farm buildings.
- `SendMessage` reaches all mods and players by default. Limit it with `modIDs` and `playerIDs`.
- A farmhand's `Game1.locations` also contains locations that aren't synced. Their content is wrong, and changes to them are lost. `Game1.currentLocation` can be null while a farmhand changes locations.
- Message classes with custom constructors also need a default constructor.
- When receiving, check both `FromModID` and `Type`.
- `GetConnectedPlayers` includes players the game hasn't approved yet. Other players may lack SMAPI or the mod.
- In split-screen, every event is raised once per screen. State that differs per player belongs in a `readonly PerScreen<T>` field.

## Translations

- `i18n/default.json` is the fallback, with one file per language: `de`, `es`, `fr`, `hu`, `it`, `ja`, `ko`, `pt`, `ru`, `tr`, `zh`.
- Files are UTF-8 and flat. Keys may contain letters, digits, `_`, `-` and `.`. Token names contain only letters.
- `reload_i18n` in the SMAPI console reloads them. Text cached by the mod isn't updated.

## IDs and mod data

- IDs are `<mod ID>_<name>`, using only letters, digits, `_` and `.`.
- In C#, build them from `ModManifest.UniqueID`.
- `modData` keys are `<mod ID>/<name>`. The data is synced and saved.
- A split stack copies `modData`. A merged stack keeps the target's `modData`, and different `modData` doesn't prevent merging.

## Cross-platform

- Target .NET 6.
- Build paths with `Path.Combine` and `helper.DirectoryPath`. Never use the assembly's location.
- Compare asset names with `IsEquivalentTo` or `PathUtilities.NormalizeAssetName`, never as file paths.
- Test complex mods on Windows and on Linux or macOS.
- Use the public property instead of a net field, or `.Value` if there is none.

## Release

1. Increase the version and rebuild. The `.zip` is created in `bin/<configuration>/net6.0`.
2. Check that the `.zip` contains everything it should, and nothing else.
3. For update alerts, SMAPI takes the highest version among the Nexus page and its main and optional files.
4. On Nexus, the "File version" must match the manifest, or players get wrong update alerts. Tick "this is the latest version".
5. The mod page explains what the mod does, how to install and use it, the supported game version and multiplayer support with its limits. It links the release notes and the source code.

## Deliberate deviations

- `ModConstants.ModId` is a constant instead of `ModManifest.UniqueID`, because item IDs are needed as constants. It must match `manifest.json`.
- A pair's global inventory is named by its bare GUID, without the mod ID. Changing that would disconnect existing saves from their contents.
- If a patch for placing or picking up fails, it cancels the action instead of falling back to vanilla's code, which would drop the pair ID.
- The capacity and blocking patches have no error handling, because they only compare values.
- The `PairColor` message has no default constructor. Json.NET fills it through its only constructor, which the multiplayer tests cover.
- Several patches are prefixes, because vanilla's own code would do the wrong thing for our chests (see `ARCHITECTURE.md`).
