#!/usr/bin/env python3
"""Checks that every dotTUI NuGet package carries its licence and notice files.

Usage: python3 eng/check-package-contents.py <directory of .nupkg files> [--commit <sha>] [--version <version>]

Every package must hold LICENSE and THIRD-PARTY-NOTICES.md at its root, each the same,
byte for byte, as the file at the root of the repository. DotTui.TextMate must also hold
TEXTMATE-GRAMMAR-LICENSES.md, the same as data/textmate/LICENSES.md. Every package's README.md must be
eng/NUGET-README.md with {{version}} replaced by the package's version, and that template must be Markdown
nuget.org can show: no raw HTML, and every picture a PNG under docs/public/src/images on
raw.githubusercontent.com at the package's tag, which exists in the repository. Exits 1 when a file is missing or
differs, and when the directory holds none of the expected packages, so a wrong path cannot pass.

Each package's nuspec must name the repository and a full commit. With --commit, that commit must be the one
given, so a package can be tied to the tag it was published from. With --version, every package must have
exactly that version.
"""
import pathlib
import re
import sys
import zipfile

PACKAGES = ["DotTui", "DotTui.Graphics", "DotTui.Documents", "DotTui.Audio", "DotTui.Audio.FFmpeg", "DotTui.Web", "DotTui.TextMate", "DotTui.Testing"]
EVERYWHERE = {"LICENSE": "LICENSE", "THIRD-PARTY-NOTICES.md": "THIRD-PARTY-NOTICES.md"}
EXTRA = {"DotTui.TextMate": {"TEXTMATE-GRAMMAR-LICENSES.md": "data/textmate/LICENSES.md"}}
README_TEMPLATE = "eng/NUGET-README.md"
IMAGE_PREFIX = "https://raw.githubusercontent.com/dottui/dottui/v{{version}}/"


def check_readme_template(repo: pathlib.Path) -> list:
    """nuget.org shows raw HTML as text, drops relative pictures and does not show SVG."""
    text = (repo / README_TEMPLATE).read_text(encoding="utf-8")
    # Code blocks may hold anything, so only the prose is checked for tags.
    prose = re.sub(r"```.*?```", "", text, flags=re.DOTALL)
    problems = [f"{README_TEMPLATE}: raw HTML {tag!r}" for tag in re.findall(r"</?[A-Za-z][^>]*>", prose)]
    pictures = re.findall(r"!\[[^\]]*\]\(([^)\s]+)\)", prose)
    if not pictures:
        problems.append(f"{README_TEMPLATE}: no pictures found")
    for url in pictures:
        if not url.startswith(IMAGE_PREFIX) or not url.endswith(".png"):
            problems.append(f"{README_TEMPLATE}: picture {url} is not a PNG under {IMAGE_PREFIX}")
        elif not (repo / url[len(IMAGE_PREFIX):]).is_file():
            problems.append(f"{README_TEMPLATE}: picture {url} has no file in the repository")
    return problems


def main() -> int:
    args = sys.argv[1:]
    expected = {}
    for option in ("--commit", "--version"):
        if option in args:
            at = args.index(option)
            if at + 1 >= len(args):
                print(__doc__)
                return 2
            expected[option] = args[at + 1]
            del args[at:at + 2]
    if len(args) != 1 or "" in expected.values():
        print(__doc__)
        return 2
    directory = pathlib.Path(args[0])
    repo = pathlib.Path(__file__).resolve().parent.parent
    problems = check_readme_template(repo)
    template = (repo / README_TEMPLATE).read_bytes().decode("utf-8")
    for package in PACKAGES:
        # The version starts with a digit, which keeps DotTui.*.nupkg from matching DotTui.Web and the rest.
        found = sorted(directory.glob(f"{package}.[0-9]*.nupkg"))
        if len(found) != 1:
            problems.append(f"{package}: expected one package in {directory}, found {len(found)}")
            continue
        with zipfile.ZipFile(found[0]) as archive:
            names = set(archive.namelist())
            for entry, source in {**EVERYWHERE, **EXTRA.get(package, {})}.items():
                if entry not in names:
                    problems.append(f"{found[0].name}: {entry} is missing")
                elif archive.read(entry) != (repo / source).read_bytes():
                    problems.append(f"{found[0].name}: {entry} differs from {source}")
            nuspec = archive.read(f"{package}.nuspec").decode("utf-8")
            # The element also carries a branch attribute when one is known, so the attributes are read one by one.
            element = re.search(r"<repository\b[^>]*>", nuspec)
            named = element is not None and 'url="https://github.com/dottui/dottui"' in element.group(0)
            repository = re.search(r'\bcommit="([0-9a-f]{40})"', element.group(0)) if named else None
            if repository is None:
                problems.append(f"{found[0].name}: the nuspec does not name the repository and a full commit")
            elif "--commit" in expected and repository.group(1) != expected["--commit"]:
                problems.append(f"{found[0].name}: built from commit {repository.group(1)}, expected {expected['--commit']}")
            version = re.search(r"<version>([^<]+)</version>", nuspec)
            if "README.md" not in names:
                problems.append(f"{found[0].name}: README.md is missing")
            elif version is not None:
                readme = archive.read("README.md").decode("utf-8-sig").replace("\r\n", "\n").rstrip()
                if readme != template.replace("\r\n", "\n").replace("{{version}}", version.group(1)).rstrip():
                    problems.append(f"{found[0].name}: README.md is not {README_TEMPLATE} for version {version.group(1)}")
            if "--version" in expected and (version is None or version.group(1) != expected["--version"]):
                problems.append(f"{found[0].name}: version {version.group(1) if version else 'missing'}, expected {expected['--version']}")
    for problem in problems:
        print(problem)
    print(f"{len(PACKAGES)} packages checked in {directory}, {len(problems)} problem(s)")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
