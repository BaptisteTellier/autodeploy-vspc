using System.Globalization;
using Newtonsoft.Json.Linq;

namespace AutodeployVspc.Seed;

/// <summary>
/// The few PowerShell coercions autodeploy.ps1 relies on, applied to JSON tokens.
/// </summary>
internal static class PsCompat
{
    /// <summary>PowerShell <c>[string]$value</c> for a value read by ConvertFrom-Json.</summary>
    public static string ToPsString(JToken? token)
    {
        if (token is null) return string.Empty;
        return token.Type switch
        {
            JTokenType.Null or JTokenType.Undefined => string.Empty,
            JTokenType.String => (string)token!,
            JTokenType.Boolean => (bool)token ? "True" : "False",
            JTokenType.Integer => ((JValue)token).Value is System.Numerics.BigInteger big
                ? big.ToString(CultureInfo.InvariantCulture)
                : Convert.ToInt64(((JValue)token).Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            JTokenType.Float => Convert.ToDouble(((JValue)token).Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            JTokenType.Array => string.Join(" ", ((JArray)token).Select(ToPsString)),
            _ => token.ToString(Newtonsoft.Json.Formatting.None),
        };
    }

    /// <summary>PowerShell truthiness (<c>if ($value)</c>) for a JSON value.</summary>
    public static bool IsTruthy(JToken? token) => token?.Type switch
    {
        null or JTokenType.Null or JTokenType.Undefined => false,
        JTokenType.Boolean => (bool)token,
        JTokenType.String => ((string)token!).Length > 0,
        JTokenType.Integer => Convert.ToDecimal(((JValue)token).Value, CultureInfo.InvariantCulture) != 0,
        JTokenType.Float => Convert.ToDouble(((JValue)token).Value, CultureInfo.InvariantCulture) != 0,
        JTokenType.Array => ((JArray)token).Count > 0,
        _ => true,
    };

    /// <summary><c>@($value)</c>: null gives an empty list, a scalar a one-item list.</summary>
    public static List<JToken?> ToList(JToken? token)
    {
        if (token is null || token.Type == JTokenType.Null) return new List<JToken?>();
        if (token is JArray array) return array.Select(t => (JToken?)t).ToList();
        return new List<JToken?> { token };
    }
}
