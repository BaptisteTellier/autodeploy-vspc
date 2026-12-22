namespace AutodeployVspc.Seed;

/// <summary>
/// A configuration error. The message names the key and the rule, never the value
/// (same rule as autodeploy.ps1), so it can be shown and logged safely.
/// </summary>
public sealed class SeedValidationException : Exception
{
    public SeedValidationException(string message) : base(message) { }
}
