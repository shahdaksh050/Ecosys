using System.Text.Json;

namespace Ecosys.Core.Tests;

internal static class TestVectorLoader
{
    public static string LocateSchemasDirectory()
    {
        string? envDir = Environment.GetEnvironmentVariable("ECOSYS_SCHEMAS_DIR");
        if (!string.IsNullOrWhiteSpace(envDir) && Directory.Exists(envDir))
        {
            return Path.GetFullPath(envDir);
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 10 && dir is not null; i++)
        {
            string candidate = Path.Combine(dir.FullName, "shared", "schemas");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate shared/schemas starting from '{AppContext.BaseDirectory}'.");
    }

    public static T LoadJson<T>(string fileName)
    {
        string path = Path.Combine(LocateSchemasDirectory(), fileName);
        string json = File.ReadAllText(path);
        T? value = JsonSerializer.Deserialize<T>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        });
        return value ?? throw new InvalidOperationException($"Failed to deserialize '{path}'.");
    }
}
