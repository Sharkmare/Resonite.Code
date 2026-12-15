namespace Resonite.Code.Tests;

/// <summary>A fact that needs an environment variable, skipped while the variable is unset or empty.</summary>
public sealed class EnvironmentFactAttribute : FactAttribute
{
    public EnvironmentFactAttribute(string variable)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)))
            Skip = $"{variable} is not set";
    }
}
