using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Bullseye.Tools.CameraProbe;

namespace Bullseye.Tests.Unit.CameraProbe;

/// <summary>
/// The probe holds a camera's login, and what is on a process's command line can be read
/// by every local user. The probe therefore starts no process at all: there is no start
/// information that could hold a credential, and this check keeps it that way. Should a
/// subprocess ever be needed, build its start information in a pure function and assert
/// on that here instead.
/// </summary>
public class NoSubprocessTests
{
    private static readonly string[] ProcessTypes =
    [
        typeof(Process).FullName!,
        typeof(ProcessStartInfo).FullName!,
    ];

    [Fact]
    public void The_check_finds_the_process_types_where_they_are_named()
    {
        // This test assembly names them above, so that the check below is known to see such a reference.
        IReadOnlyList<string> found = TypeReferences(typeof(NoSubprocessTests).Assembly);

        Assert.Equal(ProcessTypes, found.Intersect(ProcessTypes, StringComparer.Ordinal));
    }

    [Fact]
    public void The_check_reads_the_probes_own_assembly()
    {
        IReadOnlyList<string> found = TypeReferences(typeof(ProbeRun).Assembly);

        Assert.Contains("Bullseye.Media.Ingest.Rtsp.RtspStreamReceiver", found);
    }

    [Fact]
    public void The_probe_starts_no_process_so_no_command_line_can_hold_a_login()
    {
        IReadOnlyList<string> found = TypeReferences(typeof(ProbeRun).Assembly);

        Assert.Empty(found.Intersect(ProcessTypes, StringComparer.Ordinal));
        Assert.DoesNotContain(found, name => name.StartsWith("System.Diagnostics.Process", StringComparison.Ordinal));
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
