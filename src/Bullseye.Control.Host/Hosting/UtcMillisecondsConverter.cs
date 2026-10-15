using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// Every time the API writes is UTC with exactly three decimals, <c>2026-10-13T08:00:00.250Z</c>:
/// footage starts at a millisecond, and the segment file is asked for by that millisecond.
/// Reading takes any ISO 8601 time.
/// </summary>
public sealed class UtcMillisecondsConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDateTimeOffset();

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
    }
}
