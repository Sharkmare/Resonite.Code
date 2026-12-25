namespace Resonite.Code.Scripting;

// Parse throws ScriptSyntaxException.
public sealed record ScriptLanguage(Func<string, ScriptProgram> Parse, ScriptWording Wording);
