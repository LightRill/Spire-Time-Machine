#!/usr/bin/env python3
"""
Compare two decompiled Slay the Spire 2 versions (C# Models + zhs/eng localization).
Usage: python diff-versions.py <old_dir> <new_dir> [--filter <substring>] [--full <ClassName>]
"""
import argparse
import difflib
import json
import os
import sys

MODEL_DIRS = [
    ("Card", "MegaCrit.Sts2.Core.Models.Cards"),
    ("Monster", "MegaCrit.Sts2.Core.Models.Monsters"),
    ("Relic", "MegaCrit.Sts2.Core.Models.Relics"),
    ("Event", "MegaCrit.Sts2.Core.Models.Events"),
    ("Power", "MegaCrit.Sts2.Core.Models.Powers"),
    ("Potion", "MegaCrit.Sts2.Core.Models.Potions"),
    ("Enchantment", "MegaCrit.Sts2.Core.Models.Enchantments"),
]


def read_text(path: str) -> list[str]:
    with open(path, "r", encoding="utf-8", errors="replace") as f:
        return f.read().splitlines()


def list_cs_files(base_decompiled: str, subdir: str) -> dict[str, str]:
    folder = os.path.join(base_decompiled, subdir)
    if not os.path.isdir(folder):
        folder = os.path.join(base_decompiled, *subdir.split("."))
    if not os.path.isdir(folder):
        return {}
    result = {}
    for name in os.listdir(folder):
        if name.endswith(".cs"):
            result[name[:-3]] = os.path.join(folder, name)
    return result


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("old_decompiled")
    parser.add_argument("new_decompiled")
    parser.add_argument("--old-loc", default="")
    parser.add_argument("--new-loc", default="")
    parser.add_argument("--filter", default="", help="Substring filter on class name or kind")
    parser.add_argument("--full", default="", help="Print unified diff for matching class name(s)")
    parser.add_argument("--json-out", default="", help="Optional JSON summary output path")
    args = parser.parse_args()

    summary = {"added": [], "removed": [], "changed": []}

    for kind, subdir in MODEL_DIRS:
        old_files = list_cs_files(args.old_decompiled, subdir)
        new_files = list_cs_files(args.new_decompiled, subdir)
        all_names = sorted(set(old_files) | set(new_files))

        for cls in all_names:
            if args.filter and args.filter.lower() not in f"{kind}.{cls}".lower():
                continue

            if cls not in old_files:
                summary["added"].append({"kind": kind, "class": cls})
                continue
            if cls not in new_files:
                summary["removed"].append({"kind": kind, "class": cls})
                continue

            old_lines = read_text(old_files[cls])
            new_lines = read_text(new_files[cls])
            if old_lines != new_lines:
                diff = list(
                    difflib.unified_diff(
                        old_lines,
                        new_lines,
                        fromfile=f"old/{kind}/{cls}.cs",
                        tofile=f"new/{kind}/{cls}.cs",
                        n=2,
                        lineterm="",
                    )
                )
                delta_lines = sum(1 for l in diff if (l.startswith("+") or l.startswith("-")) and not l.startswith("+++") and not l.startswith("---"))
                summary["changed"].append({"kind": kind, "class": cls, "deltaLines": delta_lines})

                if args.full and args.full.lower() in cls.lower():
                    print("\n".join(diff))
                    print("=" * 72)

    if args.json_out:
        with open(args.json_out, "w", encoding="utf-8") as f:
            json.dump(summary, f, ensure_ascii=False, indent=2)

    if not args.full:
        print(f"ADDED   : {len(summary['added'])}")
        print(f"REMOVED : {len(summary['removed'])}")
        print(f"CHANGED : {len(summary['changed'])}")
        by_kind: dict[str, list[dict]] = {}
        for item in summary["changed"]:
            by_kind.setdefault(item["kind"], []).append(item)
        for kind, items in by_kind.items():
            print(f"\n--- CHANGED {kind} ({len(items)}) ---")
            for it in items:
                print(f"  {it['class']} ({it['deltaLines']} lines)")

        if summary["removed"]:
            print(f"\n--- REMOVED ({len(summary['removed'])}) ---")
            for it in summary["removed"]:
                print(f"  [{it['kind']}] {it['class']}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
