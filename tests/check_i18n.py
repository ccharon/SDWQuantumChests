#!/usr/bin/env python3
"""Check that every translation has exactly the keys of default.json and nothing that breaks the game's data format."""
import json
import pathlib
import sys

EXPECTED = {"de", "es", "pt", "ru", "ja", "zh", "it", "fr", "ko", "tr", "hu"}

folder = pathlib.Path(sys.argv[1])
default = json.loads((folder / "default.json").read_text("utf-8"))
errors = [f"{lang}.json is missing" for lang in sorted(EXPECTED) if not (folder / f"{lang}.json").exists()]

for path in sorted(folder.glob("*.json")):
    data = json.loads(path.read_text("utf-8"))
    for key in sorted(default.keys() ^ data.keys()):
        errors.append(f"{path.name}: {'missing' if key in default else 'unknown'} key {key}")
    for key, text in data.items():
        if not text.strip():
            errors.append(f"{path.name}: {key} is empty")
        if key.endswith(".name") and "/" in text:
            errors.append(f"{path.name}: {key} contains '/', which separates fields in Data/CraftingRecipes")

for error in errors:
    print(f"  FAIL  {error}")
if not errors:
    print(f"  ok    i18n ({len(list(folder.glob('*.json')))} files)")
sys.exit(bool(errors))
