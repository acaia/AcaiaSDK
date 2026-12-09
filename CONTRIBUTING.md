# Contributing to the Acaia SDK

Contributions are welcome through pull requests.

## Building and testing

Each SDK builds and tests with its platform's own tools. The instructions are in the platform's README:

| Platform | Instructions |
| --- | --- |
| iOS and macOS (Swift) | [`apple/README.md`](apple/README.md#tests) |
| Android (Kotlin) | [`android/README.md`](android/README.md#tests) |
| Windows and Linux (C#) | [`dotnet/README.md`](dotnet/README.md#tests) |
| Linux, macOS, and Windows (Python) | [`python/README.md`](python/README.md#tests) |
| Embedded and Linux (C) | [`c/README.md`](c/README.md#tests) |

The unit tests of every SDK read the shared test vectors in [`protocol/vectors`](protocol/vectors/). A change to the vectors must pass on all of them.

On a pull request, CI runs only the jobs of the SDKs that the pull request changes. A change in `protocol/` or in `.github/workflows/` runs the jobs of every SDK, and the repository checks always run. [`scripts/ci-changed-areas.sh`](scripts/ci-changed-areas.sh) holds the rules.

## Scope

The SDK covers four functions: weight, tare, timer, and battery. Changes that add other scale functions are out of scope and will not be merged.

Do not include protocol details that are not part of the published Acaia Open Protocol specification.

## Reporting issues

Report bugs and request features through GitHub Issues. Search the existing issues first.

For a bug report, include:

- The platform and operating system version.
- The SDK version.
- The scale model and its firmware version.
- The steps to reproduce the problem.
- What you expected to happen and what happened instead.

## Pull requests

1. For anything larger than a small fix, open an issue first so the approach can be agreed before you write the code.
2. Fork the repository and create a branch from `main`.
3. Keep each pull request to one change.
4. Add or update tests for any change in behaviour.
5. Update the documentation when the public API changes.
6. In the pull request description, say what you tested. If you tested on hardware, name the scale model and the operating system version.

If a change affects behaviour that exists on more than one platform, say so in the pull request so the other implementations can be kept consistent.

## Commit messages

Commit messages follow [Conventional Commits](https://www.conventionalcommits.org/) and are written in English:

```
<type>: <description>
```

Types: `feat`, `fix`, `refactor`, `docs`, `test`, `chore`, `perf`, `ci`.

## Documentation

All documentation in this repository is written in English.

## Licensing of contributions

The SDK is licensed under the [Apache License, Version 2.0](LICENSE). By submitting a contribution, you agree that it is licensed under the same terms, as described in Section 5 of the license.

Only submit work that you have the right to license this way. Do not change the `LICENSE` or `NOTICE` files.
