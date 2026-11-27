#!/usr/bin/env python3
"""
Fast Godot PCK (v2 & v3) extractor for Slay the Spire 2 localization JSONs and patch notes.
Usage: python extract-pck-loc.py <SlayTheSpire2.pck> <output_dir>
"""
import os
import struct
import sys


def extract_pck_text_assets(pck_path: str, out_dir: str) -> int:
    root = os.path.realpath(out_dir)
    count = 0
    with open(pck_path, "rb") as f:
        magic = f.read(4)
        if magic != b"GDPC":
            raise ValueError(f"Not a Godot PCK file: {pck_path} (magic={magic!r})")

        pack_version, ver_major, ver_minor, ver_patch, flags = struct.unpack("<IIIII", f.read(20))
        files_base = struct.unpack("<Q", f.read(8))[0]

        if pack_version not in (2, 3):
            raise ValueError(f"Unsupported PCK version {pack_version}")
        if pack_version == 3:
            dir_offset = struct.unpack("<Q", f.read(8))[0]
            f.seek(dir_offset)
        else:
            # Skip 16 reserved uint32s in v2
            f.seek(64, os.SEEK_CUR)

        file_count = struct.unpack("<I", f.read(4))[0]
        entries = []
        for _ in range(file_count):
            path_len = struct.unpack("<I", f.read(4))[0]
            raw_path = f.read(path_len).rstrip(b"\x00").decode("utf-8", errors="replace")
            offset, size = struct.unpack("<QQ", f.read(16))
            _md5 = f.read(16)
            _entry_flags = struct.unpack("<I", f.read(4))[0]

            norm = raw_path
            if norm.startswith("res://"):
                norm = norm[6:]
            entries.append((norm, offset, size))

        for norm, offset, size in entries:
            is_loc = (
                (norm.startswith("localization/zhs/") or norm.startswith("localization/eng/"))
                and norm.endswith(".json")
            )
            is_patch_note = norm.startswith("patch_notes/") and (norm.endswith(".md") or norm.endswith(".txt") or norm.endswith(".json"))
            if not (is_loc or is_patch_note):
                continue

            parts = norm.split("/")
            if any(part in ("", ".", "..") or "\\" in part or ":" in part for part in parts):
                raise ValueError(f"Invalid resource path: {norm!r}")
            dest = os.path.realpath(os.path.join(root, *parts))
            if dest == root or os.path.commonpath([dest, root]) != root:
                raise ValueError(f"Resource outside output directory: {norm!r}")
            if files_base + offset + size > os.fstat(f.fileno()).st_size:
                raise ValueError(f"Truncated PCK resource: {norm!r}")
            os.makedirs(os.path.dirname(dest), exist_ok=True)
            f.seek(files_base + offset)
            data = f.read(size)
            with open(dest, "wb") as out_f:
                out_f.write(data)
            count += 1

    return count


def main() -> int:
    if len(sys.argv) < 3:
        print("Usage: extract-pck-loc.py <SlayTheSpire2.pck> <output_dir>", file=sys.stderr)
        return 1

    pck_path = sys.argv[1]
    out_dir = sys.argv[2]
    extracted = extract_pck_text_assets(pck_path, out_dir)
    if not extracted:
        raise ValueError("No localization or patch notes found in the PCK")
    print(f"Extracted {extracted} localization/patch_note files from {pck_path} -> {out_dir}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
