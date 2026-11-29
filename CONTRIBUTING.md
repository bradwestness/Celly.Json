# Contributing to Celly.Json

Thank you for your interest in contributing to **Celly.Json** (`Celly.Json`, `Celly.Json.AspNetCore`, and `Celly.Json.Query`).

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) (all projects multi-target `net10.0;net11.0`)
- Docker or Podman *(optional — only needed to run the containerized `Celly.Json.Query.IntegrationTests` suite)*

## Repository Principles

Please keep these core invariants in mind when submitting changes:

1. **Zero extra third-party dependencies in `src/`:**
   - `Celly.Json` depends only on `Celly` and the .NET BCL.
   - `Celly.Json.AspNetCore` depends only on `Celly.Json` and `Microsoft.AspNetCore.App`.
   - `Celly.Json.Query` depends only on `Celly.Json` and the .NET BCL (no database drivers or ORM packages in `src/`).
2. **Strict build hygiene:** `TreatWarningsAsErrors`, `AnalysisMode=All`, NativeAOT/trimming analyzers (`IsAotCompatible`, `IsTrimmable`), XML doc comments on all public APIs, and `CentralPackageManagement` (`Directory.Packages.props`) are enabled solution-wide.
3. **90% line coverage floor:** CI enforces at least **90.0%** line coverage on each of `Celly.Json`, `Celly.Json.AspNetCore`, and `Celly.Json.Query`. Add unit tests for new behavior and edge cases.
4. **Minimal allocations & thread safety:** Keep hot paths lazy and allocation-conscious, and ensure shared caches and evaluators remain thread-safe.

## Local Development Workflow

```bash
# Restore and build (Release, net10.0 + net11.0)
dotnet build -c Release

# Run all fast unit tests (excludes Docker integration tests)
dotnet test -c Release --filter "Category!=Integration"

# Verify code formatting (enforced in CI)
dotnet format --verify-no-changes

# Run containerized database integration tests (requires Docker)
dotnet test tests/Celly.Json.Query.IntegrationTests/Celly.Json.Query.IntegrationTests.csproj -c Release -f net10.0

# Run BenchmarkDotNet baselines
dotnet run --project benchmarks/Celly.Json.Benchmarks/Celly.Json.Benchmarks.csproj -c Release -- --job short --filter "*"
```

## Documentation & Changelog

- User-facing documentation lives in [`docs/`](docs/) and automatically syncs to the GitHub Wiki on push to `main`.
- Keep links in [`README.md`](README.md) as **absolute URLs** (`https://github.com/bradwestness/Celly.Json/...`) so they render properly on NuGet.org.
- For notable user-facing changes, add an entry under `## [Unreleased]` in [`CHANGELOG.md`](CHANGELOG.md) following [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## Pull Requests

1. Fork the repository and create a branch from `main`.
2. Make focused, well-tested changes.
3. Run `dotnet format --verify-no-changes`, `dotnet build -c Release`, and `dotnet test -c Release --filter "Category!=Integration"`.
4. Open a pull request describing the motivation, changes, and any benchmark or test results.
