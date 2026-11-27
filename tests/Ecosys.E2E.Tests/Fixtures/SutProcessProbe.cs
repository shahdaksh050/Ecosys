using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using Xunit.Sdk;

namespace Ecosys.E2E.Tests.Fixtures;

public sealed record CliExecutionResult(
    int ExitCode,
    string StdOut,
    string StdErr,
    TimeSpan Elapsed,
    bool TimedOut);

/// <summary>
/// Opaque-box SUT boundary probe: executes external CLI binaries with Ecosys disk-policy env vars
/// and loads built Ecosys.* assemblies via collectible AssemblyLoadContext using strictly public APIs
/// (zero InternalsVisibleTo, zero BindingFlags.NonPublic).
/// </summary>
public static class SutProcessProbe
{
    public const string PolicyNuGetPackagesDir = @"D:\.nuget\packages";
    public const string PolicyDotnetCliHomeDir = @"D:\.dotnet";

    public static IReadOnlyDictionary<string, string> CreatePolicyEnvironment(
        IReadOnlyDictionary<string, string>? overrides = null)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["NUGET_PACKAGES"] = PolicyNuGetPackagesDir,
            ["DOTNET_CLI_HOME"] = PolicyDotnetCliHomeDir,
            ["DOTNET_NOLOGO"] = "true",
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
        };

        if (overrides is not null)
        {
            foreach (KeyValuePair<string, string> kv in overrides)
            {
                env[kv.Key] = kv.Value;
            }
        }

        return env;
    }

    public static async Task<CliExecutionResult> RunCliAsync(
        string executable,
        string arguments,
        IReadOnlyDictionary<string, string>? env = null,
        TimeSpan? timeout = null,
        string? workingDirectory = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);

        var psi = new ProcessStartInfo
        {
            FileName = executable,
            Arguments = arguments ?? string.Empty,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            psi.WorkingDirectory = workingDirectory;
        }

        IReadOnlyDictionary<string, string> effectiveEnv = env ?? CreatePolicyEnvironment();
        foreach (KeyValuePair<string, string> kv in effectiveEnv)
        {
            psi.Environment[kv.Key] = kv.Value;
        }

        var sw = Stopwatch.StartNew();
        using var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{executable} {arguments}'.");
        }

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        TimeSpan effectiveTimeout = timeout ?? TimeSpan.FromSeconds(60);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(effectiveTimeout);

        bool timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            timedOut = true;
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best-effort kill on timeout.
            }
        }

        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);
        sw.Stop();

        int exitCode = timedOut ? -1 : process.ExitCode;
        return new CliExecutionResult(exitCode, stdout, stderr, sw.Elapsed, timedOut);
    }

    public static LoadedPublicAssembly LoadPublicAssembly(
        RepoArtifactLocator locator,
        string projectFolderName,
        string dllFileName,
        string? preferredConfiguration = null)
    {
        ArgumentNullException.ThrowIfNull(locator);
        string dllPath = locator.RequireBuiltBinary(projectFolderName, dllFileName, preferredConfiguration);
        return LoadPublicAssemblyFromPath(dllPath);
    }

    public static LoadedPublicAssembly LoadPublicAssemblyFromPath(string assemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        if (!File.Exists(assemblyPath))
        {
            throw new XunitException($"Target SUT assembly does not exist: '{assemblyPath}'.");
        }

        var alc = new CollectiblePublicAssemblyLoadContext(assemblyPath);
        Assembly assembly = alc.LoadFromAssemblyPath(Path.GetFullPath(assemblyPath));
        return new LoadedPublicAssembly(alc, assembly, assemblyPath);
    }
}

internal sealed class CollectiblePublicAssemblyLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;

    public CollectiblePublicAssemblyLoadContext(string mainAssemblyPath)
        : base($"EcosysE2E_{Path.GetFileNameWithoutExtension(mainAssemblyPath)}_{Guid.NewGuid():N}", isCollectible: true)
    {
        _resolver = new AssemblyDependencyResolver(mainAssemblyPath);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        string? resolvedPath = _resolver.ResolveAssemblyToPath(assemblyName);
        return resolvedPath is not null ? LoadFromAssemblyPath(resolvedPath) : null;
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        string? resolvedPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return resolvedPath is not null ? LoadUnmanagedDllFromPath(resolvedPath) : nint.Zero;
    }
}

public sealed class LoadedPublicAssembly : IDisposable
{
    private readonly CollectiblePublicAssemblyLoadContext _alc;
    public Assembly Assembly { get; }
    public string AssemblyPath { get; }

    internal LoadedPublicAssembly(CollectiblePublicAssemblyLoadContext alc, Assembly assembly, string assemblyPath)
    {
        _alc = alc;
        Assembly = assembly;
        AssemblyPath = assemblyPath;
    }

    public Type GetPublicType(string fullTypeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullTypeName);
        Type? type = Assembly.GetExportedTypes().FirstOrDefault(t => string.Equals(t.FullName, fullTypeName, StringComparison.Ordinal));
        if (type is null || !(type.IsPublic || type.IsNestedPublic))
        {
            throw new XunitException(
                $"Public contract type '{fullTypeName}' was not exported by '{Path.GetFileName(AssemblyPath)}'.");
        }

        return type;
    }

    public object? InvokePublicStatic(string fullTypeName, string methodName, params object?[] args)
    {
        Type type = GetPublicType(fullTypeName);
        MethodInfo method = ResolvePublicMethod(type, methodName, BindingFlags.Public | BindingFlags.Static, args);
        return InvokeUnwrapped(method, instance: null, args);
    }

    public object CreatePublicInstance(string fullTypeName, params object?[] args)
    {
        Type type = GetPublicType(fullTypeName);
        ConstructorInfo[] ctors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        ConstructorInfo? match = ctors.FirstOrDefault(c => ParametersMatch(c.GetParameters(), args));
        if (match is null)
        {
            throw new XunitException(
                $"No matching public constructor on '{fullTypeName}' accepting {args.Length} argument(s).");
        }

        try
        {
            return match.Invoke(args);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
            throw;
        }
    }

    public object? InvokePublicMethod(object instance, string methodName, params object?[] args)
    {
        ArgumentNullException.ThrowIfNull(instance);
        Type type = instance.GetType();
        MethodInfo method = ResolvePublicMethod(type, methodName, BindingFlags.Public | BindingFlags.Instance, args);
        return InvokeUnwrapped(method, instance, args);
    }

    public object? GetPublicProperty(object instance, string propertyName)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        PropertyInfo? prop = instance.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        if (prop is null)
        {
            throw new XunitException(
                $"Public property '{propertyName}' not found on '{instance.GetType().FullName}'.");
        }

        try
        {
            return prop.GetValue(instance);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
            throw;
        }
    }

    private static MethodInfo ResolvePublicMethod(Type type, string methodName, BindingFlags flags, object?[] args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(methodName);
        MethodInfo[] candidates = type.GetMethods(flags)
            .Where(m => string.Equals(m.Name, methodName, StringComparison.Ordinal))
            .ToArray();

        MethodInfo? match = candidates.FirstOrDefault(m => ParametersMatch(m.GetParameters(), args));
        if (match is null)
        {
            throw new XunitException(
                $"No matching public method '{type.FullName}.{methodName}' for {args.Length} argument(s).");
        }

        return match;
    }

    private static bool ParametersMatch(ParameterInfo[] parameters, object?[] args)
    {
        if (parameters.Length != args.Length)
        {
            return false;
        }

        for (int i = 0; i < parameters.Length; i++)
        {
            object? arg = args[i];
            Type paramType = parameters[i].ParameterType;
            if (arg is null)
            {
                if (paramType.IsValueType && Nullable.GetUnderlyingType(paramType) is null)
                {
                    return false;
                }
            }
            else if (!paramType.IsInstanceOfType(arg))
            {
                return false;
            }
        }

        return true;
    }

    private static object? InvokeUnwrapped(MethodInfo method, object? instance, object?[] args)
    {
        try
        {
            return method.Invoke(instance, args);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
            throw;
        }
    }

    public void Dispose()
    {
        _alc.Unload();
    }
}
