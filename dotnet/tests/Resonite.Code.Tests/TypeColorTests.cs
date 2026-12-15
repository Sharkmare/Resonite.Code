using System.Reflection;
using System.Runtime.Loader;
using Resonite.Code.LanguageServer;
using Xunit.Abstractions;

namespace Resonite.Code.Tests;

public sealed class TypeColorTests(ITestOutputHelper output)
{
    // Worked by hand from DatatypeColorHelper.GetTypeColor, so a wrong port fails here even where no install is found.
    [Theory]
    [InlineData("bool", "#4d4d4d")]
    [InlineData("int", "#00ea00")]
    [InlineData("long", "#00ff00")]
    [InlineData("sbyte", "#00bf00")]
    [InlineData("uint", "#00ea75")]
    [InlineData("float", "#00bfbf")]
    [InlineData("double", "#00ffff")]
    [InlineData("float3", "#00bfbf")]
    [InlineData("int2", "#00ea00")]
    [InlineData("float4x4", "#00bfbf")]
    [InlineData("floatQ", "#0060bf")]
    [InlineData("doubleQ", "#0080ff")]
    [InlineData("string", "#a31515")]
    [InlineData("char", "#a36f15")]
    [InlineData("color", "#ffff00")]
    [InlineData("colorX", "#ff8000")]
    [InlineData("Slot", "#bfff80")]
    [InlineData("User", "#ff80ff")]
    public void ATypeHasTheEnginesColour(string type, string hex) => Assert.Equal(hex, TypeColors.Of(type).Hex);

    // The CRC-32 is the standard one (polynomial 0xEDB88320): "123456789" checks to 0xCBF43926.
    [Fact]
    public void TheHueOfAnyOtherTypeComesFromTheStandardCrc32() => Assert.Equal(0xCBF43926u, TypeColors.Crc32("123456789"));

    [Fact]
    public void ADarkColourIsLiftedOnlyAsFarAsContrastNeeds()
    {
        var dark = TypeColors.ParseHex("#1e1e1e")!.Value;
        var light = TypeColors.ParseHex("#ffffff")!.Value;
        var boolean = TypeColors.Of("bool");
        var lifted = TypeColors.Legible(boolean, dark);
        Assert.True(TypeColors.Contrast(boolean, dark) < 4.5);
        Assert.True(TypeColors.Contrast(lifted, dark) >= 4.5);
        Assert.True(lifted.R > boolean.R, "on a dark page the colour moves toward white");
        Assert.True(TypeColors.Contrast(TypeColors.Legible(boolean, dark), dark) < TypeColors.Contrast(TypeColors.Legible(boolean, dark, 7), dark),
            "it moves no further than the contrast asked for");
        Assert.Equal(TypeColors.Of("float").Hex, TypeColors.Legible(TypeColors.Of("float"), dark).Hex);
        var onLight = TypeColors.Legible(TypeColors.Of("float"), light);
        Assert.True(TypeColors.Contrast(onLight, light) >= 4.5 && onLight.G < TypeColors.Of("float").G, "on a light page it moves toward black");
    }

    // Runs the installed engine's own GetTypeColor; without an install it checks nothing and says so.
    [Fact]
    public void EveryColourMatchesTheEngineRunningItsOwnCode()
    {
        var install = CatalogGenerator.EngineInstall.FindDirectory(null);
        if (install is null)
        {
            Assert.True(Environment.GetEnvironmentVariable(GeneratedCatalogFixture.RequireVariable) != "1", "no Resonite install found");
            output.WriteLine("no Resonite install found: this test checked nothing");
            return;
        }

        var context = new InstallLoadContext(install);
        try
        {
            var engine = context.LoadFromAssemblyPath(Path.Combine(install, "FrooxEngine.dll"));
            var elements = context.LoadFromAssemblyPath(Path.Combine(install, "Elements.Core.dll"));
            var helper = engine.GetType("FrooxEngine.ProtoFlux.DatatypeColorHelper", throwOnError: true)!;
            var getTypeColor = helper.GetMethod("GetTypeColor", [typeof(Type)])!;
            var cases = new List<(string Written, string? ClrName, Type Type)>
            {
                ("bool", null, typeof(bool)), ("char", null, typeof(char)), ("string", null, typeof(string)),
                ("sbyte", null, typeof(sbyte)), ("short", null, typeof(short)), ("int", null, typeof(int)), ("long", null, typeof(long)),
                ("byte", null, typeof(byte)), ("ushort", null, typeof(ushort)), ("uint", null, typeof(uint)), ("ulong", null, typeof(ulong)),
                ("float", null, typeof(float)), ("double", null, typeof(double)), ("decimal", null, typeof(decimal)),
            };
            foreach (var name in new[] { "float2", "float3", "double4", "int3", "bool2", "uint4", "floatQ", "doubleQ", "float4x4", "double3x3", "color", "colorX" })
                cases.Add((name, null, elements.GetType("Elements.Core." + name, throwOnError: true)!));
            foreach (var name in new[] { "Slot", "User", "IButton", "Mesh", "IField`1", "ValueField`1", "BoxCollider", "ITexture2D" })
                cases.Add((name.Split('`')[0], name, engine.GetType("FrooxEngine." + name, throwOnError: true)!));
            cases.Add(("Uri", "Uri", typeof(Uri)));

            var checkedCount = 0;
            foreach (var (written, clrName, type) in cases)
            {
                var engineColor = getTypeColor.Invoke(null, [type])!;
                var expected = Channels(engineColor);
                var ported = TypeColors.Of(written, clrName);
                Assert.True(Near(expected, ported), $"{written}: engine {expected}, ported {ported}");
                checkedCount++;
            }

            var nullable = Channels(getTypeColor.Invoke(null, [typeof(int?)])!);
            Assert.True(Near(nullable, TypeColors.Nullable(TypeColors.Of("int"))), $"int?: engine {nullable}");
            output.WriteLine($"{checkedCount + 1} types compared with the engine at {install}");
        }
        finally
        {
            context.Unload();
        }
    }

    private static bool Near(Rgba expected, Rgba ported) =>
        Math.Abs(expected.R - ported.R) < 1e-5 && Math.Abs(expected.G - ported.G) < 1e-5 && Math.Abs(expected.B - ported.B) < 1e-5 && Math.Abs(expected.A - ported.A) < 1e-5;

    // colorX keeps its channels in a `color` baseColor with r, g, b and a.
    private static Rgba Channels(object colorX)
    {
        var baseColor = colorX.GetType().GetField("baseColor", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(colorX)!;
        float Read(string channel) => (float)baseColor.GetType().GetField(channel, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(baseColor)!;
        return new Rgba(Read("r"), Read("g"), Read("b"), Read("a"));
    }

    private sealed class InstallLoadContext(string directory) : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            var path = Path.Combine(directory, name.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }
}
