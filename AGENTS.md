# AGENTS.md — Celly.Json

Guidance for AI agents and contributors working in this repository.

## Project Overview

`Celly.Json` is a high-performance, minimal-allocation `System.Text.Json` adapter, JSON Schema static type checker, and result serializer for [Celly](https://github.com/bsidio/celly) (Google Common Expression Language for .NET), plus an ASP.NET Core integration package (`Celly.Json.AspNetCore`).

## Repository Layout

- `src/Celly.Json/` — Core library (`Celly.Json` NuGet package). Depends **only** on `Celly` and the .NET BCL (`System.Text.Json`).
- `src/Celly.Json.AspNetCore/` — ASP.NET Core integration (`Celly.Json.AspNetCore` NuGet package). Depends **only** on `Celly.Json` and `Microsoft.AspNetCore.App` (`FrameworkReference`).
- `tests/Celly.Json.Tests/` — xUnit tests for `Celly.Json`, organized as **one test class per subject under test** (e.g., `JsonEvaluationTests`, `JsonSchemaTests`, `JsonSchemaCostEstimatorTests`, `JsonLibraryTests`, `CelJsonWriterTests`, `CelJsonResultExtensionsTests`).
- `tests/Celly.Json.AspNetCore.Tests/` — xUnit tests for `Celly.Json.AspNetCore`, also one test class per subject (`HttpContextActivationTests`, `CelAuthorizationTests`, `CelEndpointFilterTests`, `CelJsonHttpResultTests`, `CelProgramCacheTests`).
- `benchmarks/Celly.Json.Benchmarks/` — BenchmarkDotNet suite (`[MemoryDiagnoser]`) comparing `Celly.Json` against naive eager dictionary conversion.
- `docs/` — **User-facing, production-grade documentation** published automatically to the GitHub Wiki via `.github/workflows/publish-wiki.yml`.
- `Directory.Build.props`, `src/Directory.Build.props`, `tests/Directory.Build.props`, `benchmarks/Directory.Build.props`, `Directory.Packages.props` — Shared build settings, multi-targeting (`net10.0;net11.0`), `.NET 11` Runtime Async, NuGet metadata, and Central Package Management.

## Engineering Invariants

1. **Zero extra third-party dependencies:** Keep `Celly.Json` depending only on `Celly` + BCL, and `Celly.Json.AspNetCore` depending only on `Celly.Json` + `Microsoft.AspNetCore.App`. Never add `Microsoft.*` NuGet `PackageReference`s that could cause `.NET 10` / `.NET 11` version bleed.
2. **Performance & minimal allocations:**
   - Never eagerly materialize `JsonElement` or `JsonNode` trees into `Dictionary<string, object?>` / `List<object?>`.
   - Prefer `JsonElement.EnumerateArray()` + `JsonElement.ValueEquals(string)` over `JsonElement[index]` (which is $O(N)$ on variable-width JSON arrays) and avoid allocating temporary `string`/`CelValue` wrappers on hot paths.
   - Maintain `JsonDocument` lifetime safety: any API that owns and disposes a temporary `JsonDocument` must detach returned JSON-backed `CelValue`s before disposal.
3. **NativeAOT & Trimming:** Both libraries enable `IsAotCompatible`, `IsTrimmable`, `EnableAotAnalyzer`, and `EnableTrimAnalyzer`. Keep all hot paths and default APIs AOT-safe; annotate any reflection-based convenience overloads with `[RequiresUnreferencedCode]` and `[RequiresDynamicCode]`, and provide AOT-safe `JsonTypeInfo<T>` equivalents.
4. **Multi-targeting & `.NET 11` Runtime Async:** All projects inherit `<TargetFrameworks>net10.0;net11.0</TargetFrameworks>` from root `Directory.Build.props`. `net11.0` builds automatically enable `<Features>$(Features);runtime-async=on</Features>`.
5. **Strict build quality:** `TreatWarningsAsErrors`, `Nullable`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild`, and `GenerateDocumentationFile` (on `src/`) are all enforced. Every public API must have XML doc comments.
6. **Test coverage floor:** CI enforces a minimum **80% line coverage** per package (`Celly.Json`, `Celly.Json.AspNetCore`, `Celly.Json.Query`) on unit tests (`--filter "Category!=Integration"`). New features or bug fixes must include unit tests keeping every package at or above the 80% floor.

## Documentation Rules

- **`docs/` is for library users, not internal notes.** Keep pages clear, accurate, example-driven, and production-grade.
- Whenever you add, rename, or remove a public feature or doc page:
  - Update the relevant page(s) in `docs/` (including `docs/API-Reference.md`).
  - Update `docs/_Sidebar.md` if pages are added/renamed/removed.
  - Note that pushing changes in `docs/` to `main` automatically syncs them to the GitHub Wiki (`rsync --delete`).
- **`README.md` is embedded in both NuGet packages** and rendered on NuGet.org — always use **absolute GitHub/Wiki URLs** (never relative repo links like `docs/Home.md`).

## Testing & Verification Commands

Before committing any change, run the full check pipeline:

```bash
dotnet restore
dotnet format --verify-no-changes --no-restore
dotnet build -c Release --no-restore
dotnet test -c Release --no-build
```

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
- Pushing a SemVer tag (`v0.2.0`, `v1.0.0`, `v1.0.0-preview.1`) verifies formatting, builds, runs all tests on `net10.0` and `net11.0`, packs and pushes both `Celly.Json` and `Celly.Json.AspNetCore` (`.nupkg` + `.snupkg`), and creates a GitHub Release with auto-generated notes.
