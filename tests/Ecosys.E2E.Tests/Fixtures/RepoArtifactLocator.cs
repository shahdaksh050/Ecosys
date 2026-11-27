using Xunit.Sdk;

namespace Ecosys.E2E.Tests.Fixtures;

public sealed class RepoArtifactLocator
{
    public const string DefaultFallbackRoot = @"d:\Download\Ecosys";

    public RepoArtifactLocator()
        : this(ResolveRepoRoot())
    {
    }

    public RepoArtifactLocator(string repoRoot)
    {
        if (string.IsNullOrWhiteSpace(repoRoot))
        {
            throw new ArgumentException("Repository root path cannot be null or whitespace.", nameof(repoRoot));
        }

        RepoRoot = Path.GetFullPath(repoRoot);
    }

    public string RepoRoot { get; }

    public string SharedSchemasDir => Path.Combine(RepoRoot, "shared", "schemas");
    public string WindowsAppDir => Path.Combine(RepoRoot, "windows-app");
    public string IosAppDir => Path.Combine(RepoRoot, "ios-app");
    public string NativeDir => Path.Combine(RepoRoot, "native");
    public string InstallerDir => Path.Combine(RepoRoot, "installer");
    public string WorkflowsDir => Path.Combine(RepoRoot, ".github", "workflows");
    public string TestsRootDir => Path.Combine(RepoRoot, "tests", "Ecosys.E2E.Tests");

    public static string ResolveRepoRoot()
    {
        string? envOverride = Environment.GetEnvironmentVariable("ECOSYS_REPO_ROOT");
        if (!string.IsNullOrWhiteSpace(envOverride) && IsRepoRoot(envOverride))
        {
            return Path.GetFullPath(envOverride);
        }

        foreach (string startCandidate in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            string? found = WalkUpForRepoRoot(startCandidate);
            if (found is not null)
            {
                return found;
            }
        }

        if (Directory.Exists(DefaultFallbackRoot))
        {
            return Path.GetFullPath(DefaultFallbackRoot);
        }

        throw new XunitException(
            $"Unable to locate Ecosys repository root from '{AppContext.BaseDirectory}', " +
            $"'{Directory.GetCurrentDirectory()}', or fallback '{DefaultFallbackRoot}'.");
    }

    private static string? WalkUpForRepoRoot(string? startPath)
    {
        if (string.IsNullOrWhiteSpace(startPath))
        {
            return null;
        }

        var dir = new DirectoryInfo(Path.GetFullPath(startPath));
        while (dir is not null)
        {
            if (IsRepoRoot(dir.FullName))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static bool IsRepoRoot(string candidatePath)
    {
        if (!Directory.Exists(candidatePath))
        {
            return false;
        }

        bool hasSchemas = File.Exists(Path.Combine(candidatePath, "shared", "schemas", "envelope_v1.schema.json"));
        bool hasWindowsSln = File.Exists(Path.Combine(candidatePath, "windows-app", "Ecosys.sln"));
        return hasSchemas || hasWindowsSln;
    }

    public string ResolvePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("Relative path cannot be null or whitespace.", nameof(relativePath));
        }

        string normalized = relativePath
            .Trim()
            .TrimStart('/', '\\')
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);

        return Path.GetFullPath(Path.Combine(RepoRoot, normalized));
    }

    public bool FileExists(string relativePath) => File.Exists(ResolvePath(relativePath));

    public bool DirectoryExists(string relativePath) => Directory.Exists(ResolvePath(relativePath));

    public string RequireFileExists(string relativePath, string? requirementRef = null)
    {
        string fullPath = ResolvePath(relativePath);
        if (!File.Exists(fullPath))
        {
            string suffix = string.IsNullOrWhiteSpace(requirementRef) ? string.Empty : $" (Requirement: {requirementRef})";
            throw new XunitException($"Required repository artifact file missing: '{fullPath}'{suffix}");
        }

        return fullPath;
    }

    public string RequireDirectoryExists(string relativePath, string? requirementRef = null)
    {
        string fullPath = ResolvePath(relativePath);
        if (!Directory.Exists(fullPath))
        {
            string suffix = string.IsNullOrWhiteSpace(requirementRef) ? string.Empty : $" (Requirement: {requirementRef})";
            throw new XunitException($"Required repository directory missing: '{fullPath}'{suffix}");
        }

        return fullPath;
    }

    public string ReadRequiredText(string relativePath, string? requirementRef = null)
    {
        string fullPath = RequireFileExists(relativePath, requirementRef);
        return File.ReadAllText(fullPath);
    }

    public IReadOnlyList<string> EnumerateFiles(
        string relativeDir,
        string searchPattern = "*",
        SearchOption searchOption = SearchOption.AllDirectories,
        string? requirementRef = null)
    {
        string dirPath = RequireDirectoryExists(relativeDir, requirementRef);
        return Directory.EnumerateFiles(dirPath, searchPattern, searchOption)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public string FindBuiltOutput(
        string projectName,
        string exeOrDllName,
        string preferredConfiguration = "Release",
        string? requirementRef = null)
    {
        string? found = TryFindBuiltOutput(projectName, exeOrDllName, preferredConfiguration);
        if (found is not null)
        {
            return found;
        }

        string suffix = string.IsNullOrWhiteSpace(requirementRef) ? string.Empty : $" (Requirement: {requirementRef})";
        throw new XunitException(
            $"Built output '{exeOrDllName}' for project '{projectName}' was not found under " +
            $"'{Path.Combine(WindowsAppDir, projectName, "bin")}'{suffix}.");
    }

    public string RequireBuiltBinary(
        string projectName,
        string exeOrDllName,
        string? preferredConfiguration = null)
    {
        return FindBuiltOutput(projectName, exeOrDllName, preferredConfiguration ?? "Release");
    }

    public string? TryFindBuiltOutput(
        string projectName,
        string exeOrDllName,
        string preferredConfiguration = "Release")
    {
        if (string.IsNullOrWhiteSpace(projectName))
        {
            throw new ArgumentException("Project name cannot be empty.", nameof(projectName));
        }

        if (string.IsNullOrWhiteSpace(exeOrDllName))
        {
            throw new ArgumentException("Executable or assembly name cannot be empty.", nameof(exeOrDllName));
        }

        string binDir = Path.Combine(WindowsAppDir, projectName, "bin");
        if (!Directory.Exists(binDir))
        {
            return null;
        }

        string secondaryConfig = string.Equals(preferredConfiguration, "Release", StringComparison.OrdinalIgnoreCase)
            ? "Debug"
            : "Release";

        string[] configRoots =
        [
            Path.Combine(binDir, "x64", preferredConfiguration),
            Path.Combine(binDir, preferredConfiguration),
            Path.Combine(binDir, "x64", secondaryConfig),
            Path.Combine(binDir, secondaryConfig),
            binDir
        ];

        foreach (string root in configRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            // Prefer non-ref assemblies under net8.0* output folders
            string[] matches = Directory.EnumerateFiles(root, exeOrDllName, SearchOption.AllDirectories)
                .Where(path => !IsRefDirectoryPath(path))
                .OrderByDescending(path => path.Contains("win-x64", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(path => path.Contains("net8.0-windows", StringComparison.OrdinalIgnoreCase))
                .ThenBy(path => path.Length)
                .ToArray();

            if (matches.Length > 0)
            {
                return matches[0];
            }
        }

        return null;
    }

    private static bool IsRefDirectoryPath(string fullPath)
    {
        string normalized = fullPath.Replace('/', Path.DirectorySeparatorChar);
        return normalized.Contains($"{Path.DirectorySeparatorChar}ref{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains($"{Path.DirectorySeparatorChar}refint{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);
    }
}
