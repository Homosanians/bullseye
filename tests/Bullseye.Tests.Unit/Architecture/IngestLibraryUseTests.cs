using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Bullseye.Tests.Unit.Architecture;

/// <summary>
/// The RTSP library does the messaging and the transport of the ingest driver. Its video
/// depacketizers keep buffers that a camera can grow without limit, so the driver has its
/// own, and must never name the library's again.
/// </summary>
public class IngestLibraryUseTests
{
    private static readonly string[] Banned = ["Rtsp.Rtp.H264Payload", "Rtsp.Rtp.H265Payload"];

    [Fact]
    public void The_check_finds_the_library_types_the_driver_does_use()
    {
        IReadOnlyList<string> found = TypeReferences(Assembly.Load("Bullseye.Media.Ingest.Rtsp"));

        Assert.Contains("Rtsp.Sdp.SdpFile", found);
        Assert.Contains("Rtsp.Messages.RtspRequest", found);
    }

    [Fact]
    public void The_check_finds_the_depacketizers_where_they_are_named()
    {
        // This test assembly names them here, so that the check below is known to see such a reference.
        string[] named = [typeof(global::Rtsp.Rtp.H264Payload).FullName!, typeof(global::Rtsp.Rtp.H265Payload).FullName!];

        IReadOnlyList<string> found = TypeReferences(typeof(IngestLibraryUseTests).Assembly);

        Assert.Equal(Banned, named);
        Assert.Equal(Banned, found.Intersect(Banned, StringComparer.Ordinal));
    }

    [Fact]
    public void The_ingest_driver_does_not_name_the_librarys_video_depacketizers()
    {
        IReadOnlyList<string> found = TypeReferences(Assembly.Load("Bullseye.Media.Ingest.Rtsp"));

        Assert.Empty(found.Intersect(Banned, StringComparer.Ordinal));
    }

    /// <summary>The full names of the types of other assemblies that the assembly's code names.</summary>
    private static IReadOnlyList<string> TypeReferences(Assembly assembly)
    {
        using FileStream file = File.OpenRead(assembly.Location);
        using var image = new PEReader(file);
        MetadataReader metadata = image.GetMetadataReader();
        return
        [
            .. metadata.TypeReferences
                .Select(handle => metadata.GetTypeReference(handle))
                .Select(type => $"{metadata.GetString(type.Namespace)}.{metadata.GetString(type.Name)}")
                .Order(StringComparer.Ordinal),
        ];
    }
}
