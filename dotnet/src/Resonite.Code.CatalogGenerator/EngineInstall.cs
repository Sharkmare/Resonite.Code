using System.Reflection;
using System.Runtime.InteropServices;

namespace Resonite.Code.CatalogGenerator;

public sealed class EngineInstallException(string message) : Exception(message);

/// <summary>One install's engine assemblies loaded as metadata, so no engine code runs.</summary>
public sealed class EngineInstall : IDisposable
{
    public const string DirectoryVariable = "RESONITE_PATH";
    public const string SteamDefault = @"C:\Program Files (x86)\Steam\steamapps\common\Resonite";
    private const string DataModelAttribute = "Elements.Data.DataModelAssemblyAttribute";
    private const string BuildVersionFile = "Build.version";

    private readonly MetadataLoadContext context;
    private readonly IReadOnlyList<Assembly> installAssemblies;

    private EngineInstall(string directory, MetadataLoadContext context, IReadOnlyList<Assembly> dataModelAssemblies, IReadOnlyList<Assembly> installAssemblies, string engineVersion)
    {
        Directory = directory;
        this.context = context;
        this.installAssemblies = installAssemblies;
        DataModelAssemblies = dataModelAssemblies;
        EngineVersion = engineVersion;
    }

    public string Directory { get; }

    // The assemblies the engine registers as data model types (EngineInitializer: DataModelAssemblyAttribute).
    public IReadOnlyList<Assembly> DataModelAssemblies { get; }

    public string EngineVersion { get; }

    // A requested directory is the only one tried; without one, RESONITE_PATH and then Steam's default.
    public static string? FindDirectory(string? requested)
    {
        if (!string.IsNullOrEmpty(requested))
            return File.Exists(Path.Combine(requested, "FrooxEngine.dll")) ? requested : null;
        foreach (var candidate in new[] { Environment.GetEnvironmentVariable(DirectoryVariable), SteamDefault })
            if (!string.IsNullOrEmpty(candidate) && File.Exists(Path.Combine(candidate, "FrooxEngine.dll")))
                return candidate;
        return null;
    }

    public static EngineInstall Open(string directory)
    {
        if (!File.Exists(Path.Combine(directory, "FrooxEngine.dll")))
            throw new EngineInstallException($"{directory} holds no FrooxEngine.dll");

        var installAssemblies = System.IO.Directory.EnumerateFiles(directory, "*.dll").Where(IsManagedAssembly).ToList();
        var installNames = installAssemblies.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var frameworkAssemblies = SharedFrameworkDirectories()
            .SelectMany(frameworkDirectory => System.IO.Directory.EnumerateFiles(frameworkDirectory, "*.dll"))
            .Where(path => !installNames.Contains(Path.GetFileName(path)))
            .Where(IsManagedAssembly);
        var context = new MetadataLoadContext(new NameResolver(installAssemblies.Concat(frameworkAssemblies)), "System.Private.CoreLib");

        var loaded = new List<Assembly>();
        foreach (var path in installAssemblies)
        {
            try
            {
                loaded.Add(context.LoadFromAssemblyPath(path));
            }
            catch (Exception exception) when (exception is BadImageFormatException or FileLoadException)
            {
            }
        }

        loaded.Sort((left, right) => StringComparer.Ordinal.Compare(left.GetName().Name, right.GetName().Name));
        var dataModel = loaded.Where(assembly => assembly.GetCustomAttributesData().Any(attribute => attribute.AttributeType.FullName == DataModelAttribute)).ToList();
        if (dataModel.Count == 0)
            throw new EngineInstallException($"{directory} holds no data model assembly");
        var versionPath = Path.Combine(directory, BuildVersionFile);
        var version = File.Exists(versionPath) ? File.ReadAllText(versionPath).Trim() : "";
        return new EngineInstall(directory, context, dataModel, loaded, version);
    }

    // Searches every assembly of the install: a runtime node of ProtoFlux.Core lives outside the data model.
    public Type? FindType(string fullName)
    {
        foreach (var assembly in installAssemblies)
            if (assembly.GetType(fullName) is { } type)
                return type;
        return null;
    }

    /// <summary>FindType, then the runtime's own core library, for the primitives a signature names.</summary>
    public Type? ResolveType(string fullName) => FindType(fullName) ?? context.CoreAssembly?.GetType(fullName);

    public Type RequireType(string fullName) => FindType(fullName) ?? throw new EngineInstallException($"the install has no type {fullName}");

    public void Dispose() => context.Dispose();

    // The running runtime's shared frameworks of the same version: the engine targets the runtime it ships for,
    // and a desktop assembly may reference Microsoft.WindowsDesktop.App.
    private static IEnumerable<string> SharedFrameworkDirectories()
    {
        var runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        yield return runtimeDirectory;
        var version = Path.GetFileName(runtimeDirectory);
        var sharedDirectory = Path.GetDirectoryName(Path.GetDirectoryName(runtimeDirectory));
        if (sharedDirectory is null)
            yield break;
        foreach (var framework in System.IO.Directory.EnumerateDirectories(sharedDirectory))
        {
            var sameVersion = Path.Combine(framework, version);
            if (System.IO.Directory.Exists(sameVersion) && !string.Equals(sameVersion, runtimeDirectory, StringComparison.OrdinalIgnoreCase))
                yield return sameVersion;
        }
    }

    /// <summary>Resolves by simple name, since some assemblies target another platform's mscorlib.</summary>
    private sealed class NameResolver(IEnumerable<string> paths) : MetadataAssemblyResolver
    {
        private readonly Dictionary<string, string> pathsByName = paths
            .GroupBy(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        public override Assembly? Resolve(MetadataLoadContext context, System.Reflection.AssemblyName assemblyName) =>
            assemblyName.Name is { } name && pathsByName.TryGetValue(name, out var path) ? context.LoadFromAssemblyPath(path) : null;
    }

    private static bool IsManagedAssembly(string path)
    {
        try
        {
            System.Reflection.AssemblyName.GetAssemblyName(path);
            return true;
        }
        catch (Exception exception) when (exception is BadImageFormatException or FileLoadException)
        {
            return false;
        }
    }
}
