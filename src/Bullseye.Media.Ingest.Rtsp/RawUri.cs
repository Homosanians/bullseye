namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// An address that prints as it was written. <see cref="Uri.ToString"/> normalises (it unescapes what is
/// not reserved, and escapes a stray '%'), and the RTSP library writes the request line with it, so a login
/// put into a path as the camera reads it raw would reach the camera changed.
/// </summary>
internal sealed class RawUri(string text) : Uri(text, UriKind.Absolute)
{
    public override string ToString() => OriginalString;
}
