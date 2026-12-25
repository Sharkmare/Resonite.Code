namespace Resonite.Code.Scripting;

// Review gets a null type when the checker did not learn it.
public sealed record ScriptLanguage(Func<string, ScriptProgram> Parse, ScriptWording Wording, Func<OperatorUse, string?, ScriptFinding?> Review);
