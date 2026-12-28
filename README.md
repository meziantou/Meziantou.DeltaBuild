# Meziantou.DeltaBuild

A .NET CLI tool that generates subset solution or build files for **incremental CI builds** in monorepos. Instead of building everything on every pull request, DeltaBuild analyzes git changes and the MSBuild project dependency graph to determine which projects are actually affected, then produces a filtered solution/build file containing only those projects.

## Why?

In a monorepo, a single repository hosts many projects. A typical CI pipeline rebuilds *all* of them on every commit or pull request, even when a change only touches one leaf project. This wastes time and compute resources.

**Meziantou.DeltaBuild** solves this by:

1. Comparing two git commits to find changed files.
2. Building the MSBuild project dependency graph from your solution or traversal file.
3. Mapping changed files to the projects that own them (source files, imports, `.props`/`.targets`, `.editorconfig`, NuGet configs, etc.).
4. Including transitive dependents — if a library changed, every project that references it (directly or indirectly) is included.
5. Writing a new solution/build file that contains **only the affected projects**.

Your CI pipeline then builds this smaller file instead of the full solution, dramatically reducing build and test times for most pull requests.

## Installation

```bash
dotnet tool install --global Meziantou.DeltaBuild
```

Or as a local tool:

```bash
dotnet tool install Meziantou.DeltaBuild
```

## Usage

```bash
Meziantou.DeltaBuild generate --input <path> --output <path> [options]
```

### Basic example

```bash
Meziantou.DeltaBuild generate \
  --input MyRepo.sln \
  --output DeltaBuild.sln
```

This compares `HEAD` against the merge-base of the default remote branch, finds changed files, determines which projects are affected, and writes a filtered `DeltaBuild.sln`.

### CI example (Azure DevOps / GitHub Actions)

```bash
Meziantou.DeltaBuild generate \
  --input dirs.proj \
  --output delta.proj \
  --repository .
```

On GitHub Actions `pull_request` events, DeltaBuild automatically uses `GITHUB_BASE_REF` to compute the merge base (`git merge-base HEAD origin/<base-ref>`), so no explicit `--base-commit` is needed.

Then build only the affected projects:

```bash
dotnet build delta.proj
dotnet test delta.proj
```

### Local development (working tree)

Compare your uncommitted changes (staged, unstaged, and untracked files) against a branch:

```bash
Meziantou.DeltaBuild generate \
  --input MyRepo.sln \
  --output delta.sln \
  --base-commit $(git merge-base origin/main HEAD) \
  --working-tree
```

This is useful for quickly checking which projects your local modifications affect before committing.

### Shard test projects for parallel CI

```bash
Meziantou.DeltaBuild generate \
  --input MyRepo.sln \
  --output delta.proj \
  --test-projects-only \
  --shard 1 \
  --total-shards 3 \
  --shard-separate tests/Smoke/Smoke.Tests.csproj \
  --shard-separate tests/Integration/Integration.Tests.csproj
```

This writes one file (`delta.proj`) containing only the selected shard (1-based index) of affected test projects.
When `--shard-separate` is used, listed projects are spread across shards in declaration order (round-robin), so they are separated when possible.

## Parameters

### Required

| Parameter | Alias | Description |
|-----------|-------|-------------|
| `--input` | `-i` | Path to the input file. Supported formats: `.sln`, `.slnx`, `.proj` (Traversal SDK), or a single project file (`.csproj`, `.fsproj`, `.vbproj`). |
| `--output` | `-o` | Path for the output file. The format is inferred from the file extension: `.sln`, `.slnx`, `.proj`, `.json`, or `.txt`. Not needed when `--outputs` is used. |

### Optional

| Parameter | Alias | Default | Description |
|-----------|-------|---------|-------------|
| `--outputs` | | *(none)* | Path of a JSON file listing several outputs to write from a single analysis (see [Writing several outputs](#writing-several-outputs)). Cannot be combined with `--output`. |
| `--output-property` | | *(none)* | Name of an MSBuild property to write for each project of a `.json` output. Repeatable. The JSON output then contains objects instead of strings (see [Output formats](#output-formats)). |
| `--output-target-frameworks` | | `false` | Write the target frameworks of each project of a `.json` output: `$(TargetFrameworks)`, or `$(TargetFramework)` for a project that is not multi-targeted, like the `GetTargetFrameworks` target of the .NET SDK. The JSON output then contains objects instead of strings (see [Output formats](#output-formats)). |
| `--repository` | `-r` | `.` (current directory) | Path to the git repository root. |
| `--head-commit` | | `HEAD` | The head commit SHA to compare. Ignored when `--working-tree` is set. |
| `--base-commit` | | Auto-detected | The base commit SHA. When omitted, computed via `git merge-base` using `--base-branch`. When head already contains newer commits of the base branch, the base commit is moved to the latest of them (see [How it works](#how-it-works)). Tree SHAs (e.g. the empty tree) are used as is. |
| `--base-branch` | | Auto-detected from GitHub Actions PR context or remote | The base branch name used for merge-base detection and base commit refinement (e.g., `main`, `origin/main`). On GitHub Actions pull request events, defaults to `origin/$GITHUB_BASE_REF`. |
| `--working-tree` | | `false` | Compare the base commit against the current working directory instead of a commit. Includes staged, unstaged, and untracked files. When set, `--head-commit` is ignored. |
| `--include` | | *(all projects)* | Glob patterns to filter which projects to consider. Repeatable. Only projects matching at least one pattern are included. |
| `--test-projects-only` | | `false` | Only include projects where the MSBuild property `IsTestProject` is `true`. |
| `--where` | | *(none)* | MSBuild condition evaluated against each project. Only projects for which the condition is `true` are included (see [Filtering projects with an MSBuild condition](#filtering-projects-with-an-msbuild-condition)). Example: `--where '$(PublishAot) == true'`. |
| `--shard` | | *(none)* | Generate only shard number `N` (1-based). Must be used with `--total-shards`. |
| `--total-shards` | | *(none)* | Total number of shards used to partition affected projects. Must be used with `--shard`. |
| `--shard-separate` | | *(none)* | Project paths to spread across different shards in declaration order (repeatable). Must be used with `--shard` and `--total-shards`. Paths are relative to the repository root unless absolute. |
| `--no-output-if-empty` | | `false` | Do not write an output file when no projects are affected. If the output file already exists, it is deleted. |
| `--full-rebuild-trigger` | | *(none)* | Glob patterns for files that trigger a **full rebuild of all projects**. When any changed file matches, every project is included in the output. Repeatable. Replaces defaults when provided. |
| `--hierarchical-rebuild-trigger` | | `**/global.json`, `**/nuget.config`, `**/NuGet.config`, `**/NuGet.Config`, `**/.editorconfig` | Glob patterns for files that trigger a rebuild of **projects in the same folder hierarchy**. For example, changing `src/global.json` rebuilds projects under `src/` but not under `tests/`. A match at the repository root affects all projects. Repeatable. Replaces defaults when provided. |
| `--project-bundle` | | *(none)* | Comma-separated exact project paths that must be built together as a bundle. Repeatable. Paths are relative to the repository root unless absolute. Example: `--project-bundle src/B/B.csproj,src/C/C.csproj`. |
| `--engine` | | `MSBuild` | The analysis engine to use (see below). |
| `--restore-if-needed` | | `false` | Run `dotnet restore` for the projects whose transitive packages are needed to know if they are affected by a `Directory.Packages.props` change, when they have no usable lock file or up-to-date assets file. Nothing is restored otherwise (see [Central Package Management](#central-package-management)). |
| `--traversal-before-import` | | `<output-name>.before.proj` | Path of the import added before the `<ProjectReference>` items in the generated Traversal SDK file. |
| `--traversal-sdk-version` | | *(none)* | Optional version appended to the Traversal SDK in generated Traversal SDK files. When set to `x.y.z`, generated files use `Sdk="Microsoft.Build.Traversal/x.y.z"`. |
| `--traversal-after-import` | | `<output-name>.after.proj` | Path of the import added after the `<ProjectReference>` items in the generated Traversal SDK file. |

### Analysis engines

| Engine | Description |
|--------|-------------|
| `MSBuild` | Default. Passes individual project paths as entry points to the MSBuild Static Graph API. Works with all input formats. |
| `RoslynWorkspace` | Uses Roslyn's `MSBuildWorkspace` to load projects. More compatible because Roslyn sees files added dynamically by MSBuild targets (e.g., source generators). Also tracks `.editorconfig` and `.globalconfig` via `AnalyzerConfigDocuments`. |
| `StaticGraph` | Passes the input file (solution or traversal) as a single entry point to MSBuild's `ProjectGraph`, letting MSBuild handle solution/traversal parsing natively with parallel evaluation. Inspired by [Petabridge/Incrementalist](https://github.com/petabridge/Incrementalist). |

### Filtering projects with an MSBuild condition

`--where` takes an [MSBuild condition](https://learn.microsoft.com/visualstudio/msbuild/msbuild-conditions) and evaluates it against each project, using the project's evaluated properties and items. Only the affected projects for which the condition is true are written to the output.

```bash
# Only the affected projects published with Native AOT
Meziantou.DeltaBuild generate \
  --input dirs.proj \
  --output delta.proj \
  --where '$(PublishAot) == true'

# Conditions can be combined
Meziantou.DeltaBuild generate \
  --input dirs.proj \
  --output delta.proj \
  --where '$(PublishAot) == true or $(PublishTrimmed) == true'
```

- The filter is applied after the affected projects are computed. A change in a project that doesn't match the condition still affects the matching projects that depend on it.
- A multi-targeted project is included when the condition is true for at least one of its target frameworks.
- `--where` can be combined with `--test-projects-only`; a project must then satisfy both.
- Wrap the condition in single quotes in bash and PowerShell. With double quotes, the shell expands `$(...)` before the tool receives it.
- The condition follows the MSBuild rules: a malformed condition, or an expression that cannot be evaluated for a project (for example `$(PublishAot)` alone or `$(ApiLevel) >= 2` when the property is not defined), fails the run. Compare with a value (`$(PublishAot) == true`) or guard the expression (`'$(ApiLevel)' != '' and $(ApiLevel) >= 2`).
- A command-line value that starts with `@` is read as a response file, so quote item expressions inside the condition: `--where "'@(PackageReference)' != ''"`.

## How it works

1. **Resolve commits** — Determines the base and head commits. If not provided, head defaults to `HEAD`. Base is computed via `git merge-base` using `origin/$GITHUB_BASE_REF` on GitHub Actions pull request events, otherwise using the default remote branch. When the base branch is known, the base commit (provided or computed) is then moved to the newest commit of the base branch's first-parent history that is already merged into head. This way, changes coming from the base branch are not reported when the base branch was merged into the current branch (e.g. to resolve conflicts), or when head is the pull request merge commit (`refs/pull/N/merge`) and `--base-commit` is the older `pull_request.base.sha`.
2. **Get changed files** — Runs `git diff --name-only` between the two commits.
3. **Parse input** — Reads the solution, traversal, or project file to discover the list of projects.
4. **Filter projects** — Applies `--include` glob patterns if provided.
5. **Check full-rebuild triggers** — If any changed file matches a `--full-rebuild-trigger` pattern, all projects are included and analysis stops.
6. **Check hierarchical-rebuild triggers** — For each changed file matching a `--hierarchical-rebuild-trigger` pattern, projects in the same folder hierarchy are marked as affected. For example, `src/nuget.config` affects projects under `src/`, while a root-level `nuget.config` affects all projects.
7. **Analyze project graph** — Uses the selected engine to build the dependency graph and determine which files each project owns (source files, imports, `.props`, `.targets`, `.editorconfig`, `.globalconfig`, etc.).
8. **Determine directly affected projects** — A project is directly affected if any of its owned files appears in the changed file list, or if it was flagged by a hierarchical trigger. A changed `Directory.Packages.props` file only affects the projects using one of the changed packages (see [Central Package Management](#central-package-management)). With `--restore-if-needed`, the projects whose transitive packages are needed but unknown are restored first.
9. **Expand impacted projects** — Walks up the dependency graph to include transitive dependents, and applies `--project-bundle` rules so if one project in a bundle is affected, all bundle members are included too.
10. **Filter affected projects (optional)** — When `--test-projects-only` is set, keeps only projects with `IsTestProject=true`. When `--where` is set, keeps only projects for which the MSBuild condition is true.
11. **Write output** — Produces the filtered solution/build file containing only the final affected projects. When `--shard` and `--total-shards` are set, only the selected shard is written to the provided `--output` path. If `--no-output-if-empty` is set and no project is affected in the selected result, the output file is skipped/deleted.

### Writing several outputs

Computing the changed files is fast, but evaluating the projects can take a while on large repositories. To get several lists of projects, for instance the test projects, the Native AOT projects, and the libraries, use `--outputs` to evaluate the projects once and write all the outputs:

```json
{
  "outputs": [
    { "output": "affected-tests.json", "testProjectsOnly": true, "where": "'$(PublishAot)' != 'true'" },
    { "output": "affected-aot.json", "where": "'$(PublishAot)' == 'true'" },
    { "output": "affected-libraries.json", "include": "src/**/*.csproj", "fullRebuildTriggers": ["eng/Trimmable/**"] }
  ]
}
```

```bash
Meziantou.DeltaBuild generate --input dirs.proj --outputs outputs.json --no-output-if-empty --full-rebuild-trigger 'eng/**/*.proj'
```

- Each output starts from the options of the command line and overrides the ones it sets: `output` (required), `noOutputIfEmpty`, `include`, `testProjectsOnly`, `where`, `shard`, `totalShards`, `shardSeparate`, `fullRebuildTriggers`, `projectBundles`, `traversalBeforeImport`, `traversalAfterImport`, `traversalSdkVersion`, `outputProperties`, and `outputTargetFrameworks`. The values that are lists accept a string or an array of strings.
- The other options (`--input`, `--repository`, the commits, `--engine`, `--hierarchical-rebuild-trigger`, `--restore-if-needed`) are shared by all the outputs.
- The outputs are identical to the ones of separate runs with the same options. Relative `output` paths are resolved from the folder containing the `--outputs` file, not from the current directory.
- A JSON file avoids quoting the MSBuild conditions for the shell.

## Output formats

| Extension | Format |
|-----------|--------|
| `.sln` | Visual Studio solution (v12) |
| `.slnx` | XML-based solution (Visual Studio 2022+) |
| `.proj` | MSBuild Traversal SDK project with `<ProjectReference>` items and an `<IsTraversal>true</IsTraversal>` property. All generated paths are prefixed with `$(MSBuildThisFileDirectory)` for stable path resolution. Automatically imports `<output>.before.proj` and `<output>.after.proj` if they exist, allowing you to inject custom MSBuild logic. |
| `.json` | JSON array of affected project paths. With `--output-target-frameworks` or `--output-property`, an array of objects: `[{"path": "src/A/A.csproj", "targetFrameworks": ["net11.0", "net10.0"], "properties": {"OutputType": "Exe"}}]`. `targetFrameworks` is only written with `--output-target-frameworks`, and `properties` only with `--output-property`. The property values are those of the evaluation of the project itself, which is the outer build of a multi-targeted project (`TargetFramework` is then empty); a property that is not defined is an empty string. |
| `.txt` | One project path per line |

## Tracked file types

DeltaBuild tracks the following MSBuild item types as owned files for each project:

- `Compile` — Source code files (`.cs`, `.fs`, `.vb`, etc.)
- `Content`, `None`, `EmbeddedResource` — Static assets and resources
- `AdditionalFiles` — Files passed to analyzers
- `EditorConfigFiles` — `.editorconfig` files discovered by MSBuild
- `GlobalAnalyzerConfigFiles` — `.globalconfig` files
- `Page`, `ApplicationDefinition`, `Resource` — WPF/XAML items
- `TypeScriptCompile` — TypeScript files
- `Protobuf` — `.proto` files (gRPC / protobuf tooling)
- `MauiXaml`, `MauiCss`, `MauiImage`, `MauiIcon`, `MauiSplashScreen`, `MauiFont`, `MauiAsset` — .NET MAUI items (MAUI removes `**/*.xaml` from the default `None` items, so `MauiXaml` is the only item type tracking them)
- **Import paths** — `.props`, `.targets`, and other imported MSBuild files (via `ProjectInstance.ImportPaths`)
- **Project file itself** — The `.csproj`/`.fsproj`/`.vbproj` file

The `RoslynWorkspace` engine additionally tracks files exposed through Roslyn's `Documents`, `AdditionalDocuments`, and `AnalyzerConfigDocuments` collections.

### Central Package Management

`Directory.Packages.props` is imported by every project, but a change to it often only updates a few `<PackageVersion>` items. DeltaBuild compares the base and head versions of the file:

- When only `PackageVersion` items were added, removed, or modified, a project importing the file is affected only if it references one of the changed packages through a `PackageReference` or `PackageDownload` item, for any of its target frameworks. Projects depending on an affected project are included as usual.
- The conditions of the `PackageVersion` items and of their item groups are evaluated for each project (and for each of its target frameworks), so a project is affected only if the items that apply to it changed. For example, when a repository declares several versions of a package and the projects select one using a property, changing one version only affects the projects that use it. Conditions using `Exists` or the `MSBuildThis*` properties, and items in a `Choose` element, are not evaluated: they are considered as applying to all the projects.
- When anything else changed (properties, `GlobalPackageReference` items, imports, …), when a package ID cannot be determined statically (e.g. `Include="$(MyPackage)"`), or when the file was added, all the projects importing the file are affected.
- When `CentralPackageTransitivePinningEnabled` is `true`, the `PackageVersion` items also apply to transitive dependencies. DeltaBuild finds the packages a project uses transitively from the first available source:
  1. The [NuGet lock file](https://learn.microsoft.com/nuget/consume-packages/package-references-in-project-files#locking-dependencies) of the project (`packages.lock.json`, `packages.<project name>.lock.json`, or the path set by `NuGetLockFilePath`). **No restore is needed** when the lock files are committed. They must be kept up to date, for instance by restoring with `--locked-mode` on CI. If the lock file itself changed, the project is considered affected.
  2. The NuGet assets file (`obj/project.assets.json`), if it is not older than the project file and `Directory.Packages.props`, which requires restoring the repository after checkout.
  3. With `--restore-if-needed`, the assets file generated by running `dotnet restore`.
  4. Otherwise, the project is considered affected.

`--restore-if-needed` only restores the projects for which the first two sources are not available and whose transitive packages can change the result: a project that is already affected, for instance because it references a changed package directly or depends on an affected project, is not restored. All the projects are restored by a single command, even when writing several outputs. If the restore fails, a warning is logged and these projects are considered affected. Like any restore, it writes to the `obj` folders, and creates the lock files of the projects that set `RestorePackagesWithLockFile`.

### Customizing tracked items

Projects can extend the list above using MSBuild itself — no command line option is involved. Put the following in a project, or in a `Directory.Build.props` to apply it to a whole repository:

```xml
<Project>
  <PropertyGroup>
    <!-- Optional, default true. Set to false to drop the built-in item types above. -->
    <DeltaBuildItemsIncludeDefaults>true</DeltaBuildItemsIncludeDefaults>
  </PropertyGroup>
  <ItemGroup>
    <!-- Additional MSBuild item types to track as owned files -->
    <DeltaBuildItems Include="ProtoFile;MyAssets" />

    <!-- Additional owned files, given as paths relative to the project -->
    <DeltaBuildIncludeFile Include="../../shared/schema.graphql" />

    <!-- Files to remove from the owned files of this project -->
    <DeltaBuildExcludeFile Include="Generated.cs" />
  </ItemGroup>
</Project>
```

- `DeltaBuildItems` contains **item type names**, not file paths. Items of these types are tracked exactly like the built-in ones (their `FullPath` metadata is used), which also works for files located outside the project directory.
- `DeltaBuildIncludeFile` contains **file paths** that are added directly to the project's owned files, for files that no MSBuild item type covers.
- `DeltaBuildExcludeFile` contains **file paths** that are removed from the owned files of the project, whatever tracked them (item types, `DeltaBuildIncludeFile`, imports, or Roslyn documents). Exclusions are applied last, and MSBuild wildcards such as `Include="**/*.g.cs"` work as usual.
- `DeltaBuildItemsIncludeDefaults=false` only removes the built-in **item types**. The project file itself, its import paths, and — with the `RoslynWorkspace` engine — Roslyn's `Documents`, `AdditionalDocuments`, and `AnalyzerConfigDocuments` are always tracked.
- Values of a custom item type that are not file paths are harmless: they resolve to paths that never match a changed file.
