#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
"""Decide which CI areas a pull request touches, to save Actions minutes.

Reads changed file paths, one per line, on stdin. Writes `managed=true|false` and
`docs=true|false` lines to $GITHUB_OUTPUT (or stdout when it is unset).

Fails open: an empty list, or any path not covered by a skip rule, runs the job.
"""
import fnmatch
import os
import sys

# Paths that cannot change the managed build, tests, packages or acceptance evidence.
# README.md, LICENSE and the notices are packed into every package, so they are not here.
MANAGED_SKIP = [
    "docs/*",
    "CONTRIBUTING.md",
    "SECURITY.md",
    "CHANGELOG.md",
    ".github/workflows/docs.yml",
]

# Inputs of `mise run docs:build`: the mdBook guide, the DocFX API reference (built from src/
# and its XML doc comments), and the toolchain and build settings both depend on.
DOCS_INPUTS = [
    "docs/*",
    "src/*",
    "eng/*",
    "Directory.Build.props",
    "Directory.Packages.props",
    "global.json",
    "mise.toml",
    ".config/*",
    ".github/workflows/docs.yml",
    ".github/scripts/ci_changes.py",
]


def matches(path: str, patterns: list[str]) -> bool:
    return any(fnmatch.fnmatchcase(path, p) for p in patterns)


def main() -> int:
    files = [line.strip() for line in sys.stdin if line.strip()]
    managed = not files or not all(matches(f, MANAGED_SKIP) for f in files)
    docs = not files or any(matches(f, DOCS_INPUTS) for f in files)
    lines = [f"managed={str(managed).lower()}", f"docs={str(docs).lower()}"]
    out = os.environ.get("GITHUB_OUTPUT")
    if out:
        with open(out, "a", encoding="utf-8") as fh:
            fh.write("\n".join(lines) + "\n")
    print(f"{len(files)} changed file(s): " + ", ".join(lines))
    return 0


if __name__ == "__main__":
    sys.exit(main())
