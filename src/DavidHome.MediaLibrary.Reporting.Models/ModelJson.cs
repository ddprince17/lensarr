using System.Text.Json;
using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Shared JSON serialization settings and helpers for persisted documents.</summary>
public static class ModelJson
{
    /// <summary>The shared camel-case JSON options with string-enum conversion for persisted documents.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>Serializes an entity replacement for an atomic document transaction.</summary>
    /// <param name="entity">The application document to persist.</param>
    /// <returns>The stored type, stable identifier and shared-format serialized entity.</returns>
    /// <typeparam name="T">The stored entity or result element type.</typeparam>
    public static StoredChange Change<T>(T entity) where T : Entity =>
        new(typeof(T).Name, entity.Id, JsonSerializer.Serialize(entity, Options));
}
