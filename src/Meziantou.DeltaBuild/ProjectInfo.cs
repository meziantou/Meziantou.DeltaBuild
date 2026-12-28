namespace Meziantou.DeltaBuild;

internal sealed class ProjectInfo
{
    public required string ProjectPath { get; init; }

    /// <summary>
    /// The normalized paths of the files owned by the project. Only the changed files are tracked.
    /// </summary>
    public required HashSet<string> OwnedFiles { get; init; }
    public required HashSet<string> ReferencedProjectPaths { get; init; }
    public required HashSet<string> ReferencingProjectPaths { get; init; }
    public required bool IsTestProject { get; init; }

    /// <summary>
    /// The <c>--where</c> conditions that are true for at least one evaluation of the project.
    /// </summary>
    public required IReadOnlySet<string> MatchedWhereConditions { get; init; }

    /// <summary>
    /// The values of the requested MSBuild properties (<c>--output-property</c>), read from the evaluation of the project itself (the outer build of a multi-targeted project).
    /// </summary>
    public required IReadOnlyDictionary<string, string> Properties { get; init; }

    /// <summary>
    /// The IDs of the packages referenced by the project (<c>PackageReference</c> and <c>PackageDownload</c> items),
    /// or <see langword="null"/> when they are unknown.
    /// </summary>
    public required HashSet<string>? PackageReferences { get; init; }

    /// <summary>
    /// The IDs of the packages whose <c>PackageVersion</c> items changed for this project, by <c>Directory.Packages.props</c> file.
    /// A file whose change cannot be limited to a set of packages is not included.
    /// </summary>
    public required IReadOnlyDictionary<string, HashSet<string>> ChangedCentralPackages { get; init; }

    /// <summary>
    /// Whether <c>CentralPackageTransitivePinningEnabled</c> is enabled for the project.
    /// </summary>
    public required bool UsesTransitivePinning { get; init; }

    /// <summary>
    /// The path of the NuGet assets file (<c>project.assets.json</c>) of the project, if known.
    /// </summary>
    public required string? ProjectAssetsFile { get; init; }

    /// <summary>
    /// The path of the NuGet lock file (<c>packages.lock.json</c>) of the project, or <see langword="null"/> when it doesn't exist.
    /// </summary>
    public required string? PackagesLockFile { get; init; }

    public bool MatchesWhereCondition(string? condition) => condition is null || MatchedWhereConditions.Contains(condition);

    public static bool IsTruePropertyValue(string? value)
    {
        return bool.TryParse(value?.Trim(), out var result) && result;
    }

    public static bool IsFalsePropertyValue(string? value)
    {
        return bool.TryParse(value?.Trim(), out var result) && !result;
    }
}
