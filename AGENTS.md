# AGENTS.md — Celly.Json

Guidance for AI agents and contributors working in this repository.

## Project Overview

`Celly.Json` is a high-performance, minimal-allocation `System.Text.Json` adapter, JSON Schema static type checker, and result serializer for [Celly](https://github.com/bsidio/celly) (Google Common Expression Language for .NET), with companion packages for ASP.NET Core (`Celly.Json.AspNetCore`) and database query translation (`Celly.Json.Query`).

## Repository Layout

- `src/Celly.Json/` — Core library (`Celly.Json` NuGet package). Depends **only** on `Celly` and the .NET BCL (`System.Text.Json`).
- `src/Celly.Json.AspNetCore/` — ASP.NET Core integration (`Celly.Json.AspNetCore` NuGet package). Depends **only** on `Celly.Json` and `Microsoft.AspNetCore.App` (`FrameworkReference`).
- `src/Celly.Json.Query/` — Database query translator (`Celly.Json.Query` NuGet package). Depends **only** on `Celly.Json` — zero database driver dependencies. Translates CEL ASTs into parameterized Cosmos DB, PostgreSQL `jsonb`, MySQL / MariaDB JSON, SQL Server JSON, SQLite JSON, and MongoDB filter queries.
- `tests/Celly.Json.Tests/` — xUnit tests for `Celly.Json`, organized as **one test class per subject under test** (e.g., `JsonEvaluationTests`, `JsonSchemaTests`, `JsonSchemaCostEstimatorTests`, `JsonLibraryTests`, `CelJsonWriterTests`, `CelJsonResultExtensionsTests`).
- `tests/Celly.Json.AspNetCore.Tests/` — xUnit tests for `Celly.Json.AspNetCore`, also one test class per subject (`HttpContextActivationTests`, `CelAuthorizationTests`, `CelEndpointFilterTests`, `CelJsonHttpResultTests`, `CelProgramCacheTests`).
- `tests/Celly.Json.Query.Tests/` — Fast unit tests and live in-memory SQLite oracle tests for `Celly.Json.Query`, one test class per dialect/translator.
- `tests/Celly.Json.SimulationTests/` — Faultline deterministic simulation tests (DST) instrumenting `Celly.Json`, `Celly.Json.AspNetCore`, and `Celly.Json.Query` in test builds only (schedule exploration for `ConcurrentLruCache`, per-await cancellation/exception sweeps for `CelJsonStreaming` and `HttpContextActivation`, `SimNetwork` chunked NDJSON streaming, and `Faultline.AspNetCore` Kestrel transport tests).
- `tests/Celly.Json.Query.IntegrationTests/` — Containerized Testcontainers integration tests (`[Trait("Category", "Integration")]`) running CEL expressions against real PostgreSQL 17, SQL Server 2022, MongoDB 8, and Azure Cosmos DB Linux Emulator containers in parallel in CI.
- `benchmarks/Celly.Json.Benchmarks/` — BenchmarkDotNet suite (`[MemoryDiagnoser]`) covering `Celly.Json`, `Celly.Json.AspNetCore`, and `Celly.Json.Query`.
- `docs/` — **User-facing, production-grade documentation** published automatically to the GitHub Wiki via `.github/workflows/publish-wiki.yml`.
- `site/` — Static project landing site for `https://celly-json.westness.cc/`, published alongside `Ferrous.Tool` (`dotnet fe doc`) API reference docs via `.github/workflows/publish-docs.yml`.
- `Directory.Build.props`, `src/Directory.Build.props`, `tests/Directory.Build.props`, `benchmarks/Directory.Build.props`, `Directory.Packages.props` — Shared build settings, multi-targeting (`net10.0;net11.0`), `.NET 11` Runtime Async, NuGet metadata, and Central Package Management.

## Engineering Invariants

1. **Zero extra third-party dependencies:** Keep `Celly.Json` depending only on `Celly` + BCL, `Celly.Json.AspNetCore` depending only on `Celly.Json` + `Microsoft.AspNetCore.App`, and `Celly.Json.Query` depending only on `Celly.Json` (database drivers belong strictly in `tests/`). Never add `Microsoft.*` NuGet `PackageReference`s to `src/` that could cause `.NET 10` / `.NET 11` version bleed.
2. **Performance & minimal allocations:**
   - Never eagerly materialize `JsonElement` or `JsonNode` trees into `Dictionary<string, object?>` / `List<object?>`.
   - Prefer `JsonElement.EnumerateArray()` + `JsonElement.ValueEquals(string)` over `JsonElement[index]` (which is $O(N)$ on variable-width JSON arrays) and avoid allocating temporary `string`/`CelValue` wrappers on hot paths.
   - Maintain `JsonDocument` lifetime safety: any API that owns and disposes a temporary `JsonDocument` must detach returned JSON-backed `CelValue`s before disposal.
3. **NativeAOT & Trimming:** Both libraries enable `IsAotCompatible`, `IsTrimmable`, `EnableAotAnalyzer`, and `EnableTrimAnalyzer`. Keep all hot paths and default APIs AOT-safe; annotate any reflection-based convenience overloads with `[RequiresUnreferencedCode]` and `[RequiresDynamicCode]`, and provide AOT-safe `JsonTypeInfo<T>` equivalents.
4. **Multi-targeting & `.NET 11` Runtime Async:** All projects inherit `<TargetFrameworks>net10.0;net11.0</TargetFrameworks>` from root `Directory.Build.props`. `net11.0` builds automatically enable `<Features>$(Features);runtime-async=on</Features>`.
5. **Strict build quality:** `TreatWarningsAsErrors`, `Nullable`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild`, `Ferrous.Analyzers` (`PrivateAssets="all"` — zero runtime dependencies), and `GenerateDocumentationFile` (on `src/`) are all enforced. Every public API must have XML doc comments.
6. **Code maintainability & anti-god-class guardrails:**
   - Roslyn code metrics are enforced as build errors on `src/` via `src/.globalconfig` and `src/CodeMetricsConfig.txt` (`CA1502` cyclomatic complexity <= 20, `CA1505` maintainability index >= 20, `CA1506` class coupling <= 50).
   - Keep **one primary public type per file** (only group tiny, tightly coupled companion records/extensions when natural).
   - Enforce a **500-line ceiling** on production source files via `./scripts/check-file-sizes.sh` (with ratcheted legacy caps in `scripts/file-size-baseline.txt`): when a class grows past ~500 lines or approaches coupling/complexity limits, decompose by **responsibility into distinct internal collaborating types** (never mechanically split a single god class across `partial class` files just to shrink file line counts).
7. **Test coverage floor:** CI enforces a minimum **90% line coverage** per package (`Celly.Json`, `Celly.Json.AspNetCore`, `Celly.Json.Query`) on unit tests (`--filter "Category!=Integration"`). New features or bug fixes must include unit tests keeping every package at or above the 90% floor.

## Branch & Pull Request Workflow

All changes MUST land on `main` via short-lived, semantically named Pull Requests—never commit or push directly to `main`:

1. **Always create a semantically named branch off up-to-date `main`:** Use conventional semantic prefixes (`feat/<slug>`, `fix/<slug>`, `refactor/<slug>`, `perf/<slug>`, `chore/<slug>`, or `docs/<slug>`).
2. **Run all local verification gates on the branch** before opening or updating the PR.
3. **Open a Pull Request against `main`** (`gh pr create`) with a concise summary and verification notes.
4. **Wait for all required CI checks** (`build-and-unit-tests` and the four containerized `integration-tests` suites) to pass, then **squash-merge** into `main` (`gh pr merge --squash`). GitHub automatically deletes the merged remote branch. Immediately switch back to `main`, run `git pull --ff-only && git fetch --prune`, and delete the merged local branch (`git branch -D <branch>`).

## Repository Hygiene & Bookkeeping Sweep

After every notable feature, API change, milestone, or bug fix, run a bookkeeping sweep so all user-facing and planning artifacts stay in sync in the same commit/PR:

1. **`CHANGELOG.md`** — Add a concise entry under `## [Unreleased]` following [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) (move entries under a dated `## [x.y.z] - YYYY-MM-DD` heading when cutting a release). This is the single historical record of completed work.
2. **`ROADMAP.md` (Analyze & Refresh)** — Keep `ROADMAP.md` strictly forward-looking in **Now / Next / Later** order (prioritized by value/impact):
   - **Remove** items once shipped (they belong in `CHANGELOG.md`, never as checked-off boxes in `ROADMAP.md`).
   - **Analyze** the library after implementing a set of changes for **new opportunities unlocked by what just landed** (e.g., cross-package compositions between `Celly.Json`, `Celly.Json.AspNetCore`, and `Celly.Json.Query`, new dialect capabilities, ergonomic gaps, or static-analysis tooling).
   - **Refresh & re-prioritize** **Now / Next / Later** with those newly discovered opportunities and promote remaining items accordingly.
3. **`docs/` (GitHub Wiki)** — `docs/` is for library users, not internal notes. Keep pages clear, accurate, example-driven, and production-grade. Update relevant page(s) (including `docs/API-Reference.md`) and `docs/_Sidebar.md` if pages are added/renamed/removed (`publish-wiki.yml` syncs `docs/` with `rsync --delete`).
4. **`README.md`** — Embedded in all NuGet packages and rendered on NuGet.org. Always use **pure Markdown (no raw HTML)** and **absolute GitHub/Wiki URLs** (never relative repo links like `docs/Home.md`).

## Testing & Verification Commands

Before committing any change, run the full check pipeline:

```bash
./scripts/check-file-sizes.sh
dotnet restore
dotnet format --verify-no-changes --no-restore
dotnet build -c Release --no-restore
dotnet test -c Release --no-build --filter "Category!=Integration"
```

*(Note on Fedora Silverblue/Bazzite where `/home` symlinks to `/var/home`: run `cd "$(pwd -P)"` to the canonical path before `dotnet restore` / `dotnet build` if MSBuild reports duplicate dgspec or missing `obj/.../ref/` paths.)*

To check code coverage:
```bash
dotnet test -f net10.0 --collect:"XPlat Code Coverage"
```

To run benchmarks:
```bash
dotnet run --project benchmarks/Celly.Json.Benchmarks/Celly.Json.Benchmarks.csproj -c Release -f net10.0 -- --job short --filter "*"
```

## Releases

- Releases are automated via `.github/workflows/release.yml` using **NuGet.org OIDC Trusted Publishing** (`NUGET_USER` repository variable).
- Update `CHANGELOG.md` (Keep a Changelog format) under the target version heading before tagging a release.
- Pushing a SemVer tag (`v1.0.0`, `v1.0.1`, `v1.1.0-preview.1`) verifies formatting, builds, runs all unit tests on `net10.0` and `net11.0`, packs and pushes all three packages (`Celly.Json`, `Celly.Json.AspNetCore`, and `Celly.Json.Query` `.nupkg` + `.snupkg`) in lockstep, and creates a GitHub Release using the matching section from `CHANGELOG.md` (falling back to auto-generated notes if absent).
