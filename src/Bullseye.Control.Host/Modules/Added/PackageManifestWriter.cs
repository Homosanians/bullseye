using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;

namespace Bullseye.Control.Host.Modules.Added;

/// <summary>
/// Writes a manifest in the form a module sends its own in, for the store: what is in force may be put together of two that were sent, so
/// there is no text of a module to keep. <see cref="PackageManifestReader.ReadWritten"/> reads it back equal.
/// </summary>
public static class PackageManifestWriter
{
    /// <summary>The text is stored and never put into a page, so letters of every language stay as they are.</summary>
    private static readonly JsonWriterOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Write(PackageManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer, Plain))
        {
            json.WriteStartObject();
            json.WriteNumber("schema", 1);
            json.WriteString("id", manifest.Id);
            json.WriteString("version", manifest.Version);
            WriteName(json, manifest.Name);
            json.WriteString("author", manifest.Author);
            json.WriteStartArray("rights");
            foreach (string right in ModuleRightRules.NamesOf(manifest.Rights))
            {
                json.WriteStringValue(right);
            }

            json.WriteEndArray();
            json.WriteStartArray("events");
            foreach (PackageEvent each in manifest.Events)
            {
                json.WriteStartObject();
                json.WriteString("kind", each.Kind);
                WriteName(json, each.Name);
                if (each.Icon is { } icon)
                {
                    json.WriteString("icon", icon);
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteName(Utf8JsonWriter json, ModuleWords name)
    {
        json.WriteStartObject("name");
        foreach ((string language, string words) in name.ByLanguage)
        {
            json.WriteString(language, words);
        }

        json.WriteEndObject();
    }
}
