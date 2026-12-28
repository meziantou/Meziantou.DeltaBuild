using Microsoft.Build.Execution;

namespace Meziantou.DeltaBuild;

/// <summary>
/// The <c>PackageVersion</c> items of a package that differ between two versions of a <c>Directory.Packages.props</c> file.
/// The items that are identical in both versions are not included.
/// </summary>
internal sealed record CentralPackageVersionChange(IReadOnlyList<PackageVersionDefinition> BaseDefinitions, IReadOnlyList<PackageVersionDefinition> HeadDefinitions)
{
    /// <summary>
    /// Determines whether the change applies to an evaluation of a project, i.e. whether the items whose conditions are true differ.
    /// Must be used AFTER MSBuildLocator.RegisterDefaults().
    /// </summary>
    public bool AppliesTo(ProjectInstance projectInstance)
    {
        if (BaseDefinitions.Concat(HeadDefinitions).Any(definition => !definition.CanEvaluateConditions))
            return true;

        try
        {
            return !GetActiveItems(BaseDefinitions).SequenceEqual(GetActiveItems(HeadDefinitions), StringComparer.Ordinal);
        }
        catch (Exception)
        {
            // The condition cannot be evaluated, so assume that the project uses the changed item
            return true;
        }

        IEnumerable<string> GetActiveItems(IReadOnlyList<PackageVersionDefinition> definitions)
        {
            return definitions
                .Where(definition => definition.Conditions.All(condition => projectInstance.EvaluateCondition(condition)))
                .Select(definition => definition.Item)
                .Order(StringComparer.Ordinal);
        }
    }
}
