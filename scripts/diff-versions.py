#!/usr/bin/env python3
"""
Compare two decompiled Slay the Spire 2 versions (C# Models, Pools, Encounters, and optional zhs/eng localization).
Designed for rapid, zero-guesswork balance auditing when a new official patch drops or an older depot is archived.

Usage:
  python diff-versions.py <old_decompiled> <new_decompiled> \
      [--old-loc <dir>] [--new-loc <dir>] \
      [--filter <substring>] [--full <ClassName>] \
      [--json-out <file.json>] [--markdown-out <file.md>]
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
    ("CardPool", "MegaCrit.Sts2.Core.Models.CardPools"),
    ("RelicPool", "MegaCrit.Sts2.Core.Models.RelicPools"),
    ("Encounter", "MegaCrit.Sts2.Core.Models.Encounters"),
]

LOC_TABLES = ["cards.json", "monsters.json", "relics.json", "events.json", "ancients.json", "powers.json", "enchantments.json"]


def read_text(path: str) -> list[str]:
    with open(path, "r", encoding="utf-8", errors="replace") as f:
        return f.read().splitlines()


def list_cs_files(base_decompiled: str, subdir: str) -> dict[str, str]:
    folder = os.path.join(base_decompiled, subdir)
    if not os.path.isdir(folder):
        # Support nested ilspycmd output (e.g. MegaCrit/sts2/Core/Models/Cards)
        parts = subdir.split(".")
        nested = os.path.join(base_decompiled, *parts)
        if os.path.isdir(nested):
            folder = nested
        elif len(parts) >= 2 and parts[0] == "MegaCrit" and parts[1] == "Sts2":
            alt = os.path.join(base_decompiled, "MegaCrit", "sts2", *parts[2:])
            folder = alt
    if not os.path.isdir(folder):
        return {}
    result = {}
    for name in os.listdir(folder):
        if name.endswith(".cs"):
            result[name[:-3]] = os.path.join(folder, name)
    return result


def diff_localization(old_loc_dir: str, new_loc_dir: str) -> dict:
    loc_diff = {}
    for lang in ("zhs", "eng"):
        lang_entry = {"added": [], "removed": [], "changed": []}
        for table in LOC_TABLES:
            old_path = os.path.join(old_loc_dir, lang, table)
            new_path = os.path.join(new_loc_dir, lang, table)
            if not (os.path.isfile(old_path) and os.path.isfile(new_path)):
                continue
            with open(old_path, "r", encoding="utf-8") as f:
                old_map = json.load(f)
            with open(new_path, "r", encoding="utf-8") as f:
                new_map = json.load(f)
            table_name = table[:-5]
            for k in sorted(set(old_map) | set(new_map)):
                fq = f"{table_name}/{k}"
                if k not in old_map:
                    lang_entry["added"].append(fq)
                elif k not in new_map:
                    lang_entry["removed"].append({"key": fq, "old": old_map[k]})
                elif old_map[k] != new_map[k]:
                    lang_entry["changed"].append({"key": fq, "old": old_map[k], "new": new_map[k]})
        loc_diff[lang] = lang_entry
    return loc_diff


def write_markdown_report(path: str, summary: dict, old_label: str, new_label: str) -> None:
    lines = [
        f"# Version Diff Audit: `{old_label}` -> `{new_label}`",
        "",
        f"- **Added Models**: {len(summary['added'])}",
        f"- **Removed Models**: {len(summary['removed'])}",
        f"- **Changed Models**: {len(summary['changed'])}",
        "",
    ]

    if summary["removed"]:
        lines.append("## Removed Models (M5 Legacy / Rename Candidates)")
        for it in summary["removed"]:
            lines.append(f"- `[{it['kind']}]` `{it['class']}`")
        lines.append("")

    if summary["added"]:
        lines.append("## Added Models")
        by_kind: dict[str, list[str]] = {}
        for it in summary["added"]:
            by_kind.setdefault(it["kind"], []).append(it["class"])
        for kind, names in by_kind.items():
            lines.append(f"- **{kind}** ({len(names)}): " + ", ".join(f"`{n}`" for n in names))
        lines.append("")

    lines.append("## Changed Models")
    by_kind_changed: dict[str, list[dict]] = {}
    for it in summary["changed"]:
        by_kind_changed.setdefault(it["kind"], []).append(it)
    for kind, items in by_kind_changed.items():
        lines.append(f"### {kind} ({len(items)})")
        for it in items:
            lines.append(f"- [ ] `{it['class']}` ({it['deltaLines']} changed lines)")
        lines.append("")

    if "localization" in summary:
        lines.append("## Localization Diff Summary")
        for lang, data in summary["localization"].items():
            lines.append(
                f"- **{lang}**: +{len(data['added'])} added, -{len(data['removed'])} removed, ~{len(data['changed'])} changed"
            )
            if data["removed"]:
                for rem in data["removed"][:25]:
                    lines.append(f"  - removed `{rem['key']}` = `{rem['old']}`")
        lines.append("")

    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(lines))


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("old_decompiled")
    parser.add_argument("new_decompiled")
    parser.add_argument("--old-loc", default="")
    parser.add_argument("--new-loc", default="")
    parser.add_argument("--filter", default="", help="Substring filter on class name or kind")
    parser.add_argument("--full", default="", help="Print unified diff for matching class name(s)")
    parser.add_argument("--json-out", default="", help="Optional JSON summary output path")
    parser.add_argument("--markdown-out", default="", help="Optional Markdown audit checklist output path")
    args = parser.parse_args()

    summary: dict = {"added": [], "removed": [], "changed": []}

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
                delta_lines = sum(
                    1
                    for l in diff
                    if (l.startswith("+") or l.startswith("-"))
                    and not l.startswith("+++")
                    and not l.startswith("---")
                )
                summary["changed"].append({"kind": kind, "class": cls, "deltaLines": delta_lines})

                if args.full and args.full.lower() in cls.lower():
                    print("\n".join(diff))
                    print("=" * 72)

    if args.old_loc and args.new_loc:
        summary["localization"] = diff_localization(args.old_loc, args.new_loc)

    if args.json_out:
        os.makedirs(os.path.dirname(os.path.abspath(args.json_out)), exist_ok=True)
        with open(args.json_out, "w", encoding="utf-8") as f:
            json.dump(summary, f, ensure_ascii=False, indent=2)

    if args.markdown_out:
        write_markdown_report(args.markdown_out, summary, args.old_decompiled, args.new_decompiled)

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

        if "localization" in summary:
            print("\n--- LOCALIZATION ---")
            for lang, data in summary["localization"].items():
                print(
                    f"  {lang}: +{len(data['added'])} added, -{len(data['removed'])} removed, ~{len(data['changed'])} changed"
                )

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
