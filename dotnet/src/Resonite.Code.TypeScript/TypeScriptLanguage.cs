using Resonite.Code.Catalogs;
using Resonite.Code.Scripting;
using Resonite.Code.Syntax;
using Resonite.Code.TypeScript.Syntax;

namespace Resonite.Code.TypeScript;

public static class Transpiler
{
    internal static readonly ScriptLanguage Language = new(TsParser.Parse, TypeScriptWording.Instance);

    public static TranspileResult Transpile(string source) => ScriptTranspiler.Transpile(source, Language);
}

public static class TypeScriptCheck
{
    public static ScriptCheckResult Check(string source, Catalog catalog, IEnumerable<ModuleDeclaration>? libraryModules = null) =>
        ScriptCheck.Check(source, Transpiler.Language, catalog, libraryModules);
}
