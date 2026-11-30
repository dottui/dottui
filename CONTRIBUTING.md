# Contributing to dotTUI

Thanks for looking. dotTUI is pre-release, so the API can still move. If you plan
anything bigger than a bug fix, open an issue first. It saves both of us a rejected pull request.

By taking part you agree to the [Code of Conduct](CODE_OF_CONDUCT.md).

## Licensing of contributions

dotTUI is MIT licensed (see [LICENSE](LICENSE)). By opening a pull request you confirm that:

1. You wrote the change, or have the right to submit it.
2. You license it to the project under the MIT licence.

Sign off each commit (`git commit -s`) to record this. The `Signed-off-by` line that adds is your
statement that both points hold for that commit, as in the
[Developer Certificate of Origin](https://developercertificate.org/). A check on every pull request
from a fork fails while any of its commits lacks one (`.github/workflows/sign-off.yml`).

## Setup

You need the .NET SDK pinned in `global.json` and [mise](https://mise.jdx.dev/).

```sh
mise run restore
mise run build
mise run test
```

Prefer mise tasks over raw `dotnet` commands. Tests run on `Microsoft.Testing.Platform`, which
wants `dotnet test --project <csproj>`, not `dotnet test <csproj>`. The mise tasks already do this.

## Before you send a change

1. `mise run format` passes.
2. `mise run test` passes.
3. `mise run coverage` passes. CI fails if coverage drops below `eng/coverage-baseline.json`.
   If you raise coverage, raise the baseline in the same change.
4. Docs and samples that mention the behaviour you changed are updated.

## Code rules

- Warnings are errors. Nullable is on. Public members need XML doc comments.
- New source files start with `// SPDX-License-Identifier: MIT`.
- No third-party runtime packages in `src/`. The BCL, source-generated interop and checked-in data only.
- `CellBuffer`, `Frame`, `FrameLayerContext` and clip-scope spans are borrowed. Never store them
  in fields, capture them in lambdas, return them or touch them after the callback returns.
- Every package must stay AOT-compatible. Don't add reflection-based APIs.

## Tests

Tests are permanent regressions, tied to rows in `eng/acceptance-manifest.json`. Check the
manifest before loosening or deleting one. Reproduce a bug in a failing test
first, then fix it.

Some integration tests (`TestCategory=native-pty`) only run properly in a real Linux PTY. The
FFmpeg tests need `ffmpeg`, which mise installs. Where it can't (linux-musl, win-arm64), set
`MISE_DISABLE_TOOLS=ffmpeg` and those tests report `unprovisioned`.

`DotTui.Verify` must report `passed`, `failed` or `unprovisioned` from real evidence. Don't change
it to make a gate pass.

## Commits and pull requests

- [Conventional Commits](https://www.conventionalcommits.org/), one logical change per commit.
- Keep pull requests small and say what you ran to check them.
- Describe the behaviour change, not just the diff.

## Security

Don't file vulnerabilities as public issues. See [SECURITY.md](SECURITY.md).
