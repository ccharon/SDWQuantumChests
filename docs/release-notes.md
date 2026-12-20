# Release notes

## 0.2.0
Released 20 December 2026 for Stardew Valley 1.6.15 or later.

- Fixed pairs collapsing in multiplayer, with all their contents, when a farmhand handled one chest while its partner was on another map.
- Fixed a pair collapsing when a chest was picked up with the cursor in some menus (e.g. fishing treasure).
- Fixed chests being placeable in the mines and the volcano, where they vanished with the level. This is now refused, like for normal chests.
- Fixed the partner staying behind if it was unplaced, on the ground, or in another player's backpack, or if a chest was trashed from the crafting menu.
- Fixed the partner of a chest that was stored inside a collapsing pair staying behind.
- Fixed a chest left without its partner losing its contents when merely bumped.
- Fixed recolored pairs going back to their original color after picking up both chests.
- Fixed low frame rates while carrying an unplaced chest in a world with many filled chests.
- Fixed unpaired chests (e.g. from an item spawner) not stacking.
- The mod now requires SMAPI 4.1.10 or later.

## 0.1.2
Released 09 July 2026 for Stardew Valley 1.6.

- Improved false-collapse protection: a chest moved into the fridge, a shipping bin, the Lost & Found, a shop's resale stock, another mod's global-inventory storage, or lost on death (recoverable via Marlon) is now correctly recognized as still existing.
- Improved performance when recoloring a chest (the partner lookup no longer scans the whole world).
- Internal improvements: version is now single-sourced from the project file, translations are compile-time checked, and a warning is shown if the i18n folder is missing.

## 0.1.1
Released 05 July 2026 for Stardew Valley 1.6.

- Added the Nexus update key so SMAPI can check for new versions.
- Improved English and Spanish translations (thanks to Hayato2236 on Nexus!).
- Regenerated all other translations based on the improved English text.

## 0.1.0
Released 05 July 2026 for Stardew Valley 1.6. Initial release.

- Quantum Chests and Big Quantum Chests, craftable in entangled pairs that share one inventory anywhere.
- Color-coded pairs with synced recoloring.
- Pair collapse when one half is irrecoverably lost (including via the trash can).
