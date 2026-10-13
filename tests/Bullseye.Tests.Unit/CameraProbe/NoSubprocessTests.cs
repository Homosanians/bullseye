using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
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

    /// <summary>Native functions that start a program, by the beginning of their names.</summary>
    private static readonly string[] NativeStarts =
        ["CreateProcess", "ShellExecute", "WinExec", "posix_spawn", "execv", "execl", "fork", "vfork", "popen", "system"];

    /// <summary>Text that code which starts a program by another road would hold.</summary>
    private static readonly string[] TellingStrings =
        ["System.Diagnostics.Process", "CreateProcess", "ShellExecute", "posix_spawn", "cmd.exe", "/bin/sh", "powershell"];

    /// <summary>Held by this test assembly so that the search of the strings is known to find one.</summary>
    private static readonly string ControlString = "cmd.exe /c of the control";

#pragma warning disable CA5392, CA2101, SYSLIB1054, IDE0051, CA1823 // Never called: it is here so that the search of the native imports is known to find one.
    [DllImport("libc", EntryPoint = "fork")]
    private static extern int ForkOfTheControl();
#pragma warning restore CA5392, CA2101, SYSLIB1054, IDE0051, CA1823

    [Fact]
    public void The_check_finds_a_native_import_and_a_telling_string_where_there_is_one()
    {
        Assembly here = typeof(NoSubprocessTests).Assembly;

        Assert.Contains(NativeImports(here), import => import == "libc!fork");
        Assert.Contains("libc", NativeModules(here));
        Assert.Contains(ControlString, UserStrings(here));
        Assert.NotEmpty(Suspicious(here));
    }

    [Fact]
    public void Neither_the_probe_nor_what_it_is_built_on_starts_a_program_by_another_road()
    {
        Assembly probe = typeof(ProbeRun).Assembly;
        Assembly[] all = [probe, .. LibrariesOf(probe)];

        // No reference to the assembly that holds Process, no native call that starts a program,
        // and no text that names one: reflection and native code are the roads around a type reference.
        Assert.All(all, assembly => Assert.DoesNotContain(
            assembly.GetReferencedAssemblies(),
            reference => reference.Name == typeof(Process).Assembly.GetName().Name));
        Assert.All(all, assembly => Assert.Empty(Suspicious(assembly)));
        Assert.NotEmpty(UserStrings(probe));
    }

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

    [Fact]
    public void Nothing_the_probe_is_built_on_starts_a_process_either()
    {
        IReadOnlyList<Assembly> libraries = LibrariesOf(typeof(ProbeRun).Assembly);

        // The project's own libraries and the RTSP library; the platform's assemblies are not looked into.
        Assert.Contains(libraries, library => library.GetName().Name == "Bullseye.Media.Ingest.Rtsp");
        Assert.Contains(libraries, library => library.GetName().Name == "Bullseye.Control.Onvif");
        Assert.Contains(libraries, library => library == typeof(global::Rtsp.RtspListener).Assembly);
        Assert.All(libraries, library => Assert.DoesNotContain(
            TypeReferences(library),
            name => name.StartsWith("System.Diagnostics.Process", StringComparison.Ordinal)));
    }

    /// <summary>Every assembly the given one is built on, directly or not, that is not part of the platform.</summary>
    private static IReadOnlyList<Assembly> LibrariesOf(Assembly root)
    {
        var seen = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        var pending = new Queue<Assembly>([root]);
        while (pending.TryDequeue(out Assembly? assembly))
        {
            foreach (AssemblyName reference in assembly.GetReferencedAssemblies())
            {
                string name = reference.Name ?? string.Empty;
                bool platform = name.StartsWith("System", StringComparison.Ordinal)
                    || name.StartsWith("Microsoft.", StringComparison.Ordinal)
                    || name is "netstandard" or "mscorlib";
                if (!platform && !seen.ContainsKey(name))
                {
                    Assembly library = Assembly.Load(reference);
                    seen.Add(name, library);
                    pending.Enqueue(library);
                }
            }
        }

        return [.. seen.Values];
    }

    /// <summary>What in the assembly looks like starting a program without naming the Process type.</summary>
    private static List<string> Suspicious(Assembly assembly) =>
    [
        .. NativeImports(assembly).Where(import => NativeStarts.Any(start => import.Split('!')[1].StartsWith(start, StringComparison.Ordinal))),
        .. UserStrings(assembly).Where(text => TellingStrings.Any(telling => text.Contains(telling, StringComparison.OrdinalIgnoreCase))),
    ];

    /// <summary>Every native function the assembly imports, as <c>module!function</c>.</summary>
    private static List<string> NativeImports(Assembly assembly) => Read(assembly, metadata =>
    {
        var imports = new List<string>();
        foreach (MethodDefinitionHandle handle in metadata.MethodDefinitions)
        {
            MethodImport import = metadata.GetMethodDefinition(handle).GetImport();
            if (!import.Module.IsNil)
            {
                imports.Add($"{metadata.GetString(metadata.GetModuleReference(import.Module).Name)}!{metadata.GetString(import.Name)}");
            }
        }

        return imports;
    });

    /// <summary>Every native library the assembly names.</summary>
    private static List<string> NativeModules(Assembly assembly) => Read(assembly, metadata =>
    [
        .. Enumerable.Range(1, metadata.GetTableRowCount(TableIndex.ModuleRef))
            .Select(row => metadata.GetString(metadata.GetModuleReference(MetadataTokens.ModuleReferenceHandle(row)).Name)),
    ]);

    /// <summary>Every piece of text the assembly's code holds.</summary>
    private static List<string> UserStrings(Assembly assembly) => Read(assembly, metadata =>
    {
        var strings = new List<string>();
        for (UserStringHandle handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = metadata.GetNextHandle(handle))
        {
            strings.Add(metadata.GetUserString(handle));
        }

        return strings;
    });

    private static List<string> Read(Assembly assembly, Func<MetadataReader, List<string>> read)
    {
        using FileStream file = File.OpenRead(assembly.Location);
        using var image = new PEReader(file);
        return read(image.GetMetadataReader());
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
