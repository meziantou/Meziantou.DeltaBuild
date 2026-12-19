using System.Text.Json;

namespace Meziantou.DeltaBuild;

/// <summary>
/// Reads the file given to <c>--outputs</c>: a JSON object whose <c>outputs</c> array lists the outputs to write from a single analysis.
/// Each output starts from the options given on the command line and overrides the ones it sets.
/// Relative <c>output</c> paths are resolved from the folder containing the file.
/// </summary>
internal static class OutputsConfiguration
{
    public static List<DeltaBuildOptions> Read(string path, DeltaBuildOptions defaults)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"The --outputs file '{path}' is not valid JSON: {ex.Message}", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind is not JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("outputs", out var outputsElement) ||
                outputsElement.ValueKind is not JsonValueKind.Array)
            {
                throw new InvalidOperationException($"The --outputs file '{path}' must contain an object with an 'outputs' array.");
            }

            var result = new List<DeltaBuildOptions>();
            foreach (var element in outputsElement.EnumerateArray())
            {
                result.Add(ReadOutput(path, element, defaults));
            }

            if (result.Count == 0)
                throw new InvalidOperationException($"The --outputs file '{path}' does not contain any output.");

            var duplicate = result
                .GroupBy(o => Path.GetFullPath(o.OutputPath), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(g => g.Count() > 1);
            if (duplicate is not null)
                throw new InvalidOperationException($"The --outputs file '{path}' contains the output '{duplicate.Key}' more than once.");

            return result;
        }
    }

    private static DeltaBuildOptions ReadOutput(string path, JsonElement element, DeltaBuildOptions defaults)
    {
        if (element.ValueKind is not JsonValueKind.Object)
            throw new InvalidOperationException($"The --outputs file '{path}' must only contain objects in the 'outputs' array.");

        var options = defaults;
        string? outputPath = null;
        foreach (var property in element.EnumerateObject())
        {
            options = property.Name switch
            {
                "output" => options with { OutputPath = outputPath = ResolveOutputPath(path, GetString(path, property)) },
                "noOutputIfEmpty" => options with { NoOutputIfEmpty = GetBoolean(path, property) },
                "include" => options with { IncludePatterns = GetStrings(path, property) },
                "testProjectsOnly" => options with { TestProjectsOnly = GetBoolean(path, property) },
                "where" => options with { WhereCondition = GetString(path, property) },
                "shard" => options with { Shard = GetInt32(path, property) },
                "totalShards" => options with { TotalShards = GetInt32(path, property) },
                "shardSeparate" => options with { ShardSeparateProjects = GetStrings(path, property) },
                "fullRebuildTriggers" => options with { FullRebuildTriggerPatterns = GetStrings(path, property) },
                "projectBundles" => options with { ProjectBundles = GetStrings(path, property) },
                "traversalBeforeImport" => options with { TraversalBeforeImport = GetString(path, property) },
                "traversalAfterImport" => options with { TraversalAfterImport = GetString(path, property) },
                "traversalSdkVersion" => options with { TraversalSdkVersion = GetString(path, property) },
                "outputProperties" => options with { OutputProperties = GetStrings(path, property) },
                "outputTargetFrameworks" => options with { OutputTargetFrameworks = GetBoolean(path, property) },
                _ => throw new InvalidOperationException($"The --outputs file '{path}' contains the unknown option '{property.Name}'."),
            };
        }

        if (string.IsNullOrWhiteSpace(outputPath))
            throw new InvalidOperationException($"Each output of the --outputs file '{path}' must set 'output'.");

        return options;
    }

    /// <summary>
    /// A relative output path is resolved from the folder containing the configuration file, so the file can be used from any directory.
    /// </summary>
    private static string ResolveOutputPath(string configurationPath, string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath) || Path.IsPathRooted(outputPath))
            return outputPath;

        var configurationDirectory = Path.GetDirectoryName(Path.GetFullPath(configurationPath))!;
        return Path.GetFullPath(Path.Combine(configurationDirectory, outputPath));
    }

    private static string GetString(string path, JsonProperty property)
    {
        return property.Value.ValueKind is JsonValueKind.String
            ? property.Value.GetString()!
            : throw InvalidValue(path, property, "a string");
    }

    private static bool GetBoolean(string path, JsonProperty property)
    {
        return property.Value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw InvalidValue(path, property, "a boolean"),
        };
    }

    private static int GetInt32(string path, JsonProperty property)
    {
        return property.Value.ValueKind is JsonValueKind.Number && property.Value.TryGetInt32(out var value)
            ? value
            : throw InvalidValue(path, property, "an integer");
    }

    private static string[] GetStrings(string path, JsonProperty property)
    {
        return property.Value.ValueKind switch
        {
            JsonValueKind.String => [property.Value.GetString()!],
            JsonValueKind.Array when property.Value.EnumerateArray().All(e => e.ValueKind is JsonValueKind.String) => [.. property.Value.EnumerateArray().Select(e => e.GetString()!)],
            _ => throw InvalidValue(path, property, "a string or an array of strings"),
        };
    }

    private static InvalidOperationException InvalidValue(string path, JsonProperty property, string expected)
    {
        return new InvalidOperationException($"The option '{property.Name}' of the --outputs file '{path}' must be {expected}.");
    }
}
