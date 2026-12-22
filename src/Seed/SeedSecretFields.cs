using Newtonsoft.Json.Linq;

namespace AutodeployVspc.Seed;

/// <summary>
/// The secret fields of a seed configuration (same list as autodeploy-web SecretFields /
/// SecretNestedFields, plus the uploaded licence). Used to keep a configuration without
/// its secrets, for "duplicate this build".
/// </summary>
public static class SeedSecretFields
{
    public static readonly string[] TopLevel =
    {
        "VeeamAdminPassword", "VeeamAdminMfaSecretKey",
        "VeeamSoPassword", "VeeamSoMfaSecretKey", "VeeamSoRecoveryToken",
        "DomainOneTimePassword", "DomainKerberosTicketBase64",
        SeedConfig.LicenseBase64Key,
    };

    /// <summary>A copy of the configuration with every secret removed.</summary>
    public static JObject WithoutSecrets(JObject config)
    {
        var copy = (JObject)config.DeepClone();
        foreach (var prop in copy.Properties().ToList())
        {
            if (TopLevel.Contains(prop.Name, StringComparer.OrdinalIgnoreCase)) prop.Remove();
        }
        // A single object is accepted like a one-element array (PowerShell @()), and every
        // casing of a key is visited, so no shape of the configuration keeps a secret.
        foreach (var user in Objects(copy, "Users"))
        {
            Remove(user, "password");
            Remove(user, "mfaSecretKey");
            foreach (var key in Objects(user, "apiKeys")) Remove(key, "value");
        }
        return copy;
    }

    /// <summary>The objects under every property called <paramref name="name"/> (any casing), array or single object.</summary>
    private static IEnumerable<JObject> Objects(JObject parent, string name) => parent.Properties()
        .Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
        .SelectMany(p => PsCompat.ToList(p.Value))
        .OfType<JObject>()
        .ToList();

    private static void Remove(JObject o, string name)
    {
        foreach (var prop in o.Properties().Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            prop.Remove();
        }
    }
}
