using System.Reflection;

namespace Bullseye.Tests.Unit.Architecture;

public class DomainPurityTests
{
    /// <summary>
    /// Assemblies that hold logic only. Add each new *.Domain project here. The recorder is here too:
    /// it reaches storage through the seam in Bullseye.Media.Storage and logs through the logging abstractions.
    /// </summary>
    private static readonly string[] DomainAssemblies = ["Bullseye.Media.Domain", "Bullseye.Media.Recording"];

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
}
