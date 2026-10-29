using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Bullseye.Tests.Unit.Architecture;

public class DomainPurityTests
{
    /// <summary>
    /// Assemblies that hold logic only. Add each new *.Domain project here. The recorder is here too:
    /// it reaches storage through the seam in Bullseye.Media.Storage and logs through the logging abstractions.
    /// </summary>
    private static readonly string[] DomainAssemblies = ["Bullseye.Media.Domain", "Bullseye.Media.Recording", "Bullseye.Control.Domain", "Bullseye.Media.Retention", "Bullseye.Ai.Domain", "Bullseye.Media.Audio"];

    /// <summary>Infrastructure a domain assembly must not use, by assembly-name prefix.</summary>
    private static readonly string[] Forbidden =
    [
        "Microsoft.AspNetCore",
        "Grpc",
        "Google.Protobuf",
        "Microsoft.Data.Sqlite",
        "SQLitePCL",
        "FFmpeg",
        "System.Net.Http",
        "System.Net.Sockets",
        "RTSP",
        "Bullseye.Media.Ingest",
        "Bullseye.Media.Host",
        "Bullseye.Diagnostics",
        "Microsoft.Extensions.Hosting",
        "Microsoft.Extensions.DependencyInjection",
        "Microsoft.Extensions.Logging.Console",
        "Bullseye.Security",
        "Bullseye.Contracts",
    ];

    public static TheoryData<string> DomainAssemblyNames
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (string name in DomainAssemblies)
            {
                data.Add(name);
            }

            return data;
        }
    }

    [Fact]
    public void The_check_finds_a_forbidden_reference_when_there_is_one()
    {
        // This test assembly uses xunit, so with xunit declared forbidden the check must report it.
        IReadOnlyList<string> found = ForbiddenReferences(typeof(DomainPurityTests).Assembly, ["xunit"]);

        Assert.NotEmpty(found);
    }

    [Theory]
    [MemberData(nameof(DomainAssemblyNames))]
    public void Domain_assemblies_use_no_infrastructure(string assemblyName)
    {
        Assembly assembly = Assembly.Load(assemblyName);

        Assert.Empty(ForbiddenReferences(assembly, Forbidden));
    }

    [Theory]
    [MemberData(nameof(DomainAssemblyNames))]
    public void Domain_assemblies_log_through_the_abstractions_and_not_through_a_logger_factory_or_provider(string assemblyName)
    {
        Assembly assembly = Assembly.Load(assemblyName);

        // Microsoft.Extensions.Logging.Abstractions is fine; the package without a suffix holds the factory.
        Assert.DoesNotContain("Microsoft.Extensions.Logging", assembly.GetReferencedAssemblies().Select(reference => reference.Name));
    }

    /// <summary>
    /// The compiler records a reference only when code uses a type from it, so this
    /// reports infrastructure that domain code actually touches.
    /// </summary>
    private static IReadOnlyList<string> ForbiddenReferences(Assembly assembly, IEnumerable<string> forbiddenPrefixes) =>
    [
        .. assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .Where(name => forbiddenPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>The file-system types no logic assembly may name. The store's own type is among them.</summary>
    private static readonly string[] FileSystemTypes =
    [
        "System.IO.File",
        "System.IO.FileStream",
        "System.IO.FileInfo",
        "System.IO.Directory",
        "System.IO.DirectoryInfo",
        "Bullseye.Media.Storage.FileSegmentStore",
    ];

    [Fact]
    public void The_file_system_check_finds_the_types_where_they_are_used()
    {
        // The file store is the one place that does use them, so the check must report them there.
        IReadOnlyList<string> found = TypeReferences(Assembly.Load("Bullseye.Media.Storage"));

        Assert.Contains("System.IO.FileStream", found);
        Assert.Contains("System.IO.File", found);
        Assert.Contains("System.IO.Directory", found);
    }

    [Theory]
    [MemberData(nameof(DomainAssemblyNames))]
    public void Domain_assemblies_name_no_file_system_type(string assemblyName)
    {
        // An assembly reference cannot show this: the file-system types live in the runtime itself.
        // The compiler records every type of another assembly that code names, and those are read here.
        IReadOnlyList<string> found = TypeReferences(Assembly.Load(assemblyName));

        Assert.NotEmpty(found);
        Assert.Empty(found.Intersect(FileSystemTypes, StringComparer.Ordinal));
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
