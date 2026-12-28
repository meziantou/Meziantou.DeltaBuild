using System.Xml;
using System.Xml.Linq;

namespace Meziantou.DeltaBuild;

/// <summary>
/// Computes the packages whose <c>PackageVersion</c> items changed between two versions of a
/// Central Package Management file (<c>Directory.Packages.props</c>).
/// </summary>
internal static class CentralPackageVersionsDiff
{
    public const string FileName = "Directory.Packages.props";

    private const string PackageVersionItemName = "PackageVersion";
    private const string ConditionAttributeName = "Condition";

    public static bool IsCentralPackageVersionsFile(string path)
    {
        return string.Equals(Path.GetFileName(path), FileName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns the packages whose <c>PackageVersion</c> items were added, removed, or modified, by package ID.
    /// Returns <see langword="null"/> when the change cannot be limited to a set of packages, for instance when
    /// the file was added or deleted, cannot be parsed, or when anything other than <c>PackageVersion</c> items changed.
    /// </summary>
    public static Dictionary<string, CentralPackageVersionChange>? GetChangedPackages(string? baseContent, string? headContent)
    {
        if (baseContent is null || headContent is null)
            return null;

        var baseDocument = TryParse(baseContent);
        var headDocument = TryParse(headContent);
        if (baseDocument is null || headDocument is null)
            return null;

        var basePackages = ExtractPackageVersions(baseDocument);
        var headPackages = ExtractPackageVersions(headDocument);
        if (basePackages is null || headPackages is null)
            return null;

        // Any other change (properties, GlobalPackageReference, imports, conditions, ...) may affect all the projects
        if (!XNode.DeepEquals(baseDocument, headDocument))
            return null;

        var changedPackages = new Dictionary<string, CentralPackageVersionChange>(StringComparer.OrdinalIgnoreCase);
        foreach (var packageId in basePackages.Keys.Union(headPackages.Keys, StringComparer.OrdinalIgnoreCase))
        {
            var baseDefinitions = basePackages.GetValueOrDefault(packageId, []);
            var headDefinitions = headPackages.GetValueOrDefault(packageId, []);
            if (baseDefinitions.Select(definition => definition.Key).Order(StringComparer.Ordinal).SequenceEqual(headDefinitions.Select(definition => definition.Key).Order(StringComparer.Ordinal), StringComparer.Ordinal))
                continue;

            changedPackages.Add(packageId, new CentralPackageVersionChange(Except(baseDefinitions, headDefinitions), Except(headDefinitions, baseDefinitions)));
        }

        return changedPackages;
    }

    /// <summary>
    /// Returns the definitions that are not in <paramref name="others"/>, taking duplicates into account.
    /// </summary>
    private static List<PackageVersionDefinition> Except(List<PackageVersionDefinition> definitions, List<PackageVersionDefinition> others)
    {
        var result = new List<PackageVersionDefinition>(definitions);
        foreach (var other in others)
        {
            var index = result.FindIndex(definition => string.Equals(definition.Key, other.Key, StringComparison.Ordinal));
            if (index >= 0)
            {
                result.RemoveAt(index);
            }
        }

        return result;
    }

    private static XDocument? TryParse(string content)
    {
        try
        {
            var document = XDocument.Parse(content.TrimStart('\uFEFF'), LoadOptions.None);

            // Comments and processing instructions don't change the evaluation
            document.DescendantNodes().Where(node => node is XComment or XProcessingInstruction).Remove();
            return document;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// Removes the <c>PackageVersion</c> items from the document and returns their normalized definitions by package ID.
    /// Returns <see langword="null"/> when a package ID cannot be determined statically.
    /// </summary>
    private static Dictionary<string, List<PackageVersionDefinition>>? ExtractPackageVersions(XDocument document)
    {
        var result = new Dictionary<string, List<PackageVersionDefinition>>(StringComparer.OrdinalIgnoreCase);
        var elements = document.Descendants().Where(element => element.Name.LocalName == PackageVersionItemName).ToList();
        foreach (var element in elements)
        {
            var packageId = ((string?)element.Attribute("Include") ?? (string?)element.Attribute("Update"))?.Trim();
            if (string.IsNullOrEmpty(packageId) || packageId.IndexOfAny(['$', '@', '%', '*', '?', ';']) >= 0)
                return null;

            if (!result.TryGetValue(packageId, out var definitions))
            {
                definitions = [];
                result[packageId] = definitions;
            }

            definitions.Add(CreateDefinition(element));
        }

        foreach (var element in elements)
        {
            var parent = element.Parent;
            element.Remove();

            // The conditions of the item groups are part of the item definitions, so an item group only containing
            // PackageVersion items can be added or removed without affecting anything else
            if (parent is not null && !parent.Nodes().Any())
            {
                parent.Remove();
            }
        }

        return result;
    }

    private static PackageVersionDefinition CreateDefinition(XElement element)
    {
        var conditions = new List<string>();
        var canEvaluateConditions = true;
        foreach (var node in element.AncestorsAndSelf())
        {
            // The branches of a Choose element depend on each other
            if (node.Name.LocalName is "When" or "Otherwise")
            {
                canEvaluateConditions = false;
            }

            var condition = ((string?)node.Attribute(ConditionAttributeName))?.Trim();
            if (string.IsNullOrEmpty(condition))
                continue;

            conditions.Add(condition);

            // These expressions depend on the file containing the condition
            if (condition.Contains("MSBuildThis", StringComparison.OrdinalIgnoreCase) || condition.Contains("Exists", StringComparison.OrdinalIgnoreCase))
            {
                canEvaluateConditions = false;
            }
        }

        var parts = new List<string>();
        foreach (var attribute in element.Attributes().Where(attribute => attribute.Name != ConditionAttributeName).OrderBy(attribute => attribute.Name.ToString(), StringComparer.Ordinal))
        {
            parts.Add($"@{attribute.Name}={attribute.Value.Trim()}");
        }

        foreach (var child in element.Elements().OrderBy(child => child.Name.ToString(), StringComparer.Ordinal))
        {
            parts.Add($"{child.Name}={child.Value.Trim()}|{string.Join('|', child.Attributes().Select(attribute => $"{attribute.Name}={attribute.Value.Trim()}"))}");
        }

        return new PackageVersionDefinition(conditions, string.Join('\n', parts), canEvaluateConditions);
    }
}
