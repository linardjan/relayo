using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Relayo.Core.Data;

/// <summary>
/// Значение-документ в одной колонке nvarchar(max) как JSON (camelCase): график работы, цели SLA. Сравнение — по JSON,
/// чтобы EF замечал изменения внутри списка.
/// </summary>
internal static class JsonValue<T> where T : class
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static readonly ValueConverter<T?, string?> Converter = new(
        v => v == null ? null : JsonSerializer.Serialize(v, Options),
        s => s == null ? null : JsonSerializer.Deserialize<T>(s, Options));

    public static readonly ValueComparer<T?> Comparer = new(
        (x, y) => Serialize(x) == Serialize(y),
        v => Serialize(v).GetHashCode(StringComparison.Ordinal),
        v => v == null ? null : JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, Options), Options));

    private static string Serialize(T? v) => v == null ? string.Empty : JsonSerializer.Serialize(v, Options);
}
