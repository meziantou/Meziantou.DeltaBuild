using Microsoft.Build.Execution;

namespace Meziantou.DeltaBuild;

/// <summary>
/// The values to compute for each evaluated project: the <c>--where</c> conditions of all the outputs, the requested properties,
/// and the changes of the <c>Directory.Packages.props</c> files that apply to the project.
/// Must be used AFTER MSBuildLocator.RegisterDefaults().
/// </summary>
internal sealed class ProjectEvaluationRequest(IReadOnlyList<string> whereConditions, IReadOnlyList<string> propertyNames, IReadOnlyDictionary<string, Dictionary<string, CentralPackageVersionChange>?> centralPackageChanges)
{
    public IReadOnlyList<string> WhereConditions { get; } = whereConditions;
    public IReadOnlyList<string> PropertyNames { get; } = propertyNames;

    /// <summary>
    /// The changed packages by <c>Directory.Packages.props</c> file. The value is <see langword="null"/> when the change cannot be limited to a set of packages.
    /// </summary>
    public IReadOnlyDictionary<string, Dictionary<string, CentralPackageVersionChange>?> CentralPackageChanges { get; } = centralPackageChanges;

    /// <summary>
    /// Adds the conditions that are true for this evaluation of the project. A project matches a condition when any of its evaluations does.
    /// </summary>
    public void EvaluateConditions(ProjectInstance projectInstance, HashSet<string> matchedWhereConditions)
    {
        foreach (var condition in WhereConditions)
        {
            if (!matchedWhereConditions.Contains(condition) && ProjectCondition.Evaluate(projectInstance, condition))
            {
                matchedWhereConditions.Add(condition);
            }
        }
    }

    /// <summary>
    /// Reads the requested properties. Only call it for the evaluation of the project itself, which is the outer build of a multi-targeted project,
    /// so the values don't depend on which target framework is evaluated first.
    /// </summary>
    public Dictionary<string, string> GetProperties(ProjectInstance? projectInstance)
    {
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (projectInstance is null)
            return properties;

        foreach (var propertyName in PropertyNames)
        {
            properties[propertyName] = projectInstance.GetPropertyValue(propertyName);
        }

        return properties;
    }

    /// <summary>
    /// Returns the node evaluated without a <c>TargetFramework</c> global property (the outer build of a multi-targeted project), or the first node.
    /// </summary>
    public static Microsoft.Build.Graph.ProjectGraphNode GetOuterNode(IReadOnlyList<Microsoft.Build.Graph.ProjectGraphNode> nodes)
    {
        return nodes.FirstOrDefault(n => !n.ProjectInstance.GlobalProperties.ContainsKey("TargetFramework")) ?? nodes[0];
    }
}
