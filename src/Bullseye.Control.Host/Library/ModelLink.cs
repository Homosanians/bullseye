namespace Bullseye.Control.Host.Library;

/// <summary>A link an admin gives to a model's file.</summary>
public static class ModelLink
{
    /// <summary>The other formats models are shared in, by their file's ending: none can be read as ONNX.</summary>
    private static readonly string[] OtherFormats = [".pt", ".pth", ".safetensors", ".ckpt", ".tflite", ".h5", ".keras", ".pb", ".mlmodel", ".mlpackage", ".engine", ".torchscript", ".zip"];

    /// <summary>Whether the address names a file of another format, so that it need not be fetched to be refused.</summary>
    public static bool IsOtherFormat(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return OtherFormats.Any(ending => address.AbsolutePath.EndsWith(ending, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The address the file is fetched from, or null when the link cannot be used: it must be https, and carry no login. A link to a file's
    /// page on the two sites models are mostly shared on, which is what people copy from the browser, is read as the file itself.
    /// </summary>
    public static Uri? Read(string? link)
    {
        if (!Uri.TryCreate(link?.Trim(), UriKind.Absolute, out Uri? address)
            || address.Scheme != Uri.UriSchemeHttps
            || address.UserInfo.Length > 0
            || address.Host.Length == 0)
        {
            return null;
        }

        string? file = address.Host switch
        {
            "huggingface.co" => "resolve",
            "github.com" => "raw",
            _ => null,
        };

        // <owner>/<repository>/blob/<branch>/<file>
        string[] parts = address.AbsolutePath.Split('/');
        if (file is null || parts.Length < 6 || parts[3] != "blob")
        {
            return address;
        }

        parts[3] = file;
        return new UriBuilder(address) { Path = string.Join('/', parts) }.Uri;
    }
}
