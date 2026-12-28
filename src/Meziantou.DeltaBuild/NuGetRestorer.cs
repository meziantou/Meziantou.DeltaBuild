using System.ComponentModel;
using System.Diagnostics;
using Meziantou.Framework;
using Microsoft.VisualStudio.SolutionPersistence.Model;
using Microsoft.VisualStudio.SolutionPersistence.Serializer;

namespace Meziantou.DeltaBuild;

internal static class NuGetRestorer
{
    /// <summary>
    /// Restores all the projects with a single <c>dotnet restore</c>.
    /// </summary>
    /// <returns>The error, or <see langword="null"/> if the restore succeeded.</returns>
    public static async Task<string?> TryRestoreAsync(IReadOnlyList<FullPath> projectPaths, FullPath workingDirectory, CancellationToken cancellationToken)
    {
        var temporaryDirectory = Directory.CreateTempSubdirectory("Meziantou.DeltaBuild-");
        try
        {
            var solution = new SolutionModel();

            // The projects that are not mapped to a solution configuration are silently ignored by the restore
            solution.AddBuildType("Debug");
            solution.AddPlatform("Any CPU");
            for (var i = 0; i < projectPaths.Count; i++)
            {
                // Two projects can have the same name, which is not allowed in the same solution folder
                var folder = solution.AddFolder($"/{i}/");
                solution.AddProject(ResolveSymbolicLinks(projectPaths[i].Value), projectTypeName: null, folder);
            }

            var solutionPath = Path.Combine(temporaryDirectory.FullName, "restore.sln");
            await SolutionSerializers.SlnFileV12.SaveAsync(solutionPath, solution, cancellationToken);
            return await RunRestoreAsync(solutionPath, workingDirectory, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or SolutionException)
        {
            return ex.Message;
        }
        finally
        {
            try
            {
                temporaryDirectory.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The file is in the temporary directory, so it is not an issue if it cannot be deleted
            }
        }
    }

    /// <summary>
    /// Resolves the symbolic links of all the segments of the path. NuGet mixes the original and the resolved paths of a project,
    /// and silently generates an assets file without the project references when they are different.
    /// </summary>
    private static string ResolveSymbolicLinks(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent is null)
            return path;

        var resolvedPath = Path.Combine(ResolveSymbolicLinks(parent), Path.GetFileName(path));
        FileSystemInfo info = Directory.Exists(resolvedPath) ? new DirectoryInfo(resolvedPath) : new FileInfo(resolvedPath);
        return info.ResolveLinkTarget(returnFinalTarget: true) is { } target ? ResolveSymbolicLinks(target.FullName) : resolvedPath;
    }

    private static async Task<string?> RunRestoreAsync(string solutionPath, FullPath workingDirectory, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = ResolveSymbolicLinks(workingDirectory.Value),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        psi.ArgumentList.Add("restore");
        psi.ArgumentList.Add(solutionPath);

        // The nodes would outlive the process and keep the redirected streams open
        psi.ArgumentList.Add("-nodeReuse:false");

        // MSBuildLocator sets these variables for the current process. The SDK selected for the working directory may be different.
        psi.Environment.Remove("MSBUILD_EXE_PATH");
        psi.Environment.Remove("MSBuildExtensionsPath");
        psi.Environment.Remove("MSBuildSDKsPath");

        using var process = new Process { StartInfo = psi };
        process.Start();

        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (process.ExitCode == 0)
                return null;

            return $"dotnet restore failed with exit code {process.ExitCode}{Environment.NewLine}{stdout}{stderr}".TrimEnd();
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }
}
