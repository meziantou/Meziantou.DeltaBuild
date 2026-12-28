using Microsoft.Build.Execution;

namespace Meziantou.DeltaBuild;

/// <summary>
/// Collects the NuGet package information of a project from its evaluations (one per target framework).
/// This is used to find the projects affected by a change of a <c>PackageVersion</c> item in <c>Directory.Packages.props</c>.
/// Must be used AFTER MSBuildLocator.RegisterDefaults().
/// </summary>
internal sealed class PackageReferenceCollector(ProjectEvaluationRequest request)
{
    private static readonly string[] PackageItemTypes = ["PackageReference", "PackageDownload"];

    private readonly HashSet<string> _packageReferences = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _changedCentralPackages = new(StringComparer.OrdinalIgnoreCase);
    private bool _isIncomplete;

    public bool UsesTransitivePinning { get; private set; }

    /// <summary>
    /// Gets the IDs of the referenced packages, or <see langword="null"/> when they are unknown because an evaluation failed.
    /// </summary>
    public HashSet<string>? GetPackageReferences()
    {
        return _isIncomplete ? null : _packageReferences;
    }

    /// <summary>
    /// Gets the IDs of the packages whose <c>PackageVersion</c> items changed for at least one evaluation of the project, by <c>Directory.Packages.props</c> file.
    /// </summary>
    public IReadOnlyDictionary<string, HashSet<string>> ChangedCentralPackages => _changedCentralPackages;

    public void MarkIncomplete()
    {
        _isIncomplete = true;
    }

    public string? ProjectAssetsFile { get; private set; }

    /// <summary>
    /// Gets the path of the NuGet lock file of the project, or <see langword="null"/> when it doesn't exist.
    /// </summary>
    public string? PackagesLockFile { get; private set; }

    public void Add(ProjectInstance projectInstance)
    {
        foreach (var itemType in PackageItemTypes)
        {
            foreach (var item in projectInstance.GetItems(itemType))
            {
                var packageId = item.EvaluatedInclude.Trim();
                if (packageId.Length > 0)
                {
                    _packageReferences.Add(packageId);
                }
            }
        }

        foreach (var (filePath, changes) in request.CentralPackageChanges)
        {
            if (changes is null)
                continue;

            if (!_changedCentralPackages.TryGetValue(filePath, out var changedPackages))
            {
                changedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _changedCentralPackages.Add(filePath, changedPackages);
            }

            foreach (var (packageId, change) in changes)
            {
                if (!changedPackages.Contains(packageId) && change.AppliesTo(projectInstance))
                {
                    changedPackages.Add(packageId);
                }
            }
        }

        if (!UsesTransitivePinning)
        {
            UsesTransitivePinning = ProjectInfo.IsTruePropertyValue(projectInstance.GetPropertyValue("CentralPackageTransitivePinningEnabled"));
        }

        PackagesLockFile ??= FindPackagesLockFile(projectInstance);

        if (ProjectAssetsFile is null)
        {
            var projectAssetsFile = projectInstance.GetPropertyValue("ProjectAssetsFile");
            if (string.IsNullOrEmpty(projectAssetsFile))
            {
                var projectExtensionsPath = projectInstance.GetPropertyValue("MSBuildProjectExtensionsPath");
                if (!string.IsNullOrEmpty(projectExtensionsPath))
                {
                    projectAssetsFile = Path.Combine(projectExtensionsPath, "project.assets.json");
                }
            }

            if (!string.IsNullOrEmpty(projectAssetsFile))
            {
                ProjectAssetsFile = Path.GetFullPath(projectAssetsFile, projectInstance.Directory);
            }
        }
    }

    /// <summary>
    /// Finds the lock file using the same rules as NuGet: the <c>NuGetLockFilePath</c> property,
    /// then <c>packages.&lt;project file name&gt;.lock.json</c>, then <c>packages.lock.json</c>.
    /// </summary>
    private static string? FindPackagesLockFile(ProjectInstance projectInstance)
    {
        var lockFilePath = projectInstance.GetPropertyValue("NuGetLockFilePath");
        if (!string.IsNullOrEmpty(lockFilePath))
        {
            lockFilePath = Path.GetFullPath(lockFilePath, projectInstance.Directory);
            return File.Exists(lockFilePath) ? lockFilePath : null;
        }

        var projectName = Path.GetFileNameWithoutExtension(projectInstance.FullPath).Replace(' ', '_');
        lockFilePath = Path.Combine(projectInstance.Directory, $"packages.{projectName}.lock.json");
        if (File.Exists(lockFilePath))
            return lockFilePath;

        lockFilePath = Path.Combine(projectInstance.Directory, "packages.lock.json");
        return File.Exists(lockFilePath) ? lockFilePath : null;
    }
}
