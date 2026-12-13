# Changelog

All notable changes to nugetscope are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [0.5.0] - 2026-12-13

### Added

- Scrollbars appear in package tables, details, and long-content pickers and dialogs when their content overflows.
- Vulnerability scans now include vulnerable transitive packages even when transitive packages are hidden in the dashboard.
- Vulnerable transitive package details show dependency paths and their direct package's details list vulnerable transitive dependencies.
- Vulnerable transitive packages can be pinned with a reviewed direct reference when no newer parent package is available; updating a newer parent is offered first.

## [0.4.0] - 2026-12-07

### Changed

- Bulk update now shows one target table for all selected packages instead of asking for a version one package at a time.

### Added

- Bulk update policies: patch, minor (the default) or latest stable, with a prerelease toggle. Press `Enter` on a row to pick a version for one package.

## [0.3.0] - 2026-11-29

### Added

- Bulk update multiple packages with one combined preview and confirmation.
- Publish tagged releases to GitHub Packages as well as nuget.org.
- Set a minimum vulnerability severity for CI checks with `--fail-on vulnerable:<severity>`.

## [0.2.0] - 2026-11-25

### Changed

- License changed from GPL-3.0 to MIT. Version 0.1.0 stays under GPL-3.0.

### Added

- CI workflow that builds and tests on Linux, macOS and Windows.
- Each published version gets a GitHub Release, with notes taken from this changelog.
- NuGet, CI and license badges in the README.

## [0.1.0] - 2026-11-25

First release.

- Solution-wide dashboard for `.sln` / `.slnx`: outdated, vulnerable, deprecated, mismatched and possibly unused packages.
- Updates from the dashboard, CPM-aware, with a preview of the files that will change.
- Headless CI mode with JSON / text reports and meaningful exit codes.

[0.5.0]: https://github.com/Erencrypt/nugetscope/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/Erencrypt/nugetscope/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/Erencrypt/nugetscope/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/Erencrypt/nugetscope/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/Erencrypt/nugetscope/releases/tag/v0.1.0
