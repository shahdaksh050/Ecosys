using System.Text.Json;

namespace Ecosys.Core.Tests;

internal static class TestSchemaLoader
{
    public static string FindSchemasDirectory()
    {
        var envDir = Environment.GetEnvironmentVariable("ECOSYS_SCHEMAS_DIR");
        if (!string.IsNullOrWhiteSpace(envDir) && Directory.Exists(envDir))
        {
            return envDir;
        }

        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 10 && current is not null; i++)
        {
            var candidate = Path.Combine(current.FullName, "shared", "schemas");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate 'shared/schemas' directory from AppContext.BaseDirectory.");
    }

    public static JsonDocument LoadJsonDocument(string fileName)
    {
        var path = Path.Combine(FindSchemasDirectory(), fileName);
        var json = File.ReadAllText(path);
        return JsonDocument.Parse(json);
    }

    public static string LoadRawText(string fileName)
    {
        var path = Path.Combine(FindSchemasDirectory(), fileName);
        return File.ReadAllText(path);
    }
}
