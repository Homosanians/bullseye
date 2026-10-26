using System.Globalization;
using Bullseye.Control.Onvif;

namespace Bullseye.Tools.CameraProbe;

/// <summary>One encoder configuration as the second media service listed it for a profile.</summary>
public sealed record ListedEncoder(string? Token, string? Encoding, int? Width, int? Height, double? FrameRate, int? GovLength);

/// <summary>
/// What a camera says about the encoder configuration of one profile: the token the profile names on each media
/// service, what the second media service lists when asked for that profile, and what the code would pick.
/// All of it is the camera's text, so it is cleaned before it is printed.
/// </summary>
public sealed record ProfileEncoderReport(
    string ProfileToken,
    string? Media1Token,
    string? Media2Token,
    IReadOnlyList<ListedEncoder> Listed,
    string Picked);

/// <summary>The <c>encoders</c> mode: shows, per profile, whether a camera answers the encoder configuration request for that profile or for all.</summary>
public static class EncoderProbe
{
    public const string Header = "| Camera | Profile | Encoder token (media 1) | Encoder token (media 2) | Media 2 lists | Listed token | Listed codec | Listed size | Listed fps | Listed GOP | The code picks |";

    public const string Rule = "| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |";

    public static async Task<IReadOnlyList<ProfileEncoderReport>> ReadAsync(OnvifClient client, Uri media, Uri? media2, IReadOnlyList<MediaProfile> profiles, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(profiles);
        var config = new StreamConfig(client, media, media2);
        var reports = new List<ProfileEncoderReport>();
        foreach (MediaProfile profile in profiles)
        {
            string token = profile.Token;
            string? first = await Quietly(() => client.GetOwnEncoderTokenAsync(media, media2: false, token, cancellation)).ConfigureAwait(false);
            string? second = media2 is null ? null : await Quietly(() => client.GetOwnEncoderTokenAsync(media2, media2: true, token, cancellation)).ConfigureAwait(false);
            var listed = new List<ListedEncoder>();
            if (media2 is not null)
            {
                foreach (System.Xml.Linq.XElement element in await Quietly(() => client.ListEncoderConfigurationsAsync(media2, token, cancellation)).ConfigureAwait(false) ?? [])
                {
                    EncoderSettings read = EncoderXml.Read(element, media2: true);
                    listed.Add(new ListedEncoder(element.Attribute("token")?.Value, read.Encoding, read.Width, read.Height, read.FrameRate, read.GovLength));
                }
            }

            string picked;
            try
            {
                EncoderSettings chosen = await config.GetCurrentAsync(token, cancellation).ConfigureAwait(false);
                picked = string.Create(CultureInfo.InvariantCulture, $"{chosen.Encoding} {chosen.Width}x{chosen.Height} {chosen.FrameRate:0.##} fps GOP {chosen.GovLength}");
            }
            catch (OnvifException)
            {
                picked = "none: it refuses to guess";
            }

            reports.Add(new ProfileEncoderReport(token, first, second, listed, picked));
        }

        return reports;
    }

    /// <summary>The table rows of one camera. Every piece the camera supplied goes through <paramref name="clean"/>.</summary>
    public static IEnumerable<string> Rows(string camera, IReadOnlyList<ProfileEncoderReport> reports, Func<string?, string> clean)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(clean);
        string Cell(string? text) => text is null ? "(none)" : clean(text) is { Length: > 0 } cleaned ? cleaned : "(empty)";
        string Number<T>(T? value) where T : struct, IFormattable => value is { } given ? given.ToString(null, CultureInfo.InvariantCulture) : "?";

        foreach (ProfileEncoderReport report in reports)
        {
            string head = $"| {camera} | {Cell(report.ProfileToken)} | {Cell(report.Media1Token)} | {Cell(report.Media2Token)} | {report.Listed.Count.ToString(CultureInfo.InvariantCulture)} |";
            if (report.Listed.Count == 0)
            {
                yield return $"{head} | | | | | | {clean(report.Picked)} |";
                continue;
            }

            for (int i = 0; i < report.Listed.Count; i++)
            {
                ListedEncoder item = report.Listed[i];
                string size = item.Width is { } w && item.Height is { } h ? string.Create(CultureInfo.InvariantCulture, $"{w}x{h}") : "?";
                yield return $"{head} {Cell(item.Token)} | {Cell(item.Encoding)} | {size} | {Number(item.FrameRate)} | {Number(item.GovLength)} | {(i == 0 ? clean(report.Picked) : string.Empty)} |";
            }
        }
    }

    private static async Task<T?> Quietly<T>(Func<Task<T>> read)
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (OnvifException)
        {
            return default;
        }
    }
}
