#!/usr/bin/env python3
"""Add undeclared public members to each package's PublicAPI.Unshipped.txt.

Reads a build log on stdin and appends every symbol the analyser reports as RS0016 ("not part of the
declared public API") to the PublicAPI.Unshipped.txt beside the project that reported it. It never removes
a line: a member that has gone (RS0017) is deleted by hand, so a removal is always a deliberate edit.

    dotnet build DotTui.slnx -c Release -p:TreatWarningsAsErrors=false -clp:NoSummary | python3 eng/public-api-baseline.py

Review the resulting diff: it is the API change the pull request makes.
"""
import collections
import os
import re
import sys

PATTERN = re.compile(
    r"(?:warning|error) RS0016: Symbol '(.*)' is not part of the declared public API"
    r" \(https[^)]*\) \[([^\]]*?)(?:::[^\]]*)?\]\s*$")

found = collections.defaultdict(set)
seen = 0
for line in sys.stdin:
    if "RS0016" not in line:
        continue
    seen += 1
    match = PATTERN.search(line)
    if match is None:
        sys.exit(f"could not parse an RS0016 line, nothing written: {line.strip()}")
    found[os.path.dirname(match.group(2))].add(match.group(1))

for directory, symbols in sorted(found.items()):
    path = os.path.join(directory, "PublicAPI.Unshipped.txt")
    with open(path, encoding="utf-8") as handle:
        lines = handle.read().splitlines()
    header = [line for line in lines if line.startswith("#")] or ["#nullable enable"]
    declared = {line for line in lines if line and not line.startswith("#")}
    added = symbols - declared
    with open(path, "w", encoding="utf-8") as handle:
        handle.write("\n".join(header + sorted(declared | symbols)) + "\n")
    print(f"{len(added)} added, {len(declared | symbols)} declared: {os.path.relpath(path)}")

print(f"{seen} RS0016 lines read, {len(found)} projects")
