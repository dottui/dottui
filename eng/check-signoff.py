#!/usr/bin/env python3
"""Checks that every commit in a pull request is signed off.

Usage: python3 eng/check-signoff.py <repository> <base commit> <head commit>

CONTRIBUTING.md says what a sign-off means here: the contributor may submit the change and licenses it under
the MIT licence. This reads commit messages only and runs nothing from the commits it reads.

Every commit in base..head, merges left out, must have a line of its own of the form
"Signed-off-by: Name <address>". Exits 1 when one does not, and when the range holds no commits, so a wrong
base cannot pass.
"""
import re
import subprocess
import sys

SIGN_OFF = re.compile(r"^Signed-off-by: \S.* <[^<>\s]+@[^<>\s]+>$", re.MULTILINE)


def main() -> int:
    if len(sys.argv) != 4:
        print(__doc__)
        return 2
    repository, base, head = sys.argv[1:]
    log = subprocess.run(["git", "-C", repository, "log", "--no-merges", "--format=%H%x00%s%x00%B%x01", f"{base}..{head}"],
                         capture_output=True, text=True)
    if log.returncode != 0:
        print(f"git log failed for {base}..{head}: {log.stderr.strip()}")
        return 2
    commits = [entry.strip("\n").split("\x00", 2) for entry in log.stdout.split("\x01") if entry.strip()]
    unsigned = [(sha, subject) for sha, subject, body in commits if not SIGN_OFF.search(body)]
    for sha, subject in unsigned:
        print(f"{sha[:12]} has no Signed-off-by line: {subject}")
    print(f"{len(commits)} commit(s) checked, {len(unsigned)} without a sign-off")
    if unsigned:
        print("Sign off with `git commit -s`. CONTRIBUTING.md, \"Licensing of contributions\", says what it means.")
    return 1 if unsigned or not commits else 0


if __name__ == "__main__":
    sys.exit(main())
