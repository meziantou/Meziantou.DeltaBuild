using System.IO.Compression;
using Meziantou.Framework;
using Meziantou.Framework.InlineSnapshotTesting;
using Xunit;

namespace Meziantou.DeltaBuild.Tests;

public sealed class DeltaBuildTests(ITestOutputHelper output) : IAsyncDisposable
{
    private readonly List<RepositoryBuilder> _repos = [];

    private async Task<RepositoryBuilder> CreateRepositoryAsync()
    {
        var builder = new RepositoryBuilder();
        _repos.Add(builder);
        await builder.InitializeAsync();
        return builder;
    }

    private Task<string> RunTool(params string[] args)
    {
        return ToolRunner.RunToolAsync(output, args);
    }

    private Task<string> RunTool(IReadOnlyDictionary<string, string?> environmentVariables, params string[] args)
    {
        return ToolRunner.RunToolAsync(output, environmentVariables, args);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var repo in _repos)
        {
            await repo.DisposeAsync();
        }
    }

    [Fact]
    public async Task SingleProject_FileChanged_ProjectIncluded()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a project with a source file
        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("Hello");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify the source file
        repo.CreateCommit(
            ("src/App/Program.cs", """
                Console.WriteLine("Hello, World!");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task MultipleProjects_OnlyChangedProjectIncluded()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create two projects
        repo.CreateCommit(
            ("src/App1/App1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App1/Program.cs", """
                Console.WriteLine("App1");
                """),
            ("src/App2/App2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App2/Program.cs", """
                Console.WriteLine("App2");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App1/App1.csproj" />
                    <ProjectReference Include="src/App2/App2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Only modify App1
        repo.CreateCommit(
            ("src/App1/Program.cs", """
                Console.WriteLine("App1 modified");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App1/App1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task TransitiveDependents_AreIncluded()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create Lib -> App dependency chain
        repo.CreateCommit(
            ("src/Lib/Lib.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("src/Unrelated/Unrelated.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Unrelated/Dummy.cs", """
                namespace Unrelated;
                public class Dummy { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="src/Lib/Lib.csproj" />
                    <ProjectReference Include="src/Unrelated/Unrelated.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify the Lib project source
        repo.CreateCommit(
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { public int Value { get; set; } }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Both Lib and App should be included (App depends on Lib transitively)
        // Unrelated should NOT be included
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/Lib/Lib.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task FullRebuildTrigger_DirectoryBuildProps_AllProjectsIncluded()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create two projects
        repo.CreateCommit(
            ("src/App1/App1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App1/Program.cs", """
                Console.WriteLine("App1");
                """),
            ("src/App2/App2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App2/Program.cs", """
                Console.WriteLine("App2");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App1/App1.csproj" />
                    <ProjectReference Include="src/App2/App2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify Directory.Build.props (implicitly imported by all projects)
        repo.CreateCommit(
            ("Directory.Build.props", """
                <Project>
                  <PropertyGroup>
                    <LangVersion>latest</LangVersion>
                  </PropertyGroup>
                </Project>
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // All projects should be included because Directory.Build.props is imported by all projects
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App1/App1.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App2/App2.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Theory]
    [InlineData("nuget.config")]
    [InlineData("NuGet.config")]
    [InlineData("NuGet.Config")]
    public async Task FullRebuildTrigger_NuGetConfigCasing_AllProjectsIncluded(string nugetConfigFileName)
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create two projects
        repo.CreateCommit(
            ("src/App1/App1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App1/Program.cs", """
                Console.WriteLine("App1");
                """),
            ("src/App2/App2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App2/Program.cs", """
                Console.WriteLine("App2");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App1/App1.csproj" />
                    <ProjectReference Include="src/App2/App2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Add/modify the NuGet config file with the given casing
        repo.CreateCommit(
            (nugetConfigFileName, """
                <?xml version="1.0" encoding="utf-8"?>
                <configuration>
                  <packageSources>
                    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                  </packageSources>
                </configuration>
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // All projects should be included because nuget config is a full-rebuild trigger
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App1/App1.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App2/App2.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task CustomFullRebuildTrigger_ReplacesDefaults()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a project
        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify Directory.Build.props — implicitly imported by MSBuild
        repo.CreateCommit(
            ("Directory.Build.props", """
                <Project>
                  <PropertyGroup>
                    <LangVersion>latest</LangVersion>
                  </PropertyGroup>
                </Project>
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        // Use custom trigger that does NOT include Directory.Build.props
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--full-rebuild-trigger", "**/custom-trigger.txt");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // App is affected because Directory.Build.props is implicitly imported by MSBuild
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task MultipleFullRebuildTriggers_AnyMatchTriggersFullRebuild()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create two projects
        repo.CreateCommit(
            ("src/App1/App1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App1/Program.cs", """
                Console.WriteLine("App1");
                """),
            ("src/App2/App2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App2/Program.cs", """
                Console.WriteLine("App2");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App1/App1.csproj" />
                    <ProjectReference Include="src/App2/App2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify a file matching the second trigger pattern
        repo.CreateCommit(
            ("eng/Build.ps1", "# build script")
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
          "--full-rebuild-trigger", ".github/**/*",
          "--full-rebuild-trigger", "eng/**/*");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // All projects should be included because eng/Build.ps1 matches the "eng/**/*" trigger
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App1/App1.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App2/App2.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task FullRebuildTrigger_DirectoryGlobPattern_MatchesFilesInDirectory()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create two projects
        repo.CreateCommit(
            ("src/App1/App1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App1/Program.cs", """
                Console.WriteLine("App1");
                """),
            ("src/App2/App2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App2/Program.cs", """
                Console.WriteLine("App2");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App1/App1.csproj" />
                    <ProjectReference Include="src/App2/App2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify a file inside the .github directory
        repo.CreateCommit(
            (".github/workflows/ci.yml", "# CI workflow")
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
          "--full-rebuild-trigger", ".github/**/*");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // All projects should be included because .github/workflows/ci.yml matches the ".github/**/*" trigger
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App1/App1.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App2/App2.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task IncludeGlobFilter_FiltersProjects()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create projects in different folders
        repo.CreateCommit(
            ("src/Feature1/App1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Feature1/Program.cs", """
                Console.WriteLine("Feature1");
                """),
            ("src/Feature2/App2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Feature2/Program.cs", """
                Console.WriteLine("Feature2");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/Feature1/App1.csproj" />
                    <ProjectReference Include="src/Feature2/App2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify both projects
        repo.CreateCommit(
            ("src/Feature1/Program.cs", """
                Console.WriteLine("Feature1 modified");
                """),
            ("src/Feature2/Program.cs", """
                Console.WriteLine("Feature2 modified");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        // Only include Feature1 projects
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--include", "src/Feature1/**/*.*proj");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/Feature1/App1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task NoChanges_EmptyOutput()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a project
        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: No changes (empty commit)
        repo.CreateCommit();

        var outputPath = repo.RepositoryPath / "output.proj";
        var stdout = await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        Assert.Contains("No changed files detected. Skipping project graph analysis.", stdout);
        Assert.DoesNotContain("Analyzing projects using engine:", stdout);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup />
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task NoChanges_NoOutputIfEmpty_DoesNotCreateOutput()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit();

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--no-output-if-empty");

        Assert.False(File.Exists(outputPath));
    }

    [Fact]
    public async Task NoChanges_NoOutputIfEmpty_DeletesExistingOutputFile()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit();

        var outputPath = repo.RepositoryPath / "output.proj";
        await File.WriteAllTextAsync(outputPath, "existing output", TestContext.Current.CancellationToken);

        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--no-output-if-empty");

        Assert.False(File.Exists(outputPath));
    }

    [Fact]
    public async Task TraversalOutput_HasConditionalBeforeAndAfterImports()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a project
        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify the source file
        repo.CreateCommit(
            ("src/App/Program.cs", """
                Console.WriteLine("Modified");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task TraversalOutput_CustomImportNames()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a project
        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify the source file
        repo.CreateCommit(
            ("src/App/Program.cs", """
                Console.WriteLine("Modified");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--traversal-before-import", "custom.before.props",
            "--traversal-after-import", "custom.after.targets");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)custom.before.props" Condition="Exists('$(MSBuildThisFileDirectory)custom.before.props')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)custom.after.targets" Condition="Exists('$(MSBuildThisFileDirectory)custom.after.targets')" />
            </Project>
            """);
    }

    [Fact]
    public async Task TraversalOutput_DefaultSdkVersion_HasNoVersionSuffix()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a single project
        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """)
        );

        // Commit 2: Modify the source file
        repo.CreateCommit(
            ("src/App/Program.cs", """
                Console.WriteLine("Modified");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "src/App/App.csproj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task TraversalOutput_CustomSdkVersion_AppendsVersionSuffix()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a single project
        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """)
        );

        // Commit 2: Modify the source file
        repo.CreateCommit(
            ("src/App/Program.cs", """
                Console.WriteLine("Modified");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "src/App/App.csproj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--traversal-sdk-version", "4.1.82");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal/4.1.82">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task MixedProjectTypes_CsprojAndFsproj()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create C# and F# projects
        repo.CreateCommit(
            ("src/CSharpLib/CSharpLib.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/CSharpLib/Class1.cs", """
                namespace CSharpLib;
                public class Class1 { }
                """),
            ("src/FSharpLib/FSharpLib.fsproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <Compile Include="Library.fs" />
                  </ItemGroup>
                </Project>
                """),
            ("src/FSharpLib/Library.fs", """
                module FSharpLib.Library
                let hello = "Hello"
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/CSharpLib/CSharpLib.csproj" />
                    <ProjectReference Include="src/FSharpLib/FSharpLib.fsproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Only modify the F# source
        repo.CreateCommit(
            ("src/FSharpLib/Library.fs", """
                module FSharpLib.Library
                let hello = "Hello, World!"
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/FSharpLib/FSharpLib.fsproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task SingleProjectInput_TransitiveClosureUsed()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create Lib -> App dependency
        repo.CreateCommit(
            ("src/Lib/Lib.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """)
        );

        // Commit 2: Modify Lib source
        repo.CreateCommit(
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { public int Value => 42; }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        // Use single project as input — it should discover Lib via transitive closure
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "src/App/App.csproj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Both App and Lib should be in the output (App depends on Lib)
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/Lib/Lib.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task TransitiveDependentChain_A_B_C()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create A -> B -> C dependency chain
        repo.CreateCommit(
            ("src/A/A.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/A/ClassA.cs", """
                namespace A;
                public class ClassA { }
                """),
            ("src/B/B.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../A/A.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/B/ClassB.cs", """
                namespace B;
                public class ClassB { }
                """),
            ("src/C/C.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../B/B.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/C/Program.cs", """
                Console.WriteLine("C");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/A/A.csproj" />
                    <ProjectReference Include="src/B/B.csproj" />
                    <ProjectReference Include="src/C/C.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify A
        repo.CreateCommit(
            ("src/A/ClassA.cs", """
                namespace A;
                public class ClassA { public int Id { get; set; } }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // All three should be included: A changed, B depends on A, C depends on B
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/A/A.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/B/B.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/C/C.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task JsonOutput_WritesArrayOfRelativePaths()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/App1/App1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App1/Program.cs", """
                Console.WriteLine("App1");
                """),
            ("src/App2/App2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App2/Program.cs", """
                Console.WriteLine("App2");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App1/App1.csproj" />
                    <ProjectReference Include="src/App2/App2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("src/App1/Program.cs", """
                Console.WriteLine("App1 modified");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.json";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content, """
            ["src/App1/App1.csproj"]
            """);
    }

    [Fact]
    public async Task TxtOutput_WritesOneProjectPerLine()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/Lib/Lib.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/Lib/Lib.csproj" />
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { public int Value => 42; }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.txt";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            src/App/App.csproj
            src/Lib/Lib.csproj
            """);
    }

    [Fact]
    public async Task TestProjectsOnly_OnlyIncludesProjectsWithIsTestProject()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/Lib/Lib.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("tests/Lib.Tests/Lib.Tests.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <IsTestProject>true</IsTestProject>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../../src/Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("tests/Lib.Tests/Test1.cs", """
                namespace Lib.Tests;
                public class Test1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/Lib/Lib.csproj" />
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="tests/Lib.Tests/Lib.Tests.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { public int Value => 42; }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.txt";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--test-projects-only");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            tests/Lib.Tests/Lib.Tests.csproj
            """);
    }

    [Fact]
    public async Task FullRebuildTrigger_WithTestProjectsOnly_IncludesOnlyTestProjects()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("eng/build.ps1", """
                Write-Host "build v1"
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("tests/App.Tests/App.Tests.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <IsTestProject>true</IsTestProject>
                  </PropertyGroup>
                </Project>
                """),
            ("tests/App.Tests/Test1.cs", """
                namespace App.Tests;
                public class Test1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="tests/App.Tests/App.Tests.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("eng/build.ps1", """
                Write-Host "build v2"
                """)
        );

        var outputPath = repo.RepositoryPath / "output.txt";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--full-rebuild-trigger", "eng/**/*",
            "--test-projects-only");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            tests/App.Tests/App.Tests.csproj
            """);
    }

    [Fact]
    public async Task ShardAndTotalShards_WritesOnlyRequestedShard()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("global.json", """
                {
                  "sdk": {
                    "version": "10.0.203"
                  }
                }
                """),
            ("src/App1/App1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App1/Class1.cs", """
                namespace App1;
                public class Class1 { }
                """),
            ("src/App2/App2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App2/Class1.cs", """
                namespace App2;
                public class Class1 { }
                """),
            ("src/App3/App3.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App3/Class1.cs", """
                namespace App3;
                public class Class1 { }
                """),
            ("src/App4/App4.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App4/Class1.cs", """
                namespace App4;
                public class Class1 { }
                """),
            ("src/App5/App5.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App5/Class1.cs", """
                namespace App5;
                public class Class1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App1/App1.csproj" />
                    <ProjectReference Include="src/App2/App2.csproj" />
                    <ProjectReference Include="src/App3/App3.csproj" />
                    <ProjectReference Include="src/App4/App4.csproj" />
                    <ProjectReference Include="src/App5/App5.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("global.json", """
                {
                  "sdk": {
                    "version": "10.0.204"
                  }
                }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.txt";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--shard", "2",
            "--total-shards", "3");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            src/App3/App3.csproj
            src/App4/App4.csproj
            """);

        Assert.False(File.Exists(repo.RepositoryPath / "output.shard-1.txt"));
        Assert.False(File.Exists(repo.RepositoryPath / "output.shard-2.txt"));
        Assert.False(File.Exists(repo.RepositoryPath / "output.shard-3.txt"));
    }

    [Fact]
    public async Task ShardSeparate_WithMoreProjectsThanShards_DistributesInDeclarationOrder()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/App1/App1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App1/Class1.cs", """
                namespace App1;
                public class Class1 { }
                """),
            ("src/App2/App2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App2/Class1.cs", """
                namespace App2;
                public class Class1 { }
                """),
            ("src/App3/App3.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App3/Class1.cs", """
                namespace App3;
                public class Class1 { }
                """),
            ("src/App4/App4.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App4/Class1.cs", """
                namespace App4;
                public class Class1 { }
                """),
            ("src/App5/App5.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App5/Class1.cs", """
                namespace App5;
                public class Class1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App1/App1.csproj" />
                    <ProjectReference Include="src/App2/App2.csproj" />
                    <ProjectReference Include="src/App3/App3.csproj" />
                    <ProjectReference Include="src/App4/App4.csproj" />
                    <ProjectReference Include="src/App5/App5.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("global.json", """
                {
                  "sdk": {
                    "version": "10.0.204"
                  }
                }
                """)
        );

        var shard1OutputPath = repo.RepositoryPath / "output.shard-1.txt";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", shard1OutputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--shard", "1",
            "--total-shards", "2",
            "--shard-separate", "src/App5/App5.csproj",
            "--shard-separate", "src/App1/App1.csproj",
            "--shard-separate", "src/App4/App4.csproj",
            "--shard-separate", "src/App2/App2.csproj",
            "--shard-separate", "src/App3/App3.csproj");

        var shard1Content = await File.ReadAllTextAsync(shard1OutputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(shard1Content.Trim(), """
            src/App3/App3.csproj
            src/App4/App4.csproj
            src/App5/App5.csproj
            """);

        var shard2OutputPath = repo.RepositoryPath / "output.shard-2.txt";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", shard2OutputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--shard", "2",
            "--total-shards", "2",
            "--shard-separate", "src/App5/App5.csproj",
            "--shard-separate", "src/App1/App1.csproj",
            "--shard-separate", "src/App4/App4.csproj",
            "--shard-separate", "src/App2/App2.csproj",
            "--shard-separate", "src/App3/App3.csproj");

        var shard2Content = await File.ReadAllTextAsync(shard2OutputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(shard2Content.Trim(), """
            src/App1/App1.csproj
            src/App2/App2.csproj
            """);
    }

    [Fact]
    public async Task ShardAndTotalShards_WithTestProjectsOnly_WritesRequestedShard()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/Lib/Lib.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Lib/Class1.cs", """
                namespace Lib;
                public class Class1 { }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("tests/A.Tests/A.Tests.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <IsTestProject>true</IsTestProject>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../../src/Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("tests/A.Tests/Test1.cs", """
                namespace A.Tests;
                public class Test1 { }
                """),
            ("tests/B.Tests/B.Tests.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <IsTestProject>true</IsTestProject>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../../src/Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("tests/B.Tests/Test1.cs", """
                namespace B.Tests;
                public class Test1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/Lib/Lib.csproj" />
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="tests/A.Tests/A.Tests.csproj" />
                    <ProjectReference Include="tests/B.Tests/B.Tests.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("src/Lib/Class1.cs", """
                namespace Lib;
                public class Class1 { public int Value => 42; }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.txt";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--test-projects-only",
            "--shard", "1",
            "--total-shards", "3");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            tests/A.Tests/A.Tests.csproj
            """);

        Assert.False(File.Exists(repo.RepositoryPath / "output.shard-1.txt"));
        Assert.False(File.Exists(repo.RepositoryPath / "output.shard-2.txt"));
        Assert.False(File.Exists(repo.RepositoryPath / "output.shard-3.txt"));
    }

    [Fact]
    public async Task ShardOptionWithoutTotalShards_FailsWithClearError()
    {
        var result = await ToolRunner.RunToolRawAsync(
            output,
            "generate",
            "--input", "input.proj",
            "--output", "output.txt",
            "--shard", "1");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("must be used with --total-shards", result.Stderr + result.Stdout);
    }

    [Fact]
    public async Task ShardSeparateOptionWithoutShardAndTotalShards_FailsWithClearError()
    {
        var result = await ToolRunner.RunToolRawAsync(
            output,
            "generate",
            "--input", "input.proj",
            "--output", "output.txt",
            "--shard-separate", "tests/Proj/Proj.csproj");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("must be used with --shard and --total-shards", result.Stderr + result.Stdout);
    }

    [Fact]
    public async Task TotalShardsOptionWithoutShard_FailsWithClearError()
    {
        var result = await ToolRunner.RunToolRawAsync(
            output,
            "generate",
            "--input", "input.proj",
            "--output", "output.txt",
            "--total-shards", "3");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("must be used with --shard", result.Stderr + result.Stdout);
    }

    [Fact]
    public async Task ShardOption_Zero_FailsWithClearError()
    {
        var result = await ToolRunner.RunToolRawAsync(
            output,
            "generate",
            "--input", "input.proj",
            "--output", "output.txt",
            "--shard", "0",
            "--total-shards", "3");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("must be greater than 0", result.Stderr + result.Stdout);
    }

    [Fact]
    public async Task TotalShardsOption_Zero_FailsWithClearError()
    {
        var result = await ToolRunner.RunToolRawAsync(
            output,
            "generate",
            "--input", "input.proj",
            "--output", "output.txt",
            "--shard", "1",
            "--total-shards", "0");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("must be greater than 0", result.Stderr + result.Stdout);
    }

    [Fact]
    public async Task ShardOption_GreaterThanTotalShards_FailsWithClearError()
    {
        var result = await ToolRunner.RunToolRawAsync(
            output,
            "generate",
            "--input", "input.proj",
            "--output", "output.txt",
            "--shard", "4",
            "--total-shards", "3");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("must be less than or equal to --total-shards", result.Stderr + result.Stdout);
    }

    [Fact]
    public async Task MultiTargeting_FileChangedInOneTfm_ProjectIncluded()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a multi-targeting project with TFM-specific files
        repo.CreateCommit(
            ("src/Lib/Lib.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFrameworks>net9.0;net10.0</TargetFrameworks>
                  </PropertyGroup>
                  <ItemGroup Condition="'$(TargetFramework)' == 'net9.0'">
                    <Compile Include="Legacy.cs" />
                  </ItemGroup>
                  <ItemGroup Condition="'$(TargetFramework)' == 'net10.0'">
                    <Compile Include="Modern.cs" />
                  </ItemGroup>
                </Project>
                """),
            ("src/Lib/Legacy.cs", """
                namespace Lib;
                public class Legacy { }
                """),
            ("src/Lib/Modern.cs", """
                namespace Lib;
                public class Modern { }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/Lib/Lib.csproj" />
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify only the net9.0-specific file
        repo.CreateCommit(
            ("src/Lib/Legacy.cs", """
                namespace Lib;
                public class Legacy { public int Id => 1; }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Lib should be included because Legacy.cs belongs to Lib (under the net9.0 TFM)
        // App should NOT be included because it doesn't depend on Lib
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/Lib/Lib.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task MultiTargeting_FileChangedInOneTfm_TransitiveDependentIncluded()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Lib (multi-target) -> App depends on Lib
        repo.CreateCommit(
            ("src/Lib/Lib.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFrameworks>net9.0;net10.0</TargetFrameworks>
                  </PropertyGroup>
                  <ItemGroup Condition="'$(TargetFramework)' == 'net9.0'">
                    <Compile Include="Net9Only.cs" />
                  </ItemGroup>
                  <ItemGroup Condition="'$(TargetFramework)' == 'net10.0'">
                    <Compile Include="Net10Only.cs" />
                  </ItemGroup>
                </Project>
                """),
            ("src/Lib/Net9Only.cs", """
                namespace Lib;
                public class Net9Only { }
                """),
            ("src/Lib/Net10Only.cs", """
                namespace Lib;
                public class Net10Only { }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/Lib/Lib.csproj" />
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify only the net10.0-specific file in Lib
        repo.CreateCommit(
            ("src/Lib/Net10Only.cs", """
                namespace Lib;
                public class Net10Only { public string Name => "v2"; }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Both Lib and App should be included: Lib is directly affected, App depends on Lib
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/Lib/Lib.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task MultiTargeting_SharedFileChanged_ProjectIncluded()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Multi-targeting project with a shared file and TFM-specific files
        repo.CreateCommit(
            ("src/Lib/Lib.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFrameworks>net9.0;net10.0</TargetFrameworks>
                  </PropertyGroup>
                  <ItemGroup Condition="'$(TargetFramework)' == 'net9.0'">
                    <Compile Include="Platform/Net9Impl.cs" />
                  </ItemGroup>
                  <ItemGroup Condition="'$(TargetFramework)' == 'net10.0'">
                    <Compile Include="Platform/Net10Impl.cs" />
                  </ItemGroup>
                </Project>
                """),
            ("src/Lib/Shared.cs", """
                namespace Lib;
                public class Shared { }
                """),
            ("src/Lib/Platform/Net9Impl.cs", """
                namespace Lib.Platform;
                public class Net9Impl { }
                """),
            ("src/Lib/Platform/Net10Impl.cs", """
                namespace Lib.Platform;
                public class Net10Impl { }
                """),
            ("src/Unrelated/Unrelated.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Unrelated/Dummy.cs", """
                namespace Unrelated;
                public class Dummy { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/Lib/Lib.csproj" />
                    <ProjectReference Include="src/Unrelated/Unrelated.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify the shared file (not TFM-specific — globbed by both TFMs)
        repo.CreateCommit(
            ("src/Lib/Shared.cs", """
                namespace Lib;
                public class Shared { public bool Active => true; }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Lib should be included (Shared.cs is owned by Lib in both TFMs)
        // Unrelated should NOT be included
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/Lib/Lib.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task ImportedPropsFileChanged_ProjectIsAffected()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a project that imports a .props file
        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <Import Project="..\..\build\Common.props" />
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("Hello");
                """),
            ("build/Common.props", """
                <Project>
                  <PropertyGroup>
                    <Deterministic>true</Deterministic>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Unrelated/Unrelated.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Library</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Unrelated/Class1.cs", """
                namespace Unrelated;
                public class Class1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="src/Unrelated/Unrelated.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify the imported .props file
        repo.CreateCommit(
            ("build/Common.props", """
                <Project>
                  <PropertyGroup>
                    <Deterministic>true</Deterministic>
                    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                  </PropertyGroup>
                </Project>
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        // Use a custom trigger to avoid the default **/*.props matching build/Common.props
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--full-rebuild-trigger", "**/non-existent-trigger.txt");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // App should be included because it imports Common.props which changed
        // Unrelated should NOT be included
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task RecursiveImports_DeepNestedPropsChanged_ProjectIsAffected()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a chain: App.csproj -> build/Common.props -> build/Shared.props -> build/Deep.props
        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <Import Project="..\..\build\Common.props" />
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("Hello");
                """),
            ("build/Common.props", """
                <Project>
                  <Import Project="Shared.props" />
                </Project>
                """),
            ("build/Shared.props", """
                <Project>
                  <Import Project="Deep.props" />
                </Project>
                """),
            ("build/Deep.props", """
                <Project>
                  <PropertyGroup>
                    <Deterministic>true</Deterministic>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Unrelated/Unrelated.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Library</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Unrelated/Class1.cs", """
                namespace Unrelated;
                public class Class1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="src/Unrelated/Unrelated.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify the deeply nested .props file
        repo.CreateCommit(
            ("build/Deep.props", """
                <Project>
                  <PropertyGroup>
                    <Deterministic>true</Deterministic>
                    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                  </PropertyGroup>
                </Project>
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--full-rebuild-trigger", "**/non-existent-trigger.txt");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // App should be included because it transitively imports Deep.props
        // (App.csproj -> Common.props -> Shared.props -> Deep.props)
        // Unrelated should NOT be included
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task CircularImport_HandledGracefully()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a project with circular imports (A.props -> B.props -> A.props)
        // MSBuild silently skips re-importing a file that is already in the import chain
        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <Import Project="..\\..\\build\\A.props" />
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("Hello");
                """),
            ("build/A.props", """
                <Project>
                  <Import Project="B.props" />
                </Project>
                """),
            ("build/B.props", """
                <Project>
                  <Import Project="A.props" />
                </Project>
                """),
            ("src/Unrelated/Unrelated.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Library</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Unrelated/Class1.cs", """
                namespace Unrelated;
                public class Class1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="src/Unrelated/Unrelated.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify B.props (part of the circular chain)
        repo.CreateCommit(
            ("build/B.props", """
                <Project>
                  <Import Project="A.props" />
                  <PropertyGroup>
                    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                  </PropertyGroup>
                </Project>
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--full-rebuild-trigger", "**/non-existent-trigger.txt");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // App should be affected because it imports A.props -> B.props (which changed)
        // Unrelated should NOT be affected
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Theory]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task RoslynWorkspace_SingleProject_FileChanged_ProjectIncluded(string engine)
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a project with a source file
        repo.CreateCommit(
            ("global.json", """
                {
                  "msbuild-sdks": {
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("Hello");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify the source file
        repo.CreateCommit(
            ("src/App/Program.cs", """
                Console.WriteLine("Hello, World!");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Theory]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task RoslynWorkspace_TransitiveDependents_AreIncluded(string engine)
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create Lib -> App dependency chain
        repo.CreateCommit(
            ("global.json", """
                {
                  "msbuild-sdks": {
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("src/Lib/Lib.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("src/Unrelated/Unrelated.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Unrelated/Dummy.cs", """
                namespace Unrelated;
                public class Dummy { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="src/Lib/Lib.csproj" />
                    <ProjectReference Include="src/Unrelated/Unrelated.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify only the Lib source file
        repo.CreateCommit(
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { public int Value { get; set; } }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Both Lib and App should be affected (App depends on Lib), Unrelated should not
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/Lib/Lib.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Theory]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task RoslynWorkspace_ImportedPropsChanged_ProjectIncluded(string engine)
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a project that imports a .props file
        repo.CreateCommit(
            ("global.json", """
                {
                  "msbuild-sdks": {
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("shared/Shared.props", """
                <Project>
                  <PropertyGroup>
                    <SharedVersion>1.0.0</SharedVersion>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <Import Project="../../shared/Shared.props" />
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("Hello");
                """),
            ("src/Other/Other.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Other/Dummy.cs", """
                namespace Other;
                public class Dummy { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="src/Other/Other.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify the shared .props file
        repo.CreateCommit(
            ("shared/Shared.props", """
                <Project>
                  <PropertyGroup>
                    <SharedVersion>2.0.0</SharedVersion>
                  </PropertyGroup>
                </Project>
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine,
            "--full-rebuild-trigger", "**/non-existent-trigger.txt");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Only App should be affected (it imports Shared.props), Other should NOT
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Theory]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task RoslynWorkspace_MultipleProjects_OnlyChangedProjectIncluded(string engine)
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create two projects
        repo.CreateCommit(
            ("global.json", """
                {
                  "msbuild-sdks": {
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("src/App1/App1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App1/Program.cs", """
                Console.WriteLine("App1");
                """),
            ("src/App2/App2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App2/Program.cs", """
                Console.WriteLine("App2");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App1/App1.csproj" />
                    <ProjectReference Include="src/App2/App2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Only modify App1
        repo.CreateCommit(
            ("src/App1/Program.cs", """
                Console.WriteLine("App1 modified");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App1/App1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task MeziantouSdk_SingleProject_FileChanged_ProjectIncluded(string engine)
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a project using Meziantou.NET.Sdk with global.json
        repo.CreateCommit(
            ("global.json", """
                {
                  "sdk": {
                    "version": "10.0.100",
                    "allowPrerelease": true,
                    "rollForward": "latestMajor"
                  },
                  "msbuild-sdks": {
                    "Meziantou.NET.Sdk": "1.0.94",
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Meziantou.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("Hello");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify the source file
        repo.CreateCommit(
            ("src/App/Program.cs", """
                Console.WriteLine("Hello, World!");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task MeziantouSdk_MultipleProjects_OnlyChangedProjectIncluded(string engine)
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create two projects using Meziantou.NET.Sdk
        repo.CreateCommit(
            ("global.json", """
                {
                  "sdk": {
                    "version": "10.0.100",
                    "allowPrerelease": true,
                    "rollForward": "latestMajor"
                  },
                  "msbuild-sdks": {
                    "Meziantou.NET.Sdk": "1.0.94",
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("src/App1/App1.csproj", """
                <Project Sdk="Meziantou.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App1/Program.cs", """
                Console.WriteLine("App1");
                """),
            ("src/App2/App2.csproj", """
                <Project Sdk="Meziantou.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App2/Program.cs", """
                Console.WriteLine("App2");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App1/App1.csproj" />
                    <ProjectReference Include="src/App2/App2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Only modify App1
        repo.CreateCommit(
            ("src/App1/Program.cs", """
                Console.WriteLine("App1 modified");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App1/App1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task MeziantouSdk_TransitiveDependents_AreIncluded(string engine)
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create Lib -> App dependency chain using Meziantou.NET.Sdk
        repo.CreateCommit(
            ("global.json", """
                {
                  "sdk": {
                    "version": "10.0.100",
                    "allowPrerelease": true,
                    "rollForward": "latestMajor"
                  },
                  "msbuild-sdks": {
                    "Meziantou.NET.Sdk": "1.0.94",
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("src/Lib/Lib.csproj", """
                <Project Sdk="Meziantou.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Meziantou.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("src/Unrelated/Unrelated.csproj", """
                <Project Sdk="Meziantou.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Unrelated/Dummy.cs", """
                namespace Unrelated;
                public class Dummy { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="src/Lib/Lib.csproj" />
                    <ProjectReference Include="src/Unrelated/Unrelated.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify only the Lib source file
        repo.CreateCommit(
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { public int Value { get; set; } }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Both Lib and App should be affected (App depends on Lib), Unrelated should not
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/Lib/Lib.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task HierarchicalTrigger_GlobalJsonInSubfolder_OnlyAffectsProjectsInSameHierarchy()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create projects in different top-level folders
        repo.CreateCommit(
            ("src/global.json", """
                {
                  "sdk": { "version": "10.0.100", "allowPrerelease": true, "rollForward": "latestMajor" }
                }
                """),
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("src/proj2/proj2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj2/Class2.cs", """
                namespace Proj2;
                public class Class2 { }
                """),
            ("tests/proj1.tests/proj1.tests.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("tests/proj1.tests/Tests.cs", """
                namespace Proj1.Tests;
                public class Tests { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                    <ProjectReference Include="src/proj2/proj2.csproj" />
                    <ProjectReference Include="tests/proj1.tests/proj1.tests.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify global.json in src/ (should only affect src/ projects)
        repo.CreateCommit(
            ("src/global.json", """
                {
                  "sdk": { "version": "10.0.200", "allowPrerelease": true, "rollForward": "latestMajor" }
                }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Only src/ projects should be affected, NOT tests/proj1.tests
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/proj1/proj1.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/proj2/proj2.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task HierarchicalTrigger_GlobalJsonAtRoot_AffectsAllProjects()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create projects in different top-level folders
        repo.CreateCommit(
            ("global.json", """
                {
                  "sdk": { "version": "10.0.100", "allowPrerelease": true, "rollForward": "latestMajor" }
                }
                """),
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("tests/proj1.tests/proj1.tests.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("tests/proj1.tests/Tests.cs", """
                namespace Proj1.Tests;
                public class Tests { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                    <ProjectReference Include="tests/proj1.tests/proj1.tests.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify root global.json (should affect ALL projects)
        repo.CreateCommit(
            ("global.json", """
                {
                  "sdk": { "version": "10.0.200", "allowPrerelease": true, "rollForward": "latestMajor" }
                }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // All projects should be affected because root-level global.json affects everything
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/proj1/proj1.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)tests/proj1.tests/proj1.tests.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task HierarchicalTrigger_NuGetConfigInSubfolder_OnlyAffectsProjectsInSameHierarchy()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create projects in different top-level folders
        repo.CreateCommit(
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("tests/proj1.tests/proj1.tests.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("tests/proj1.tests/Tests.cs", """
                namespace Proj1.Tests;
                public class Tests { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                    <ProjectReference Include="tests/proj1.tests/proj1.tests.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Add nuget.config inside src/ (should only affect src/ projects)
        repo.CreateCommit(
            ("src/nuget.config", """
                <?xml version="1.0" encoding="utf-8"?>
                <configuration>
                  <packageSources>
                    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                  </packageSources>
                </configuration>
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Only src/proj1 should be affected, NOT tests/proj1.tests
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/proj1/proj1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task CustomHierarchicalTrigger_ReplacesDefaults()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create projects in different top-level folders
        repo.CreateCommit(
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("tests/proj1.tests/proj1.tests.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("tests/proj1.tests/Tests.cs", """
                namespace Proj1.Tests;
                public class Tests { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                    <ProjectReference Include="tests/proj1.tests/proj1.tests.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Add a custom trigger file in src/
        repo.CreateCommit(
            ("src/build.lock", "locked")
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        // Use custom hierarchical trigger that matches build.lock
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--hierarchical-rebuild-trigger", "**/build.lock");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Only src/proj1 should be affected (build.lock is in src/)
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/proj1/proj1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task HierarchicalTrigger_EditorConfigInSubfolder_OnlyAffectsProjectsInSameHierarchy()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create projects in different top-level folders
        repo.CreateCommit(
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("tests/proj1.tests/proj1.tests.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("tests/proj1.tests/Tests.cs", """
                namespace Proj1.Tests;
                public class Tests { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                    <ProjectReference Include="tests/proj1.tests/proj1.tests.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Add .editorconfig inside src/ (should only affect src/ projects)
        repo.CreateCommit(
            ("src/.editorconfig", """
                root = true
                [*.cs]
                indent_size = 4
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Only src/proj1 should be affected, NOT tests/proj1.tests
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/proj1/proj1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task EditorConfigItem_TrackedAsOwnedFile()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create two projects, one with an .editorconfig next to it
        repo.CreateCommit(
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj1/.editorconfig", """
                root = true
                [*.cs]
                indent_size = 4
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("src/proj2/proj2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj2/Class2.cs", """
                namespace Proj2;
                public class Class2 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                    <ProjectReference Include="src/proj2/proj2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Change the .editorconfig next to proj1
        // MSBuild discovers this via EditorConfigFiles item → should be tracked as an owned file of proj1
        // We disable hierarchical triggers so only direct file ownership detection is tested
        repo.CreateCommit(
            ("src/proj1/.editorconfig", """
                root = true
                [*.cs]
                indent_size = 2
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Only proj1 should be affected because its .editorconfig is tracked as an EditorConfigFiles item
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/proj1/proj1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task GlobalEditorConfigItem_TrackedAsOwnedFile()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a project with a .globalconfig
        repo.CreateCommit(
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <GlobalAnalyzerConfigFiles Include="custom.globalconfig" />
                  </ItemGroup>
                </Project>
                """),
            ("src/proj1/custom.globalconfig", """
                is_global = true
                dotnet_diagnostic.CA1000.severity = warning
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("src/proj2/proj2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj2/Class2.cs", """
                namespace Proj2;
                public class Class2 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                    <ProjectReference Include="src/proj2/proj2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Change the .globalconfig
        repo.CreateCommit(
            ("src/proj1/custom.globalconfig", """
                is_global = true
                dotnet_diagnostic.CA1000.severity = error
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Only proj1 should be affected because its .globalconfig is tracked as a GlobalAnalyzerConfigFiles item
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/proj1/proj1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task WorkingTree_ModifiedFile_DetectsAffectedProject()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create two projects
        repo.CreateCommit(
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("src/proj2/proj2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj2/Class2.cs", """
                namespace Proj2;
                public class Class2 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                    <ProjectReference Include="src/proj2/proj2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Modify a file without committing (working tree change)
        repo.WriteFiles(
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { public void NewMethod() { } }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^1],
            "--working-tree");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Only proj1 should be affected because only its source file was modified
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/proj1/proj1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task WorkingTree_UntrackedFile_DetectsAffectedProject()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create two projects
        repo.CreateCommit(
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("src/proj2/proj2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj2/Class2.cs", """
                namespace Proj2;
                public class Class2 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                    <ProjectReference Include="src/proj2/proj2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Add a new untracked file to proj2 (not staged, not committed)
        repo.WriteFiles(
            ("src/proj2/NewClass.cs", """
                namespace Proj2;
                public class NewClass { }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^1],
            "--working-tree");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Only proj2 should be affected because the new untracked file is in its directory
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/proj2/proj2.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task WorkingTree_NoChanges_ProducesEmptyOutput()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create a project
        repo.CreateCommit(
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // No working tree modifications — compare HEAD against working tree
        var outputPath = repo.RepositoryPath / "output.proj";
        var stdout = await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^1],
            "--working-tree");

        Assert.Contains("No changed files detected. Skipping project graph analysis.", stdout);
        Assert.DoesNotContain("Analyzing projects using engine:", stdout);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // No projects should be affected
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup />
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task PullRequestEnvironment_UsesGitHubBaseRefForMergeBase()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("main");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        var mergeBaseCommit = repo.Commits[^1];

        repo.CreateCommit(
            ("src/App/Program.cs", """
                Console.WriteLine("pr branch");
                """)
        );
        repo.SetRemoteTrackingBranch("main", mergeBaseCommit)
            .SetDefaultRemoteBranch("main");

        var outputPath = repo.RepositoryPath / "output.proj";
        var stdout = await RunTool(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["GITHUB_ACTIONS"] = "true",
                ["GITHUB_EVENT_NAME"] = "pull_request",
                ["GITHUB_BASE_REF"] = "main",
            },
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath);

        Assert.Contains("Detected GitHub Actions pull request context, using base branch: origin/main", stdout);
        Assert.Contains($"Comparing {mergeBaseCommit} -> {repo.Commits[^1]}", stdout);
    }

    private static readonly Dictionary<string, string?> PullRequestEnvironmentVariables = new(StringComparer.Ordinal)
    {
        ["GITHUB_ACTIONS"] = "true",
        ["GITHUB_EVENT_NAME"] = "pull_request",
        ["GITHUB_BASE_REF"] = "main",
    };

    /// <summary>
    /// Creates a repository with two projects, a "main" branch that changes Other and a "feature" branch that changes App,
    /// both starting from the same base commit.
    /// </summary>
    private async Task<(RepositoryBuilder Repo, string BaseCommit, string MainCommit, string FeatureCommit)> CreateDivergedBranchesRepositoryAsync()
    {
        var repo = await CreateRepositoryAsync();
        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("base");
                """),
            ("src/Other/Other.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Other/Class1.cs", """
                public class Class1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="src/Other/Other.csproj" />
                  </ItemGroup>
                </Project>
                """));
        var baseCommit = repo.Commits[^1];

        repo.Checkout("main", baseCommit)
            .CreateCommit(("src/Other/Class1.cs", """
                public class Class1 { public int Value { get; } }
                """));
        var mainCommit = repo.Commits[^1];

        repo.Checkout("feature", baseCommit)
            .CreateCommit(("src/App/Program.cs", """
                Console.WriteLine("feature");
                """));
        var featureCommit = repo.Commits[^1];

        repo.SetRemoteTrackingBranch("main", mainCommit)
            .SetDefaultRemoteBranch("main");

        return (repo, baseCommit, mainCommit, featureCommit);
    }

    [Fact]
    public async Task PullRequestMergeCommit_ExcludesChangesOfNewerBaseBranchCommits()
    {
        var (repo, baseCommit, mainCommit, featureCommit) = await CreateDivergedBranchesRepositoryAsync();

        // Same as the refs/pull/N/merge commit checked out by GitHub Actions on pull_request events
        repo.Checkout(branchName: null, mainCommit)
            .Merge(featureCommit);
        var pullRequestMergeCommit = repo.Commits[^1];

        var outputPath = repo.RepositoryPath / "output.txt";
        var stdout = await RunTool(
            PullRequestEnvironmentVariables,
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", baseCommit);

        Assert.Contains($"Refined base commit {baseCommit} -> {mainCommit} (latest commit of origin/main merged into {pullRequestMergeCommit})", stdout);
        Assert.Contains($"Comparing {mainCommit} -> {pullRequestMergeCommit}", stdout);
        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            src/App/App.csproj
            """);
    }

    [Fact]
    public async Task PullRequestMergeCommit_RerunAfterPullRequestIsMerged_ExcludesChangesOfBaseBranch()
    {
        var (repo, baseCommit, mainCommit, featureCommit) = await CreateDivergedBranchesRepositoryAsync();

        repo.Checkout(branchName: null, mainCommit)
            .Merge(featureCommit);
        var pullRequestMergeCommit = repo.Commits[^1];

        // The pull request is merged into main, so the feature commit is now part of the base branch.
        // Use a different message so the merge commit is not identical to the pull request merge commit.
        repo.Checkout("main", mainCommit)
            .Merge(featureCommit, "Merge pull request");
        repo.SetRemoteTrackingBranch("main", repo.Commits[^1])
            .Checkout(branchName: null, pullRequestMergeCommit);

        var outputPath = repo.RepositoryPath / "output.txt";
        var stdout = await RunTool(
            PullRequestEnvironmentVariables,
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", baseCommit);

        Assert.Contains($"Comparing {mainCommit} -> {pullRequestMergeCommit}", stdout);
        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            src/App/App.csproj
            """);
    }

    [Fact]
    public async Task BaseBranchMergedIntoCurrentBranch_ExcludesChangesOfBaseBranch()
    {
        var (repo, baseCommit, mainCommit, _) = await CreateDivergedBranchesRepositoryAsync();

        // Merge main into the feature branch (e.g. to resolve conflicts), then continue working on the branch
        repo.Merge(mainCommit)
            .CreateCommit(("src/App/Program.cs", """
                Console.WriteLine("feature after merge");
                """));

        var outputPath = repo.RepositoryPath / "output.txt";
        var stdout = await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", baseCommit,
            "--base-branch", "origin/main");

        Assert.Contains($"Comparing {mainCommit} -> {repo.Commits[^1]}", stdout);
        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            src/App/App.csproj
            """);
    }

    [Fact]
    public async Task BaseBranchMergedIntoCurrentBranch_AutoDetectedBaseCommit_ExcludesChangesOfBaseBranch()
    {
        var (repo, _, mainCommit, _) = await CreateDivergedBranchesRepositoryAsync();

        repo.Merge(mainCommit);

        var outputPath = repo.RepositoryPath / "output.txt";
        var stdout = await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath);

        Assert.Contains($"Comparing {mainCommit} -> {repo.Commits[^1]}", stdout);
        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            src/App/App.csproj
            """);
    }

    [Fact]
    public async Task EmptyTreeBaseCommit_IsNotRefined()
    {
        const string EmptyTree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";
        var (repo, _, mainCommit, featureCommit) = await CreateDivergedBranchesRepositoryAsync();

        repo.Checkout(branchName: null, mainCommit)
            .Merge(featureCommit);

        var outputPath = repo.RepositoryPath / "output.txt";
        var stdout = await RunTool(
            PullRequestEnvironmentVariables,
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", EmptyTree);

        Assert.DoesNotContain("Refined base commit", stdout);
        Assert.Contains($"Comparing {EmptyTree} -> {repo.Commits[^1]}", stdout);
        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            src/App/App.csproj
            src/Other/Other.csproj
            """);
    }

    [Fact]
    public async Task PullRequestEnvironment_IgnoresBaseRefOutsidePullRequestEvents()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("main");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("src/App/Program.cs", """
                Console.WriteLine("push");
                """)
        );
        repo.SetRemoteTrackingBranch("main", repo.Commits[^2])
            .SetDefaultRemoteBranch("main");

        var outputPath = repo.RepositoryPath / "output.proj";
        var stdout = await RunTool(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["GITHUB_ACTIONS"] = "true",
                ["GITHUB_EVENT_NAME"] = "push",
                ["GITHUB_BASE_REF"] = "main",
            },
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath);

        Assert.Contains("Auto-detected base branch: origin/main", stdout);
        Assert.DoesNotContain("Detected GitHub Actions pull request context", stdout);
    }

    [Fact]
    public async Task TraversalWithGlobbing_ProjectsDiscoveredAndIncluded()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create two projects and a traversal that uses a glob pattern
        repo.CreateCommit(
            ("src/App1/App1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App1/Program.cs", """
                Console.WriteLine("App1");
                """),
            ("src/App2/App2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App2/Program.cs", """
                Console.WriteLine("App2");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/**/*.*proj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Only modify App1
        repo.CreateCommit(
            ("src/App1/Program.cs", """
                Console.WriteLine("App1 modified");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App1/App1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task TraversalWithIncludeAndRemove_RemovedProjectExcluded()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Create three projects and a traversal that includes all then removes one
        repo.CreateCommit(
            ("src/App1/App1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App1/Program.cs", """
                Console.WriteLine("App1");
                """),
            ("src/App2/App2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App2/Program.cs", """
                Console.WriteLine("App2");
                """),
            ("src/Excluded/Excluded.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Excluded/Program.cs", """
                Console.WriteLine("Excluded");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/**/*.*proj" />
                    <ProjectReference Remove="src/Excluded/Excluded.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify all three projects
        repo.CreateCommit(
            ("src/App1/Program.cs", """
                Console.WriteLine("App1 modified");
                """),
            ("src/App2/Program.cs", """
                Console.WriteLine("App2 modified");
                """),
            ("src/Excluded/Program.cs", """
                Console.WriteLine("Excluded modified");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        // Excluded.csproj should NOT appear because it was removed from ProjectReference
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App1/App1.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App2/App2.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task ProjectBundle_ChangedProjectIncludesBundledProject()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/B/B.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/B/Class1.cs", """
                namespace B;
                public class Class1 { }
                """),
            ("src/C/C.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/C/Class1.cs", """
                namespace C;
                public class Class1 { }
                """),
            ("src/U/U.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/U/Class1.cs", """
                namespace U;
                public class Class1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/B/B.csproj" />
                    <ProjectReference Include="src/C/C.csproj" />
                    <ProjectReference Include="src/U/U.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("src/B/Class1.cs", """
                namespace B;
                public class Class1 { public int Value { get; set; } }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--project-bundle", "src/B/B.csproj,src/C/C.csproj");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/B/B.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/C/C.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task ProjectBundle_IsSymmetric()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/B/B.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/B/Class1.cs", """
                namespace B;
                public class Class1 { }
                """),
            ("src/C/C.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/C/Class1.cs", """
                namespace C;
                public class Class1 { }
                """),
            ("src/U/U.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/U/Class1.cs", """
                namespace U;
                public class Class1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/B/B.csproj" />
                    <ProjectReference Include="src/C/C.csproj" />
                    <ProjectReference Include="src/U/U.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("src/C/Class1.cs", """
                namespace C;
                public class Class1 { public int Value { get; set; } }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--project-bundle", "src/B/B.csproj,src/C/C.csproj");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/B/B.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/C/C.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task ProjectBundle_AddedProjectPropagatesToDependents()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/B/B.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/B/Class1.cs", """
                namespace B;
                public class Class1 { }
                """),
            ("src/C/C.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/C/Class1.cs", """
                namespace C;
                public class Class1 { }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../B/B.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/B/B.csproj" />
                    <ProjectReference Include="src/C/C.csproj" />
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("src/C/Class1.cs", """
                namespace C;
                public class Class1 { public int Value { get; set; } }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--project-bundle", "src/B/B.csproj,src/C/C.csproj");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/App/App.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/B/B.csproj" />
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/C/C.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task ProjectBundle_InvalidProjectPath_FailsWithClearError()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/B/B.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/B/Class1.cs", """
                namespace B;
                public class Class1 { }
                """),
            ("src/C/C.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/C/Class1.cs", """
                namespace C;
                public class Class1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/B/B.csproj" />
                    <ProjectReference Include="src/C/C.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("src/B/Class1.cs", """
                namespace B;
                public class Class1 { public int Value { get; set; } }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        var result = await ToolRunner.RunToolRawAsync(
            output,
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--project-bundle", "src/B/B.csproj,src/Missing/Missing.csproj");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("not present in the input project set", result.Stderr + result.Stdout);
    }
    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task DeltaBuildItems_CustomItemType_TrackedAsOwnedFile(string engine)
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: proj1 declares a custom item type through DeltaBuildItems, proj2 does not
        // The referenced file lives outside the project folder so the default None glob doesn't own it
        repo.CreateCommit(
            ("global.json", """
                {
                  "msbuild-sdks": {
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("shared/schema.graphql", """
                type Query { value: String }
                """),
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <DeltaBuildItems Include="MyCustomFiles" />
                    <MyCustomFiles Include="../../shared/schema.graphql" />
                  </ItemGroup>
                </Project>
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("src/proj2/proj2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj2/Class2.cs", """
                namespace Proj2;
                public class Class2 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                    <ProjectReference Include="src/proj2/proj2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Change the file owned through the custom item type
        repo.CreateCommit(
            ("shared/schema.graphql", """
                type Query { value: String, other: Int }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine,
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/proj1/proj1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task DeltaBuildItems_CustomItemTypeNotDeclared_FileNotTracked()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: Same as DeltaBuildItems_CustomItemType_TrackedAsOwnedFile but without DeltaBuildItems
        repo.CreateCommit(
            ("shared/schema.graphql", """
                type Query { value: String }
                """),
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <MyCustomFiles Include="../../shared/schema.graphql" />
                  </ItemGroup>
                </Project>
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Change the file referenced by the undeclared item type
        repo.CreateCommit(
            ("shared/schema.graphql", """
                type Query { value: String, other: Int }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup />
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task DeltaBuildIncludeFile_TrackedAsOwnedFile(string engine)
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: proj1 declares an extra owned file outside its own folder
        repo.CreateCommit(
            ("global.json", """
                {
                  "msbuild-sdks": {
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("shared/notes.txt", """
                initial
                """),
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <DeltaBuildIncludeFile Include="../../shared/notes.txt" />
                  </ItemGroup>
                </Project>
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("src/proj2/proj2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj2/Class2.cs", """
                namespace Proj2;
                public class Class2 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                    <ProjectReference Include="src/proj2/proj2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Change the explicitly declared file
        repo.CreateCommit(
            ("shared/notes.txt", """
                updated
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine,
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/proj1/proj1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Fact]
    public async Task DeltaBuildItemsIncludeDefaults_False_DefaultItemTypesNotTracked()
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: The project opts out of the built-in item types, so Program.cs is not an owned file
        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                    <DeltaBuildItemsIncludeDefaults>false</DeltaBuildItemsIncludeDefaults>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("Hello");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Modify the source file
        repo.CreateCommit(
            ("src/App/Program.cs", """
                Console.WriteLine("Hello, World!");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup />
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task DeltaBuildExcludeFile_NotTrackedAsOwnedFile(string engine)
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: proj1 excludes a source file that MSBuild and Roslyn would otherwise own
        repo.CreateCommit(
            ("global.json", """
                {
                  "msbuild-sdks": {
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <DeltaBuildExcludeFile Include="Generated.cs" />
                  </ItemGroup>
                </Project>
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("src/proj1/Generated.cs", """
                namespace Proj1;
                public partial class Generated { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Change the excluded file
        repo.CreateCommit(
            ("src/proj1/Generated.cs", """
                namespace Proj1;
                public partial class Generated { public int Value => 1; }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine,
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup />
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task ProtobufItem_TrackedAsOwnedFile(string engine)
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: proj1 owns a .proto file outside its folder through the built-in Protobuf item type
        repo.CreateCommit(
            ("global.json", """
                {
                  "msbuild-sdks": {
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("shared/service.proto", """
                syntax = "proto3";
                message Request { string id = 1; }
                """),
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <Protobuf Include="../../shared/service.proto" />
                  </ItemGroup>
                </Project>
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("src/proj2/proj2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj2/Class2.cs", """
                namespace Proj2;
                public class Class2 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                    <ProjectReference Include="src/proj2/proj2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Change the .proto file
        repo.CreateCommit(
            ("shared/service.proto", """
                syntax = "proto3";
                message Request { string id = 1; int32 count = 2; }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine,
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/proj1/proj1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task MauiXamlItem_TrackedAsOwnedFile(string engine)
    {
        var repo = await CreateRepositoryAsync();

        // Commit 1: proj1 owns a XAML file outside its folder through the built-in MauiXaml item type.
        // MAUI removes **/*.xaml from the default None items, so MauiXaml is the only item type tracking them.
        repo.CreateCommit(
            ("global.json", """
                {
                  "msbuild-sdks": {
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("shared/Styles.xaml", """
                <Style xmlns="http://schemas.microsoft.com/dotnet/2021/maui" TargetType="Label" />
                """),
            ("src/proj1/proj1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <MauiXaml Include="../../shared/Styles.xaml" />
                  </ItemGroup>
                </Project>
                """),
            ("src/proj1/Class1.cs", """
                namespace Proj1;
                public class Class1 { }
                """),
            ("src/proj2/proj2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/proj2/Class2.cs", """
                namespace Proj2;
                public class Class2 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/proj1/proj1.csproj" />
                    <ProjectReference Include="src/proj2/proj2.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        // Commit 2: Change the XAML file
        repo.CreateCommit(
            ("shared/Styles.xaml", """
                <Style xmlns="http://schemas.microsoft.com/dotnet/2021/maui" TargetType="Button" />
                """)
        );

        var outputPath = repo.RepositoryPath / "output.proj";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine,
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            <Project Sdk="Microsoft.Build.Traversal">
              <PropertyGroup>
                <IsTraversal>true</IsTraversal>
              </PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.before.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.before.proj')" />
              <ItemGroup>
                <ProjectReference Include="$(MSBuildThisFileDirectory)src/proj1/proj1.csproj" />
              </ItemGroup>
              <Import Project="$(MSBuildThisFileDirectory)output.after.proj" Condition="Exists('$(MSBuildThisFileDirectory)output.after.proj')" />
            </Project>
            """);
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task Where_OnlyIncludesProjectsMatchingCondition(string engine)
    {
        var repo = await CreateRepositoryAsync();

        // Lib is not published with Native AOT, but its change must still propagate to App
        repo.CreateCommit(
            ("global.json", """
                {
                  "msbuild-sdks": {
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("src/Lib/Lib.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                    <PublishAot>true</PublishAot>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("src/Tool/Tool.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/Tool/Program.cs", """
                Console.WriteLine("Tool");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/Lib/Lib.csproj" />
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="src/Tool/Tool.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { public int Value => 42; }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.txt";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine,
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults",
            "--where", "$(PublishAot) == true");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            src/App/App.csproj
            """);
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task Where_MultiTargeting_MatchesWhenAnyTargetFrameworkMatches(string engine)
    {
        var repo = await CreateRepositoryAsync();

        // App sets PublishAot for a single target framework, Tool never sets it
        repo.CreateCommit(
            ("global.json", """
                {
                  "msbuild-sdks": {
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFrameworks>net9.0;net10.0</TargetFrameworks>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <PropertyGroup Condition="'$(TargetFramework)' == 'net10.0'">
                    <PublishAot>true</PublishAot>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("src/Tool/Tool.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFrameworks>net9.0;net10.0</TargetFrameworks>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Tool/Program.cs", """
                Console.WriteLine("Tool");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="src/Tool/Tool.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("src/App/Program.cs", """
                Console.WriteLine("App v2");
                """),
            ("src/Tool/Program.cs", """
                Console.WriteLine("Tool v2");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.txt";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine,
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults",
            "--where", "$(PublishAot) == true");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            src/App/App.csproj
            """);
    }

    [Fact]
    public async Task FullRebuildTrigger_WithWhere_IncludesOnlyMatchingProjects()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("eng/build.ps1", """
                Write-Host "build v1"
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                    <PublishAot>true</PublishAot>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("src/Tool/Tool.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Tool/Program.cs", """
                Console.WriteLine("Tool");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="src/Tool/Tool.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("eng/build.ps1", """
                Write-Host "build v2"
                """)
        );

        var outputPath = repo.RepositoryPath / "output.txt";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--full-rebuild-trigger", "eng/**/*",
            "--where", "$(PublishAot) == true");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            src/App/App.csproj
            """);
    }

    [Fact]
    public async Task Where_WithTestProjectsOnly_RequiresBoth()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("eng/build.ps1", """
                Write-Host "build v1"
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                    <PublishAot>true</PublishAot>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("tests/Aot.Tests/Aot.Tests.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                    <IsTestProject>true</IsTestProject>
                    <PublishAot>true</PublishAot>
                  </PropertyGroup>
                </Project>
                """),
            ("tests/Aot.Tests/Program.cs", """
                Console.WriteLine("Aot.Tests");
                """),
            ("tests/Jit.Tests/Jit.Tests.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <IsTestProject>true</IsTestProject>
                  </PropertyGroup>
                </Project>
                """),
            ("tests/Jit.Tests/Test1.cs", """
                namespace Jit.Tests;
                public class Test1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="tests/Aot.Tests/Aot.Tests.csproj" />
                    <ProjectReference Include="tests/Jit.Tests/Jit.Tests.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("src/App/Program.cs", """
                Console.WriteLine("App v2");
                """),
            ("tests/Aot.Tests/Program.cs", """
                Console.WriteLine("Aot.Tests v2");
                """),
            ("tests/Jit.Tests/Test1.cs", """
                namespace Jit.Tests;
                public class Test1 { public int Value => 42; }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.txt";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--test-projects-only",
            "--where", "$(PublishAot) == true");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            tests/Aot.Tests/Aot.Tests.csproj
            """);
    }

    [Fact]
    public async Task Where_NumericComparison_UsesEvaluatedPropertyValues()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/A/A.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <ApiLevel>1</ApiLevel>
                  </PropertyGroup>
                </Project>
                """),
            ("src/A/Class1.cs", """
                namespace A;
                public class Class1 { }
                """),
            ("src/B/B.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <ApiLevel>3</ApiLevel>
                  </PropertyGroup>
                </Project>
                """),
            ("src/B/Class1.cs", """
                namespace B;
                public class Class1 { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/A/A.csproj" />
                    <ProjectReference Include="src/B/B.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("src/A/Class1.cs", """
                namespace A;
                public class Class1 { public int Value => 42; }
                """),
            ("src/B/Class1.cs", """
                namespace B;
                public class Class1 { public int Value => 42; }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.txt";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--where", "$(ApiLevel) >= 2");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content.Trim(), """
            src/B/B.csproj
            """);
    }

    [Fact]
    public async Task Where_InvalidCondition_Fails()
    {
        var repo = await CreateRepositoryAsync();

        repo.CreateCommit(
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        repo.CreateCommit(
            ("src/App/Program.cs", """
                Console.WriteLine("App v2");
                """)
        );

        var outputPath = repo.RepositoryPath / "output.txt";
        var result = await ToolRunner.RunToolRawAsync(
            output,
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--where", "$(PublishAot) ==");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("The --where condition '$(PublishAot) ==' is invalid", result.Stderr + result.Stdout);
        Assert.False(File.Exists(outputPath));
    }

    private static string CreateDirectoryPackagesProps(string packageAVersion = "1.0.0", string properties = "", string items = "")
    {
        return $"""
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>{properties}
              </PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="PkgA" Version="{packageAVersion}" />
                <PackageVersion Include="PkgB" Version="1.0.0" />{items}
              </ItemGroup>
              <ItemGroup Condition="'$(TargetFramework)' == 'net9.0'">
                <PackageVersion Include="PkgC" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """;
    }

    /// <summary>
    /// Creates a repository using Central Package Management with the following projects:
    /// Lib1 references PkgA, App1 references Lib1, App2 references PkgB, App3 has no package,
    /// and Multi references PkgC for net9.0 only.
    /// </summary>
    private async Task<RepositoryBuilder> CreateCentralPackageManagementRepositoryAsync(string properties = "")
    {
        var repo = await CreateRepositoryAsync();
        repo.CreateCommit(
            ("global.json", """
                {
                  "msbuild-sdks": {
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("Directory.Packages.props", CreateDirectoryPackagesProps(properties: properties)),
            ("src/Lib1/Lib1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="PkgA" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App1/App1.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Lib1/Lib1.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App2/App2.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="PkgB" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App3/App3.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Multi/Multi.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFrameworks>net10.0;net9.0</TargetFrameworks>
                  </PropertyGroup>
                  <ItemGroup Condition="'$(TargetFramework)' == 'net9.0'">
                    <PackageReference Include="PkgC" />
                  </ItemGroup>
                </Project>
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/Lib1/Lib1.csproj" />
                    <ProjectReference Include="src/App1/App1.csproj" />
                    <ProjectReference Include="src/App2/App2.csproj" />
                    <ProjectReference Include="src/App3/App3.csproj" />
                    <ProjectReference Include="src/Multi/Multi.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        return repo;
    }

    private async Task<string> RunCentralPackageManagementTool(RepositoryBuilder repo, params string[] additionalArguments)
    {
        var outputPath = repo.RepositoryPath / "output.txt";
        var stdout = await RunTool(
        [
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            .. additionalArguments,
        ]);

        output.WriteLine(stdout);
        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        return content.Trim();
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task CentralPackageManagement_PackageVersionChanged_OnlyProjectsUsingThePackageIncluded(string engine)
    {
        var repo = await CreateCentralPackageManagementRepositoryAsync();
        repo.CreateCommit(("Directory.Packages.props", CreateDirectoryPackagesProps(packageAVersion: "2.0.0")));

        var content = await RunCentralPackageManagementTool(repo,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine);

        // Lib1 references PkgA, and App1 depends on Lib1
        InlineSnapshot.Validate(content, """
            src/App1/App1.csproj
            src/Lib1/Lib1.csproj
            """);
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task CentralPackageManagement_PackageReferencedForOneTargetFramework_ProjectIncluded(string engine)
    {
        var repo = await CreateCentralPackageManagementRepositoryAsync();
        repo.CreateCommit(("Directory.Packages.props", CreateDirectoryPackagesProps().Replace("""<PackageVersion Include="PkgC" Version="1.0.0" />""", """<PackageVersion Include="PkgC" Version="2.0.0" />""", StringComparison.Ordinal)));

        var content = await RunCentralPackageManagementTool(repo,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine);

        InlineSnapshot.Validate(content, """
            src/Multi/Multi.csproj
            """);
    }

    [Fact]
    public async Task CentralPackageManagement_UnusedPackageVersionAdded_NoProjectIncluded()
    {
        var repo = await CreateCentralPackageManagementRepositoryAsync();
        repo.CreateCommit(("Directory.Packages.props", CreateDirectoryPackagesProps(items: """

                <!-- New package -->
                <PackageVersion Include="PkgD" Version="1.0.0" />
            """)));

        var content = await RunCentralPackageManagementTool(repo,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        Assert.Equal("", content);
    }

    [Fact]
    public async Task CentralPackageManagement_PropertyChanged_AllProjectsIncluded()
    {
        var repo = await CreateCentralPackageManagementRepositoryAsync();
        repo.CreateCommit(("Directory.Packages.props", CreateDirectoryPackagesProps(packageAVersion: "2.0.0", properties: """

                <LangVersion>latest</LangVersion>
            """)));

        var content = await RunCentralPackageManagementTool(repo,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        InlineSnapshot.Validate(content, """
            src/App1/App1.csproj
            src/App2/App2.csproj
            src/App3/App3.csproj
            src/Lib1/Lib1.csproj
            src/Multi/Multi.csproj
            """);
    }

    [Fact]
    public async Task CentralPackageManagement_GlobalPackageReferenceAdded_AllProjectsIncluded()
    {
        var repo = await CreateCentralPackageManagementRepositoryAsync();
        repo.CreateCommit(("Directory.Packages.props", CreateDirectoryPackagesProps(items: """

                <GlobalPackageReference Include="PkgD" Version="1.0.0" />
            """)));

        var content = await RunCentralPackageManagementTool(repo,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        InlineSnapshot.Validate(content, """
            src/App1/App1.csproj
            src/App2/App2.csproj
            src/App3/App3.csproj
            src/Lib1/Lib1.csproj
            src/Multi/Multi.csproj
            """);
    }

    [Fact]
    public async Task CentralPackageManagement_TransitivePinningWithoutAssetsFile_AllProjectsIncluded()
    {
        var pinning = """

                <CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>
            """;
        var repo = await CreateCentralPackageManagementRepositoryAsync(pinning);
        repo.CreateCommit(("Directory.Packages.props", CreateDirectoryPackagesProps(packageAVersion: "2.0.0", properties: pinning)));

        var content = await RunCentralPackageManagementTool(repo,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        InlineSnapshot.Validate(content, """
            src/App1/App1.csproj
            src/App2/App2.csproj
            src/App3/App3.csproj
            src/Lib1/Lib1.csproj
            src/Multi/Multi.csproj
            """);
    }

    [Fact]
    public async Task CentralPackageManagement_TransitivePinningWithAssetsFile_ProjectsUsingThePackageTransitivelyIncluded()
    {
        var pinning = """

                <CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>
            """;
        var repo = await CreateCentralPackageManagementRepositoryAsync(pinning);
        repo.CreateCommit(("Directory.Packages.props", CreateDirectoryPackagesProps(packageAVersion: "2.0.0", properties: pinning)));

        // Simulate a NuGet restore: App2 gets PkgA transitively from PkgB, App3 and Multi don't use PkgA
        repo.WriteFiles(
            ("src/App2/obj/project.assets.json", """
                {
                  "version": 3,
                  "libraries": {
                    "PkgA/2.0.0": { "type": "package" },
                    "PkgB/1.0.0": { "type": "package" }
                  }
                }
                """),
            ("src/App3/obj/project.assets.json", """
                {
                  "version": 3,
                  "libraries": {}
                }
                """),
            ("src/Multi/obj/project.assets.json", """
                {
                  "version": 3,
                  "libraries": {
                    "PkgC/1.0.0": { "type": "package" },
                    "Lib0/1.0.0": { "type": "project" }
                  }
                }
                """));

        var content = await RunCentralPackageManagementTool(repo,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        InlineSnapshot.Validate(content, """
            src/App1/App1.csproj
            src/App2/App2.csproj
            src/Lib1/Lib1.csproj
            """);

        // An assets file older than Directory.Packages.props may not reflect the current dependencies
        File.SetLastWriteTimeUtc(repo.RepositoryPath / "src/App3/obj/project.assets.json", new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        content = await RunCentralPackageManagementTool(repo,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        InlineSnapshot.Validate(content, """
            src/App1/App1.csproj
            src/App2/App2.csproj
            src/App3/App3.csproj
            src/Lib1/Lib1.csproj
            """);
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task CentralPackageManagement_TransitivePinningWithLockFile_ProjectsUsingThePackageTransitivelyIncluded(string engine)
    {
        var pinning = """

                <CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>
            """;
        var repo = await CreateCentralPackageManagementRepositoryAsync(pinning);

        // App2 gets PkgA transitively from PkgB, App3 has a project named like the package, and Multi doesn't use PkgA.
        // packages.<project name>.lock.json has priority over packages.lock.json.
        repo.CreateCommit(
            ("src/App2/packages.lock.json", """
                {
                  "version": 2,
                  "dependencies": {
                    "net10.0": {
                      "PkgB": { "type": "Direct", "requested": "[1.0.0, )", "resolved": "1.0.0", "dependencies": { "PkgA": "1.0.0" } },
                      "PkgA": { "type": "CentralTransitive", "requested": "[1.0.0, )", "resolved": "1.0.0" }
                    }
                  }
                }
                """),
            ("src/App3/packages.lock.json", """
                {
                  "version": 2,
                  "dependencies": {
                    "net10.0": {
                      "pkga": { "type": "Project" }
                    }
                  }
                }
                """),
            ("src/Multi/packages.lock.json", "invalid"),
            ("src/Multi/packages.Multi.lock.json", """
                {
                  "version": 2,
                  "dependencies": {
                    "net10.0": {},
                    "net9.0": {
                      "PkgC": { "type": "Direct", "requested": "[1.0.0, )", "resolved": "1.0.0" }
                    }
                  }
                }
                """));
        repo.CreateCommit(("Directory.Packages.props", CreateDirectoryPackagesProps(packageAVersion: "2.0.0", properties: pinning)));

        var content = await RunCentralPackageManagementTool(repo,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine);

        InlineSnapshot.Validate(content, """
            src/App1/App1.csproj
            src/App2/App2.csproj
            src/Lib1/Lib1.csproj
            """);
    }

    [Fact]
    public async Task CentralPackageManagement_TransitivePinningWithInvalidLockFile_AllProjectsIncluded()
    {
        var pinning = """

                <CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>
            """;
        var repo = await CreateCentralPackageManagementRepositoryAsync(pinning);
        repo.CreateCommit(
            ("src/App2/packages.lock.json", "invalid"),
            ("src/App3/packages.lock.json", """{ "version": 2 }"""),
            ("src/Multi/packages.lock.json", "[]"));
        repo.CreateCommit(("Directory.Packages.props", CreateDirectoryPackagesProps(packageAVersion: "2.0.0", properties: pinning)));

        var content = await RunCentralPackageManagementTool(repo,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        InlineSnapshot.Validate(content, """
            src/App1/App1.csproj
            src/App2/App2.csproj
            src/App3/App3.csproj
            src/Lib1/Lib1.csproj
            src/Multi/Multi.csproj
            """);
    }

    [Fact]
    public async Task CentralPackageManagement_TransitivePinningWithCustomLockFilePath_ProjectIncludedWhenLockFileChanged()
    {
        var pinning = """

                <CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>
                <NuGetLockFilePath>$(MSBuildThisFileDirectory)locks/$(MSBuildProjectName).json</NuGetLockFilePath>
            """;
        var emptyLockFile = """{ "version": 2, "dependencies": { "net10.0": {} } }""";
        var repo = await CreateCentralPackageManagementRepositoryAsync(pinning);
        repo.CreateCommit(
            ("locks/App2.json", emptyLockFile),
            ("locks/App3.json", """{ "version": 2, "dependencies": { "net10.0": { "PkgA": { "type": "Transitive", "resolved": "1.0.0" } } } }"""),
            ("locks/Multi.json", emptyLockFile));

        // App3 doesn't use PkgA anymore
        repo.CreateCommit(
            ("Directory.Packages.props", CreateDirectoryPackagesProps(packageAVersion: "2.0.0", properties: pinning)),
            ("locks/App3.json", emptyLockFile));

        var content = await RunCentralPackageManagementTool(repo,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        InlineSnapshot.Validate(content, """
            src/App1/App1.csproj
            src/App3/App3.csproj
            src/Lib1/Lib1.csproj
            """);
    }

    private const string TransitivePinningProperty = """

                <CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>
        """;

    /// <summary>
    /// Creates the repository of <see cref="CreateCentralPackageManagementRepositoryAsync"/> with a local NuGet feed, where PkgB depends on PkgA.
    /// The last commit updates PkgA, so App2 is affected through a transitive package.
    /// </summary>
    private async Task<RepositoryBuilder> CreateRestorableRepositoryAsync(string properties = TransitivePinningProperty)
    {
        var repo = await CreateCentralPackageManagementRepositoryAsync(properties);
        repo.CreateCommit(
            (".gitignore", "obj/"),
            ("nuget.config", """
                <configuration>
                  <config>
                    <add key="globalPackagesFolder" value=".packages" />
                  </config>
                  <packageSources>
                    <clear />
                    <add key="local" value="feed" />
                    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="local">
                      <package pattern="Pkg*" />
                    </packageSource>
                    <packageSource key="nuget.org">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """));
        repo.CreateCommit(("Directory.Packages.props", CreateDirectoryPackagesProps(packageAVersion: "2.0.0", properties: properties)));

        var feed = repo.RepositoryPath / "feed";
        Directory.CreateDirectory(feed);
        CreatePackage(feed, "PkgA", "1.0.0");
        CreatePackage(feed, "PkgA", "2.0.0");
        CreatePackage(feed, "PkgB", "1.0.0", """<dependency id="PkgA" version="1.0.0" />""");
        CreatePackage(feed, "PkgC", "1.0.0");
        return repo;
    }

    private static void CreatePackage(FullPath feed, string id, string version, string dependencies = "")
    {
        using var archive = ZipFile.Open(feed / $"{id}.{version}.nupkg", ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry($"{id}.nuspec").Open()))
        {
            writer.Write($"""
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>{id}</id>
                    <version>{version}</version>
                    <authors>Test</authors>
                    <description>Test</description>
                    <dependencies>
                      <group targetFramework="netstandard2.0">{dependencies}</group>
                    </dependencies>
                  </metadata>
                </package>
                """);
        }

        archive.CreateEntry("lib/netstandard2.0/_._");
    }

    private async Task<(string Content, string Log)> RunRestoreIfNeededTool(RepositoryBuilder repo, params string[] additionalArguments)
    {
        var outputPath = repo.RepositoryPath / "output.txt";
        var stdout = await RunTool(
        [
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--restore-if-needed",
            .. additionalArguments,
        ]);

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        return (content.Trim(), stdout);
    }

    private static string[] GetRestoredProjects(RepositoryBuilder repo)
    {
        return Directory.GetFiles(repo.RepositoryPath / "src", "project.assets.json", SearchOption.AllDirectories)
            .Select(path => Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path)))!)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task RestoreIfNeeded_MissingAssetsFiles_OnlyProjectsUsingThePackageIncluded(string engine)
    {
        var repo = await CreateRestorableRepositoryAsync();

        var (content, log) = await RunRestoreIfNeededTool(repo, "--engine", engine);

        InlineSnapshot.Validate(content, """
            src/App1/App1.csproj
            src/App2/App2.csproj
            src/Lib1/Lib1.csproj
            """);
        Assert.Contains("because transitive package 'PkgA' changed in 'Directory.Packages.props'", log, StringComparison.Ordinal);

        // Lib1 references PkgA directly and App1 depends on Lib1, so their transitive packages are not needed
        Assert.Equal(["App2", "App3", "Multi"], GetRestoredProjects(repo));
        Assert.Equal(1, CountOccurrences(log, "to find their transitive packages"));
    }

    [Fact]
    public async Task RestoreIfNeeded_OnlyProjectsRequiringItAreRestored()
    {
        var repo = await CreateRestorableRepositoryAsync();

        // The lock file is enough to know the packages of App2, and Multi is not part of the output
        repo.WriteFiles(("src/App2/packages.lock.json", """
            {
              "version": 2,
              "dependencies": {
                "net10.0": {
                  "PkgA": { "type": "CentralTransitive", "resolved": "1.0.0" },
                  "PkgB": { "type": "Direct", "resolved": "1.0.0" }
                }
              }
            }
            """));

        var (content, _) = await RunRestoreIfNeededTool(repo, "--engine", "StaticGraph", "--include", "src/App2/*", "--include", "src/App3/*");

        InlineSnapshot.Validate(content, """
            src/App2/App2.csproj
            """);
        Assert.Equal(["App3"], GetRestoredProjects(repo));
    }

    [Fact]
    public async Task RestoreIfNeeded_UpToDateAssetsFilesWithOldTimestamp_AreUsedAfterRestore()
    {
        var repo = await CreateRestorableRepositoryAsync();
        await RunRestoreIfNeededTool(repo);

        // The second restore has nothing to do, so NuGet may not update the assets file
        File.SetLastWriteTimeUtc(repo.RepositoryPath / "src/App3/obj/project.assets.json", new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var (content, log) = await RunRestoreIfNeededTool(repo);

        InlineSnapshot.Validate(content, """
            src/App1/App1.csproj
            src/App2/App2.csproj
            src/Lib1/Lib1.csproj
            """);
        Assert.Contains("Restoring 1 project(s)", log, StringComparison.Ordinal);

        // Nothing is restored when the assets files are up to date
        File.SetLastWriteTimeUtc(repo.RepositoryPath / "src/App3/obj/project.assets.json", DateTime.UtcNow);
        (_, log) = await RunRestoreIfNeededTool(repo);
        Assert.DoesNotContain("Restoring", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RestoreIfNeeded_TransitivePinningDisabled_NothingRestored()
    {
        var repo = await CreateRestorableRepositoryAsync(properties: "");

        var (content, log) = await RunRestoreIfNeededTool(repo);

        InlineSnapshot.Validate(content, """
            src/App1/App1.csproj
            src/Lib1/Lib1.csproj
            """);
        Assert.DoesNotContain("Restoring", log, StringComparison.Ordinal);
        Assert.Empty(GetRestoredProjects(repo));
    }

    [Fact]
    public async Task RestoreIfNeeded_PackageVersionsNotChanged_NothingRestored()
    {
        var repo = await CreateRestorableRepositoryAsync();
        repo.CreateCommit(("src/App3/Class1.cs", "class Class1 { }"));

        var (content, log) = await RunRestoreIfNeededTool(repo);

        InlineSnapshot.Validate(content, """
            src/App3/App3.csproj
            """);
        Assert.DoesNotContain("Restoring", log, StringComparison.Ordinal);
        Assert.Empty(GetRestoredProjects(repo));
    }

    [Fact]
    public async Task RestoreIfNeeded_RestoreFails_ProjectsIncluded()
    {
        var repo = await CreateRestorableRepositoryAsync();
        File.Delete(repo.RepositoryPath / "feed/PkgB.1.0.0.nupkg");

        var (content, log) = await RunRestoreIfNeededTool(repo);

        InlineSnapshot.Validate(content, """
            src/App1/App1.csproj
            src/App2/App2.csproj
            src/App3/App3.csproj
            src/Lib1/Lib1.csproj
            src/Multi/Multi.csproj
            """);
        Assert.Contains("Warning: NuGet restore failed", log, StringComparison.Ordinal);
        Assert.Contains("PkgB", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RestoreIfNeeded_MultipleOutputs_ProjectsRestoredOnce()
    {
        var repo = await CreateRestorableRepositoryAsync();
        var configPath = repo.RepositoryPath / "outputs.json";
        await File.WriteAllTextAsync(configPath, """{ "outputs": [ { "output": "a.txt" }, { "output": "b.txt" } ] }""", TestContext.Current.CancellationToken);

        var log = await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--outputs", configPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--restore-if-needed");

        Assert.Equal(1, CountOccurrences(log, "to find their transitive packages"));
        var firstOutput = await File.ReadAllTextAsync(repo.RepositoryPath / "a.txt", TestContext.Current.CancellationToken);
        var secondOutput = await File.ReadAllTextAsync(repo.RepositoryPath / "b.txt", TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(firstOutput.Trim(), """
            src/App1/App1.csproj
            src/App2/App2.csproj
            src/Lib1/Lib1.csproj
            """);
        Assert.Equal(firstOutput, secondOutput);
    }

    [Fact]
    public async Task CentralPackageManagement_WorkingTree_PackageVersionChanged_OnlyProjectsUsingThePackageIncluded()
    {
        var repo = await CreateCentralPackageManagementRepositoryAsync();
        repo.WriteFiles(("Directory.Packages.props", CreateDirectoryPackagesProps(packageAVersion: "2.0.0")));

        var content = await RunCentralPackageManagementTool(repo,
            "--base-commit", repo.Commits[^1],
            "--working-tree");

        InlineSnapshot.Validate(content, """
            src/App1/App1.csproj
            src/Lib1/Lib1.csproj
            """);
    }

    /// <summary>
    /// Creates a repository where the version of PkgA depends on the PkgAVersion property of the projects:
    /// Default doesn't set it, Old sets it to 1, and App references Old.
    /// </summary>
    private async Task<RepositoryBuilder> CreateConditionalPackageVersionsRepositoryAsync(string packageVersions)
    {
        var repo = await CreateRepositoryAsync();
        repo.CreateCommit(
            ("global.json", """
                {
                  "msbuild-sdks": {
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("Directory.Packages.props", CreateConditionalDirectoryPackagesProps(packageVersions)),
            ("src/Default/Default.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFrameworks>net10.0;net9.0</TargetFrameworks>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="PkgA" />
                  </ItemGroup>
                </Project>
                """),
            ("src/Old/Old.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <PkgAVersion>1</PkgAVersion>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="PkgA" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Old/Old.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/Default/Default.csproj" />
                    <ProjectReference Include="src/Old/Old.csproj" />
                    <ProjectReference Include="src/App/App.csproj" />
                  </ItemGroup>
                </Project>
                """)
        );

        return repo;
    }

    private static string CreateConditionalDirectoryPackagesProps(string packageVersions)
    {
        return $"""
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
              </PropertyGroup>
            {packageVersions}
            </Project>
            """;
    }

    private const string ConditionalPackageVersions = """
          <ItemGroup Condition="'$(PkgAVersion)' == ''">
            <PackageVersion Include="PkgA" Version="3.0.0" />
          </ItemGroup>
          <ItemGroup Condition="'$(PkgAVersion)' == '1'">
            <PackageVersion Include="PkgA" Version="1.0.0" />
          </ItemGroup>
        """;

    [Theory]
    [InlineData("MSBuild", "3.0.0", "src/Default/Default.csproj")]
    [InlineData("RoslynWorkspace", "3.0.0", "src/Default/Default.csproj")]
    [InlineData("StaticGraph", "3.0.0", "src/Default/Default.csproj")]
    [InlineData("MSBuild", "1.0.0", "src/App/App.csproj;src/Old/Old.csproj")]
    [InlineData("RoslynWorkspace", "1.0.0", "src/App/App.csproj;src/Old/Old.csproj")]
    [InlineData("StaticGraph", "1.0.0", "src/App/App.csproj;src/Old/Old.csproj")]
    public async Task CentralPackageManagement_ConditionalPackageVersionChanged_OnlyProjectsUsingThisVersionIncluded(string engine, string changedVersion, string expectedProjects)
    {
        var repo = await CreateConditionalPackageVersionsRepositoryAsync(ConditionalPackageVersions);
        repo.CreateCommit(("Directory.Packages.props", CreateConditionalDirectoryPackagesProps(ConditionalPackageVersions.Replace(changedVersion, "9.0.0", StringComparison.Ordinal))));

        var content = await RunCentralPackageManagementTool(repo,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine);

        Assert.Equal(expectedProjects.Split(';'), content.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
    }

    // The version doesn't change for the projects matching the new condition with the same version
    [InlineData("""
          <ItemGroup>
            <PackageVersion Include="PkgA" Version="1.0.0" />
          </ItemGroup>
        """, """
          <ItemGroup>
            <PackageVersion Include="PkgA" Version="1.0.0" Condition="'$(PkgAVersion)' == '1'" />
            <PackageVersion Include="PkgA" Version="3.0.0" Condition="'$(PkgAVersion)' != '1'" />
          </ItemGroup>
        """, "src/Default/Default.csproj")]
    // The conditions change, but not the version used by each project
    [InlineData(ConditionalPackageVersions, """
          <ItemGroup>
            <PackageVersion Include="PkgA" Version="1.0.0" Condition="'$(PkgAVersion)' == '1'" />
            <PackageVersion Include="PkgA" Version="3.0.0" Condition="'$(PkgAVersion)' != '1'" />
          </ItemGroup>
        """, "")]
    // The metadata of the item changes
    [InlineData(ConditionalPackageVersions, """
          <ItemGroup Condition="'$(PkgAVersion)' == ''">
            <PackageVersion Include="PkgA" Version="3.0.0" />
          </ItemGroup>
          <ItemGroup Condition="'$(PkgAVersion)' == '1'">
            <PackageVersion Include="PkgA" Version="1.0.0" PrivateAssets="all" />
          </ItemGroup>
        """, "src/App/App.csproj;src/Old/Old.csproj")]
    // The conditions that depend on the file or that depend on other conditions are not evaluated
    [InlineData("""
          <ItemGroup Condition="!Exists('missing.txt') And '$(PkgAVersion)' == ''">
            <PackageVersion Include="PkgA" Version="1.0.0" />
          </ItemGroup>
        """, """
          <ItemGroup Condition="!Exists('missing.txt') And '$(PkgAVersion)' == ''">
            <PackageVersion Include="PkgA" Version="3.0.0" />
          </ItemGroup>
        """, "src/App/App.csproj;src/Default/Default.csproj;src/Old/Old.csproj")]
    [InlineData("""
          <Choose>
            <When Condition="'$(PkgAVersion)' == '1'">
              <PropertyGroup />
            </When>
            <Otherwise>
              <ItemGroup>
                <PackageVersion Include="PkgA" Version="1.0.0" />
              </ItemGroup>
            </Otherwise>
          </Choose>
        """, """
          <Choose>
            <When Condition="'$(PkgAVersion)' == '1'">
              <PropertyGroup />
            </When>
            <Otherwise>
              <ItemGroup>
                <PackageVersion Include="PkgA" Version="3.0.0" />
              </ItemGroup>
            </Otherwise>
          </Choose>
        """, "src/App/App.csproj;src/Default/Default.csproj;src/Old/Old.csproj")]
    [Theory]
    public async Task CentralPackageManagement_ConditionalPackageVersionsRewritten_OnlyProjectsWithDifferentItemsIncluded(string basePackageVersions, string headPackageVersions, string expectedProjects)
    {
        var repo = await CreateConditionalPackageVersionsRepositoryAsync(basePackageVersions);
        repo.CreateCommit(("Directory.Packages.props", CreateConditionalDirectoryPackagesProps(headPackageVersions)));

        var content = await RunCentralPackageManagementTool(repo,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1]);

        Assert.Equal(expectedProjects.Split(';', StringSplitOptions.RemoveEmptyEntries), content.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
    }

    private static (string Path, string Content)[] CreateMultiOutputRepositoryFiles()
    {
        return
        [
            ("global.json", """
                {
                  "msbuild-sdks": {
                    "Microsoft.Build.Traversal": "4.1.82"
                  }
                }
                """),
            ("src/Lib/Lib.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFrameworks>net10.0;net11.0</TargetFrameworks>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { }
                """),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                    <PublishAot>true</PublishAot>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("src/App/Program.cs", """
                Console.WriteLine("App");
                """),
            ("src/Other/Other.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("src/Other/Other.cs", """
                namespace Other;
                public class Other { }
                """),
            ("tests/Lib.Tests/Lib.Tests.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <IsTestProject>true</IsTestProject>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../../src/Lib/Lib.csproj" />
                  </ItemGroup>
                </Project>
                """),
            ("tests/Lib.Tests/Tests.cs", """
                namespace Lib.Tests;
                public class Tests { }
                """),
            ("dirs.proj", """
                <Project Sdk="Microsoft.Build.Traversal">
                  <ItemGroup>
                    <ProjectReference Include="src/Lib/Lib.csproj" />
                    <ProjectReference Include="src/App/App.csproj" />
                    <ProjectReference Include="src/Other/Other.csproj" />
                    <ProjectReference Include="tests/Lib.Tests/Lib.Tests.csproj" />
                  </ItemGroup>
                </Project>
                """),
        ];
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task Outputs_WritesEachOutputWithItsOwnFilters(string engine)
    {
        var repo = await CreateRepositoryAsync();
        repo.CreateCommit(CreateMultiOutputRepositoryFiles());
        repo.CreateCommit(
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { public int Value => 42; }
                """)
        );

        var configPath = repo.RepositoryPath / "outputs.json";
        await File.WriteAllTextAsync(configPath, $$"""
            {
              "outputs": [
                { "output": "{{(repo.RepositoryPath / "all.txt").Value.Replace("\\", "/", StringComparison.Ordinal)}}" },
                { "output": "{{(repo.RepositoryPath / "aot.txt").Value.Replace("\\", "/", StringComparison.Ordinal)}}", "where": "'$(PublishAot)' == 'true'" },
                { "output": "{{(repo.RepositoryPath / "not-aot.txt").Value.Replace("\\", "/", StringComparison.Ordinal)}}", "where": "'$(PublishAot)' != 'true'" },
                { "output": "{{(repo.RepositoryPath / "tests.txt").Value.Replace("\\", "/", StringComparison.Ordinal)}}", "testProjectsOnly": true },
                { "output": "{{(repo.RepositoryPath / "src.txt").Value.Replace("\\", "/", StringComparison.Ordinal)}}", "include": ["src/**/*.csproj"] },
                { "output": "{{(repo.RepositoryPath / "other.txt").Value.Replace("\\", "/", StringComparison.Ordinal)}}", "include": "src/Other/*.csproj" },
                { "output": "{{(repo.RepositoryPath / "other-or-empty.txt").Value.Replace("\\", "/", StringComparison.Ordinal)}}", "include": "src/Other/*.csproj", "noOutputIfEmpty": true },
                { "output": "{{(repo.RepositoryPath / "frameworks.json").Value.Replace("\\", "/", StringComparison.Ordinal)}}", "include": "src/**/*.csproj", "outputTargetFrameworks": true },
                { "output": "{{(repo.RepositoryPath / "lib.json").Value.Replace("\\", "/", StringComparison.Ordinal)}}", "include": "src/**/*.csproj", "where": "'$(OutputType)' != 'Exe'", "outputProperties": ["TargetFramework", "TargetFrameworks"] },
              ]
            }
            """, TestContext.Current.CancellationToken);

        var stdout = await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--outputs", configPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine,
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults");

        Assert.Equal(1, CountOccurrences(stdout, "Analyzing projects using engine"));

        async Task<string> Read(string name) => (await File.ReadAllTextAsync(repo.RepositoryPath / name, TestContext.Current.CancellationToken)).Trim();

        InlineSnapshot.Validate(await Read("all.txt"), """
            src/App/App.csproj
            src/Lib/Lib.csproj
            tests/Lib.Tests/Lib.Tests.csproj
            """);
        InlineSnapshot.Validate(await Read("aot.txt"), """
            src/App/App.csproj
            """);
        InlineSnapshot.Validate(await Read("not-aot.txt"), """
            src/Lib/Lib.csproj
            tests/Lib.Tests/Lib.Tests.csproj
            """);
        InlineSnapshot.Validate(await Read("tests.txt"), """
            tests/Lib.Tests/Lib.Tests.csproj
            """);
        InlineSnapshot.Validate(await Read("src.txt"), """
            src/App/App.csproj
            src/Lib/Lib.csproj
            """);
        InlineSnapshot.Validate(await Read("other.txt"), "");
        Assert.False(File.Exists(repo.RepositoryPath / "other-or-empty.txt"));
        InlineSnapshot.Validate(await Read("frameworks.json"), """
            [{"path":"src/App/App.csproj","targetFrameworks":["net10.0"]},{"path":"src/Lib/Lib.csproj","targetFrameworks":["net10.0","net11.0"]}]
            """);
        InlineSnapshot.Validate(await Read("lib.json"), """
            [{"path":"src/Lib/Lib.csproj","properties":{"TargetFramework":"","TargetFrameworks":"net10.0;net11.0"}}]
            """);
    }

    [Fact]
    public async Task Outputs_FullRebuildTriggerOnlyAppliesToItsOutput()
    {
        var repo = await CreateRepositoryAsync();
        repo.CreateCommit(CreateMultiOutputRepositoryFiles());
        repo.CreateCommit(
            ("eng/Trimmable.targets", """
                <Project />
                """)
        );

        var configPath = repo.RepositoryPath / "outputs.json";
        await File.WriteAllTextAsync(configPath, $$"""
            {
              "outputs": [
                { "output": "{{(repo.RepositoryPath / "all.txt").Value.Replace("\\", "/", StringComparison.Ordinal)}}", "noOutputIfEmpty": false },
                { "output": "{{(repo.RepositoryPath / "trimmable.txt").Value.Replace("\\", "/", StringComparison.Ordinal)}}", "include": "src/**/*.csproj", "fullRebuildTriggers": ["eng/Trimmable.targets"] },
                { "output": "{{(repo.RepositoryPath / "tests.txt").Value.Replace("\\", "/", StringComparison.Ordinal)}}", "testProjectsOnly": true, "fullRebuildTriggers": "eng/**" }
              ]
            }
            """, TestContext.Current.CancellationToken);

        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--outputs", configPath,
            "--no-output-if-empty",
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults");

        InlineSnapshot.Validate((await File.ReadAllTextAsync(repo.RepositoryPath / "all.txt", TestContext.Current.CancellationToken)).Trim(), "");
        InlineSnapshot.Validate((await File.ReadAllTextAsync(repo.RepositoryPath / "trimmable.txt", TestContext.Current.CancellationToken)).Trim(), """
            src/App/App.csproj
            src/Lib/Lib.csproj
            src/Other/Other.csproj
            """);
        InlineSnapshot.Validate((await File.ReadAllTextAsync(repo.RepositoryPath / "tests.txt", TestContext.Current.CancellationToken)).Trim(), """
            tests/Lib.Tests/Lib.Tests.csproj
            """);
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task OutputProperty_JsonOutputContainsTheProjectProperties(string engine)
    {
        var repo = await CreateRepositoryAsync();
        repo.CreateCommit(CreateMultiOutputRepositoryFiles());
        repo.CreateCommit(
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { public int Value => 42; }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.json";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine,
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults",
            "--output-property", "TargetFramework",
            "--output-property", "TargetFrameworks");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content, """
            [{"path":"src/App/App.csproj","properties":{"TargetFramework":"net10.0","TargetFrameworks":""}},{"path":"src/Lib/Lib.csproj","properties":{"TargetFramework":"","TargetFrameworks":"net10.0;net11.0"}},{"path":"tests/Lib.Tests/Lib.Tests.csproj","properties":{"TargetFramework":"net10.0","TargetFrameworks":""}}]
            """);
    }

    [Theory]
    [InlineData("MSBuild")]
    [InlineData("RoslynWorkspace")]
    [InlineData("StaticGraph")]
    public async Task OutputTargetFrameworks_JsonOutputContainsTheTargetFrameworks(string engine)
    {
        var repo = await CreateRepositoryAsync();
        repo.CreateCommit(CreateMultiOutputRepositoryFiles());
        repo.CreateCommit(
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { public int Value => 42; }
                """)
        );

        var outputPath = repo.RepositoryPath / "output.json";
        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--output", outputPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--engine", engine,
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults",
            "--output-target-frameworks",
            "--output-property", "IsTestProject");

        var content = await File.ReadAllTextAsync(outputPath, TestContext.Current.CancellationToken);
        InlineSnapshot.Validate(content, """
            [{"path":"src/App/App.csproj","targetFrameworks":["net10.0"],"properties":{"IsTestProject":""}},{"path":"src/Lib/Lib.csproj","targetFrameworks":["net10.0","net11.0"],"properties":{"IsTestProject":""}},{"path":"tests/Lib.Tests/Lib.Tests.csproj","targetFrameworks":["net10.0"],"properties":{"IsTestProject":"true"}}]
            """);
    }

    [Fact]
    public async Task Outputs_RelativeOutputPathsAreResolvedFromTheConfigurationFile()
    {
        var repo = await CreateRepositoryAsync();
        repo.CreateCommit(CreateMultiOutputRepositoryFiles());
        repo.CreateCommit(
            ("src/Lib/MyClass.cs", """
                namespace Lib;
                public class MyClass { public int Value => 42; }
                """)
        );

        var configPath = repo.RepositoryPath / "eng" / "outputs.json";
        Directory.CreateDirectory(configPath.Parent);
        await File.WriteAllTextAsync(configPath, """
            {
              "outputs": [
                { "output": "aot.txt", "where": "'$(PublishAot)' == 'true'" },
                { "output": "../artifacts/tests.json", "testProjectsOnly": true }
              ]
            }
            """, TestContext.Current.CancellationToken);

        await RunTool(
            "generate",
            "--input", repo.RepositoryPath / "dirs.proj",
            "--outputs", configPath,
            "--repository", repo.RepositoryPath,
            "--base-commit", repo.Commits[^2],
            "--head-commit", repo.Commits[^1],
            "--hierarchical-rebuild-trigger", "nonexistent-pattern-to-disable-defaults");

        InlineSnapshot.Validate((await File.ReadAllTextAsync(repo.RepositoryPath / "eng" / "aot.txt", TestContext.Current.CancellationToken)).Trim(), """
            ../src/App/App.csproj
            """);
        InlineSnapshot.Validate(await File.ReadAllTextAsync(repo.RepositoryPath / "artifacts" / "tests.json", TestContext.Current.CancellationToken), """
            ["../tests/Lib.Tests/Lib.Tests.csproj"]
            """);
    }

    [Fact]
    public async Task OutputsAndOutput_FailsWithClearError()
    {
        var result = await ToolRunner.RunToolRawAsync(
            output,
            "generate",
            "--input", "input.proj",
            "--output", "output.txt",
            "--outputs", "outputs.json");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("cannot be combined", result.Stderr + result.Stdout);
    }

    [Fact]
    public async Task OutputsWithUnknownOption_FailsWithClearError()
    {
        var repo = await CreateRepositoryAsync();
        var configPath = repo.RepositoryPath / "outputs.json";
        await File.WriteAllTextAsync(configPath, """{ "outputs": [ { "output": "a.txt", "wher": "true" } ] }""", TestContext.Current.CancellationToken);

        var result = await ToolRunner.RunToolRawAsync(
            output,
            "generate",
            "--input", "input.proj",
            "--outputs", configPath);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("unknown option 'wher'", result.Stderr + result.Stdout);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
