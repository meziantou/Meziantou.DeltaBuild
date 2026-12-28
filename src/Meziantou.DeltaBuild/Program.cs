using System.CommandLine;
using Microsoft.Build.Locator;

namespace Meziantou.DeltaBuild;

internal static class Program
{
    public static int Main(string[] args)
    {
        // Must register MSBuild BEFORE any Microsoft.Build types are loaded
        MSBuildLocator.RegisterDefaults();

        return RunCli(args);
    }

    private static int RunCli(string[] args)
    {
        var inputOption = new Option<string>("--input", "-i")
        {
            Description = "Path to the input file (SLN, SLNX, Traversal SDK, or single project file)",
            Required = true,
        };

        var outputOption = new Option<string>("--output", "-o")
        {
            Description = "Path for the output file (SLN, SLNX, or Traversal SDK). Format is inferred from extension. Required unless --outputs is used.",
        };

        var outputsOption = new Option<string?>("--outputs")
        {
            Description = "Path of a JSON file listing several outputs to write from a single analysis: {\"outputs\": [{\"output\": \"a.json\", \"where\": \"...\"}, ...]}. Each output uses the options of the command line, overridden by the ones it sets (output, noOutputIfEmpty, include, testProjectsOnly, where, shard, totalShards, shardSeparate, fullRebuildTriggers, projectBundles, traversalBeforeImport, traversalAfterImport, traversalSdkVersion, outputProperties, outputTargetFrameworks). Relative output paths are resolved from the folder of the file. Cannot be combined with --output.",
        };

        var outputPropertyOption = new Option<string[]>("--output-property")
        {
            Description = "Name of an MSBuild property to write for each project in a JSON output (repeatable). The JSON output then contains objects with 'path' and 'properties' instead of strings.",
            AllowMultipleArgumentsPerToken = true,
        };

        var outputTargetFrameworksOption = new Option<bool>("--output-target-frameworks")
        {
            Description = "Write the target frameworks of each project in a JSON output ($(TargetFrameworks), or $(TargetFramework) for a project that is not multi-targeted). The JSON output then contains objects with 'path' and 'targetFrameworks' instead of strings.",
        };

        var noOutputIfEmptyOption = new Option<bool>("--no-output-if-empty")
        {
            Description = "Do not write an output file when no projects are affected. If the output file already exists, it is deleted.",
        };

        var repositoryOption = new Option<string>("--repository", "-r")
        {
            Description = "Path to the git repository (default: current directory)",
            DefaultValueFactory = _ => ".",
        };

        var headCommitOption = new Option<string?>("--head-commit")
        {
            Description = "The head commit SHA (default: HEAD)",
        };

        var baseCommitOption = new Option<string?>("--base-commit")
        {
            Description = "The base commit SHA (default: auto-detected via merge-base). If the head contains newer commits of the base branch (e.g. the base branch was merged into the current branch, or a pull request merge commit), the base commit is moved to the latest base-branch commit merged into the head",
        };

        var baseBranchOption = new Option<string?>("--base-branch")
        {
            Description = "The base branch for merge-base detection and base commit refinement (default: auto-detected from GitHub Actions PR context or remote)",
        };

        var workingTreeOption = new Option<bool>("--working-tree")
        {
            Description = "Compare the base commit against the current working directory instead of a commit. Includes staged, unstaged, and untracked files. When set, --head-commit is ignored.",
        };

        var includeOption = new Option<string[]>("--include")
        {
            Description = "Glob patterns to filter which projects to consider (repeatable)",
            AllowMultipleArgumentsPerToken = true,
        };

        var testProjectsOnlyOption = new Option<bool>("--test-projects-only")
        {
            Description = "Only include projects where the MSBuild property IsTestProject is true",
        };

        var whereOption = new Option<string?>("--where")
        {
            Description = "MSBuild condition evaluated against each project; only projects for which it is true are included (for example: $(PublishAot) == true)",
        };

        var shardOption = new Option<int?>("--shard")
        {
            Description = "Generate only the specified shard (1-based). Must be used with --total-shards.",
        };

        var totalShardsOption = new Option<int?>("--total-shards")
        {
            Description = "Total number of shards used to partition affected projects. Must be used with --shard.",
        };

        var shardSeparateOption = new Option<string[]>("--shard-separate")
        {
            Description = "Project paths that should be spread across different shards in declaration order (repeatable). Paths are relative to the repository root unless absolute.",
            AllowMultipleArgumentsPerToken = true,
        };

        var fullRebuildTriggerOption = new Option<string[]>("--full-rebuild-trigger")
        {
            Description = "Glob patterns for files that trigger a full rebuild of ALL projects (replaces defaults when provided, repeatable)",
            AllowMultipleArgumentsPerToken = true,
        };

        var hierarchicalRebuildTriggerOption = new Option<string[]>("--hierarchical-rebuild-trigger")
        {
            Description = "Glob patterns for files that trigger a rebuild of projects in the same folder hierarchy (replaces defaults when provided, repeatable). Default: **/global.json, **/nuget.config, **/.editorconfig",
            AllowMultipleArgumentsPerToken = true,
        };

        var projectBundleOption = new Option<string[]>("--project-bundle")
        {
            Description = "Comma-separated exact project paths that must be built together as a bundle (repeatable). Paths are relative to the repository root unless absolute.",
            AllowMultipleArgumentsPerToken = true,
        };

        var engineOption = new Option<AnalysisEngine>("--engine")
        {
            Description = "The analysis engine to use: MSBuild (default), RoslynWorkspace (uses Roslyn, more compatible), or StaticGraph (passes input file directly to MSBuild Static Graph API)",
            DefaultValueFactory = _ => AnalysisEngine.MSBuild,
        };

        var restoreIfNeededOption = new Option<bool>("--restore-if-needed")
        {
            Description = "Run 'dotnet restore' for the projects whose transitive packages are needed to know if they are affected by a Directory.Packages.props change (transitive pinning), when there is no usable NuGet lock file or up-to-date assets file. Nothing is restored otherwise.",
        };

        var traversalBeforeImportOption = new Option<string?>("--traversal-before-import")
        {
            Description = "Path of the import added before the ProjectReference items in the generated Traversal SDK file (default: <output-name>.before.proj)",
        };

        var traversalSdkVersionOption = new Option<string?>("--traversal-sdk-version")
        {
            Description = "Optional version appended to the Traversal SDK in generated Traversal files (for example: Microsoft.Build.Traversal/4.1.82). When omitted, no version suffix is added.",
        };

        var traversalAfterImportOption = new Option<string?>("--traversal-after-import")
        {
            Description = "Path of the import added after the ProjectReference items in the generated Traversal SDK file (default: <output-name>.after.proj)",
        };

        var generateCommand = new Command("generate", "Generate a subset solution/build file for incremental CI builds")
        {
            inputOption,
            outputOption,
            outputsOption,
            outputPropertyOption,
            outputTargetFrameworksOption,
            noOutputIfEmptyOption,
            repositoryOption,
            headCommitOption,
            baseCommitOption,
            baseBranchOption,
            workingTreeOption,
            includeOption,
            testProjectsOnlyOption,
            whereOption,
            shardOption,
            totalShardsOption,
            shardSeparateOption,
            fullRebuildTriggerOption,
            hierarchicalRebuildTriggerOption,
            projectBundleOption,
            engineOption,
            restoreIfNeededOption,
            traversalBeforeImportOption,
            traversalSdkVersionOption,
            traversalAfterImportOption,
        };

        generateCommand.SetAction(async (parseResult, cancellationToken) =>
        {
            var options = new DeltaBuildOptions
            {
                InputPath = parseResult.GetValue(inputOption)!,
                OutputPath = parseResult.GetValue(outputOption) ?? "",
                NoOutputIfEmpty = parseResult.GetValue(noOutputIfEmptyOption),
                RepositoryPath = parseResult.GetValue(repositoryOption)!,
                HeadCommit = parseResult.GetValue(headCommitOption),
                BaseCommit = parseResult.GetValue(baseCommitOption),
                BaseBranch = parseResult.GetValue(baseBranchOption),
                CompareWorkingTree = parseResult.GetValue(workingTreeOption),
                IncludePatterns = parseResult.GetValue(includeOption) ?? [],
                TestProjectsOnly = parseResult.GetValue(testProjectsOnlyOption),
                WhereCondition = parseResult.GetValue(whereOption),
                Shard = parseResult.GetValue(shardOption),
                TotalShards = parseResult.GetValue(totalShardsOption),
                ShardSeparateProjects = parseResult.GetValue(shardSeparateOption) ?? [],
                FullRebuildTriggerPatterns = parseResult.GetValue(fullRebuildTriggerOption) ?? [],
                HierarchicalRebuildTriggerPatterns = parseResult.GetValue(hierarchicalRebuildTriggerOption) ?? [],
                ProjectBundles = parseResult.GetValue(projectBundleOption) ?? [],
                Engine = parseResult.GetValue(engineOption),
                RestoreIfNeeded = parseResult.GetValue(restoreIfNeededOption),
                TraversalBeforeImport = parseResult.GetValue(traversalBeforeImportOption),
                TraversalSdkVersion = parseResult.GetValue(traversalSdkVersionOption),
                TraversalAfterImport = parseResult.GetValue(traversalAfterImportOption),
                OutputProperties = parseResult.GetValue(outputPropertyOption) ?? [],
                OutputTargetFrameworks = parseResult.GetValue(outputTargetFrameworksOption),
            };

            var outputsPath = parseResult.GetValue(outputsOption);
            if (outputsPath is null)
            {
                if (string.IsNullOrEmpty(options.OutputPath))
                    throw new InvalidOperationException("Option '--output' is required unless --outputs is used.");

                return await DeltaBuildEngine.RunAsync(options, Console.Out, cancellationToken);
            }

            if (!string.IsNullOrEmpty(options.OutputPath))
                throw new InvalidOperationException("The --output and --outputs options cannot be combined.");

            var outputs = OutputsConfiguration.Read(outputsPath, options);
            return await DeltaBuildEngine.RunAsync(options, outputs, Console.Out, cancellationToken);
        });

        var rootCommand = new RootCommand("Delta Build — incremental CI build tool")
        {
            generateCommand,
        };

        var configuration = rootCommand.Parse(args);
        return configuration.Invoke();
    }
}
