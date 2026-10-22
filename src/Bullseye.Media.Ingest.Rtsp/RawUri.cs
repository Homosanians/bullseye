namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// An address that prints as it was written. <see cref="Uri.ToString"/> normalises (it unescapes what is
/// not reserved, and escapes a stray '%'), and the RTSP library writes the request line with it, so a login
/// put into a path as the camera reads it raw would reach the camera changed. Because the text goes onto the
/// wire as it stands, a space, a control character or DEL in it is refused: a line break in a password would
/// end the request line and start another.
/// </summary>
internal sealed class RawUri : Uri
{
    public RawUri(string text)
        : base(Checked(text), UriKind.Absolute)
    {
    }

    public override string ToString() => OriginalString;

    private static string Checked(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Any(character => character <= ' ' || character == '\u007F'))
        {
            throw new ArgumentException("The address holds a space or a control character, which is never written to the wire as it is.", nameof(text));
        }

        return text;
    }
}
