namespace Meziantou.DeltaBuild;

/// <summary>
/// A <c>PackageVersion</c> item of a <c>Directory.Packages.props</c> file.
/// </summary>
/// <param name="Conditions">The conditions of the item and of its ancestors.</param>
/// <param name="Item">The normalized attributes and metadata of the item, without its condition.</param>
/// <param name="CanEvaluateConditions">Whether the conditions have the same value in the file and in an evaluated project importing it.</param>
internal sealed record PackageVersionDefinition(IReadOnlyList<string> Conditions, string Item, bool CanEvaluateConditions)
{
    /// <summary>
    /// Gets a value identifying the definition, to compare two versions of the file.
    /// </summary>
    public string Key { get; } = $"{string.Join('\n', Conditions)}\n\n{CanEvaluateConditions}\n{Item}";
}
