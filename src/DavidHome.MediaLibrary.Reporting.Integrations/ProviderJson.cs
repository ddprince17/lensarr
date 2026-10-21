using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Integrations;

/// <summary>Tolerant optional-field parsing and strict required-identity parsing for provider payloads.</summary>
public static class ProviderJson
{
    /// <summary>Reads an optional property without treating missing values as valid required identities.</summary>
    /// <param name="e">The provider JSON object or array to inspect.</param>
    /// <param name="name">A display name or optional provider JSON property name.</param>
    /// <returns>The property value, or an undefined JSON element when absent.</returns>
    public static JsonElement Get(this JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            if (e.TryGetProperty(name, out var value))
            {
                return value;
            }
            foreach (var property in e.EnumerateObject())
            {
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return property.Value;
                }
            }
        }
        return default;
    }

    /// <summary>Reads an optional string or number as text using the specified fallback.</summary>
    /// <param name="e">The provider JSON object or array to inspect.</param>
    /// <param name="name">A display name or optional provider JSON property name.</param>
    /// <param name="fallback">The value to return when an optional property is absent or invalid.</param>
    /// <returns>Reads an optional string or number as text using the specified fallback.</returns>
    public static string Text(this JsonElement e, string name, string fallback = "") => e.Get(name).ValueKind is JsonValueKind.String or JsonValueKind.Number
        ? e.Get(name).ToString() : fallback;
    /// <summary>Requires a nonempty provider identity before a snapshot can be committed.</summary>
    /// <param name="e">The provider JSON object or array to inspect.</param>
    /// <param name="name">A display name or optional provider JSON property name.</param>
    /// <returns>The source identifier, or a domain error when missing.</returns>
    public static string RequiredId(this JsonElement e, string name)
    {
        return RequiredId(e.Text(name), name);
    }

    internal static string RequiredId(string? id, string name) => !string.IsNullOrWhiteSpace(id) ? id :
        throw new ReportingException($"The provider response is missing {name}.", 502);
    /// <summary>Normalizes GUID-form source identifiers to compact lowercase form.</summary>
    /// <param name="e">The provider JSON object or array to inspect.</param>
    /// <param name="name">A display name or optional provider JSON property name.</param>
    /// <returns>Normalizes GUID-form source identifiers to compact lowercase form.</returns>
    public static string GuidText(this JsonElement e, string name) => Guid.TryParse(e.Text(name), out var id) ? id.ToString("N") : e.Text(name);
    /// <summary>Reads a finite numeric value and rejects non-finite or invalid duration evidence.</summary>
    /// <param name="e">The provider JSON object or array to inspect.</param>
    /// <param name="name">A display name or optional provider JSON property name.</param>
    /// <returns>The finite number, or null when it is absent or invalid.</returns>
    public static double? Number(this JsonElement e, string name) => double.TryParse(e.Text(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && double.IsFinite(result) ? result : null;
    /// <summary>Reads an optional integer using the fallback for absent or invalid values.</summary>
    /// <param name="e">The provider JSON object or array to inspect.</param>
    /// <param name="name">A display name or optional provider JSON property name.</param>
    /// <param name="fallback">The value to return when an optional property is absent or invalid.</param>
    /// <returns>Reads an optional integer using the fallback for absent or invalid values.</returns>
    public static int Int(this JsonElement e, string name, int fallback = 0) => int.TryParse(e.Text(name), out var result) ? result : fallback;
    /// <summary>Reads provider boolean values represented as booleans, true text or one.</summary>
    /// <param name="e">The provider JSON object or array to inspect.</param>
    /// <param name="name">A display name or optional provider JSON property name.</param>
    /// <returns>Reads provider boolean values represented as booleans, true text or one.</returns>
    public static bool Bool(this JsonElement e, string name) => e.Get(name).ValueKind == JsonValueKind.True || e.Text(name) == "1" || e.Text(name).Equals("true", StringComparison.OrdinalIgnoreCase);
    /// <summary>Reads an optional JSON array without inventing missing elements.</summary>
    /// <param name="e">The provider JSON object or array to inspect.</param>
    /// <param name="name">A display name or optional provider JSON property name.</param>
    /// <returns>Array elements, or an empty array when the property is absent or not an array.</returns>
    public static JsonElement[] Array(this JsonElement e, string name) => e.Get(name).ValueKind == JsonValueKind.Array ? [.. e.Get(name).EnumerateArray()] : [];
    /// <summary>Reads elements from a provider JSON array.</summary>
    /// <param name="e">The provider JSON object or array to inspect.</param>
    /// <returns>Reads elements from a provider JSON array.</returns>
    public static JsonElement[] Elements(this JsonElement e) => e.ValueKind == JsonValueKind.Array ? [.. e.EnumerateArray()] : [];
    /// <summary>Reads nonempty string or named metadata values from an optional provider array.</summary>
    /// <param name="e">The provider JSON object or array to inspect.</param>
    /// <param name="name">A display name or optional provider JSON property name.</param>
    /// <returns>Reads nonempty string or named metadata values from an optional provider array.</returns>
    public static string[] Strings(this JsonElement e, string name) =>
    [
        .. e.Array(name).Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : x.Text("tag", x.Text("name"))).Where(x => x.Length > 0)
    ];
    /// <summary>Reads a source timestamp in supported UTC epoch or date formats.</summary>
    /// <param name="e">The provider JSON object or array to inspect.</param>
    /// <param name="name">A display name or optional provider JSON property name.</param>
    /// <returns>The source timestamp, or null when unavailable or invalid.</returns>
    public static DateTimeOffset? Date(this JsonElement e, string name)
    {
        var raw = e.Text(name);
        if (long.TryParse(raw, out var unix) && unix > 0 && unix < 253402300800)
        {
            return DateTimeOffset.FromUnixTimeSeconds(unix);
        }
        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value) ? value.ToUniversalTime() : null;
    }
}
