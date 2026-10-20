#!/usr/bin/env python3
"""Enforce one C# type per matching file, including records, enums and test helpers."""

import os
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parent.parent
DECLARATION = re.compile(
    r"^\s*(?:(?:public|internal|private|protected|static|abstract|sealed|partial|readonly|ref|file)\s+)*"
    r"(?:class|interface|enum|struct|record(?:\s+(?:class|struct))?)\s+(\w+)",
    re.MULTILINE,
)

errors = []
checked = 0
for area in ("src", "tests"):
    for directory, folders, files in os.walk(ROOT / area):
        folders[:] = [name for name in folders if name not in ("bin", "obj", "node_modules")]
        for name in files:
            if not name.endswith(".cs"):
                continue
            path = Path(directory) / name
            declarations = DECLARATION.findall(path.read_text())
            checked += 1
            if not declarations and name == "Program.cs":
                continue  # The web host uses top-level statements.
            if len(declarations) != 1 or declarations[0] != path.stem:
                errors.append(f"{path.relative_to(ROOT)}: expected one type named {path.stem}; found {declarations}")

if errors:
    print("\n".join(errors), file=sys.stderr)
    sys.exit(1)
print(f"File organization passed for {checked} C# files.")
