using Resonite.Code.CatalogGenerator;
using Xunit.Sdk;

namespace Resonite.Code.Tests;

/// <summary>A fact that reads the Resonite install, skipped without one unless RESONITE_CODE_REQUIRE_INSTALL=1.</summary>
public sealed class InstallFactAttribute : FactAttribute
{
    public const string RequireVariable = "RESONITE_CODE_REQUIRE_INSTALL";

    public InstallFactAttribute()
    {
        if (EngineInstall.FindDirectory(null) is null && Environment.GetEnvironmentVariable(RequireVariable) != "1")
            Skip = "no Resonite install";
    }

    /// <summary>The install directory, or a failure when RESONITE_CODE_REQUIRE_INSTALL=1 ran a test without one.</summary>
    public static string RequiredDirectory() =>
        EngineInstall.FindDirectory(null) ?? throw new XunitException($"no Resonite install found and {RequireVariable}=1");
}
