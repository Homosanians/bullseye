using System.Collections;
using System.Reflection;
using Bullseye.Contracts.Media;
using Bullseye.Tests.Unit.Recording;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Contracts;

/// <summary>
/// The contract's messages carry camera logins and print them in their text form. These tests
/// hold the two things that keep a login out of every log: the contract's own log lines take
/// single values out of a message, and no log method of any project accepts a message at all.
/// </summary>
public partial class ContractLogTests
{
    // Made up for this test; no camera has them.
    private const string UserName = "made-up-user";
    private const string Password = "made-up-password";
    private const string AddressPath = "made-up-path";

    private static readonly string[] Secrets = [UserName, Password, AddressPath, "192.0.2.10"];

    private static StreamSettings Stream(StreamRole role) => new() { Role = role, Address = $"rtsp://192.0.2.10/{AddressPath}/{role}", SilenceSeconds = 20, Recorded = true };

    /// <summary>One message of every kind the contract's log lines take, each carrying the made-up login.</summary>
    private static readonly Dictionary<Type, IMessage> Carriers = new()
    {
        [typeof(DesiredConfiguration)] = new DesiredConfiguration
        {
            Version = 7,
            SegmentSeconds = 60,
            SpaceLimitPercent = 90,
            GlobalRetention = new RetentionSettings { TotalDays = 30 },
            Cameras =
            {
                new CameraSettings { Id = "gate", UserName = UserName, Password = Password, Streams = { Stream(StreamRole.Main), Stream(StreamRole.Sub) } },
                new CameraSettings
                {
                    Id = "yard",
                    Streams = { Stream(StreamRole.Main) },
                    Talk = new TalkTarget { Method = TalkMethod.HttpPost, Address = "http://192.0.2.7/cgi-bin/audio.cgi", Codec = "PCMA", AudioSampleRate = 8000, UserName = UserName, Password = Password },
                },
            },
        },
        [typeof(PreviewRequest)] = new PreviewRequest { PreviewId = "preview-1", UserName = UserName, Password = Password, WaitSeconds = 20, LifetimeSeconds = 900, Streams = { Stream(StreamRole.Main) } },
    };

    private static IEnumerable<MethodInfo> LogMethods => typeof(ContractLog).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);

    [Fact]
    public void A_message_that_carries_a_login_does_not_leak_it_through_any_log_line_of_the_contract()
    {
        var log = new RecordedLog();
        int called = 0;
        foreach (MethodInfo method in LogMethods)
        {
            // A new log method with a parameter this test cannot fill fails here, so that it is added to the test with it.
            object?[] arguments = [.. method.GetParameters().Select(parameter => parameter.ParameterType == typeof(ILogger) ? log : (object)Carriers[parameter.ParameterType])];
            method.Invoke(null, arguments);
            called++;
        }

        Assert.True(called >= 2);
        Assert.Equal(called, log.Lines.Count);
        Assert.All(log.Lines, line =>
        {
            Assert.All(Secrets, secret => Assert.DoesNotContain(secret, line.Message, StringComparison.OrdinalIgnoreCase));
            Assert.All(line.Properties, property =>
            {
                // A structured sink writes the values themselves, so each must be a plain value and hold no secret.
                Assert.False(property.Value is IMessage or (IEnumerable and not string), $"{property.Key} is a {property.Value?.GetType().Name}");
                string text = Convert.ToString(property.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                Assert.All(Secrets, secret => Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase));
            });
        });
    }

    [Fact]
    public void The_log_lines_of_the_contract_say_what_was_sent_in_numbers()
    {
        var log = new RecordedLog();

        ContractLog.Configuration(log, (DesiredConfiguration)Carriers[typeof(DesiredConfiguration)]);
        ContractLog.Preview(log, (PreviewRequest)Carriers[typeof(PreviewRequest)]);

        LoggedLine configuration = log.Lines[0];
        Assert.Equal(
            (7L, 1, 2, 3, 1, 60),
            (configuration.Properties["Version"], configuration.Properties["Revision"], configuration.Properties["Cameras"], configuration.Properties["Streams"], configuration.Properties["Logins"], configuration.Properties["SegmentSeconds"]));
        LoggedLine preview = log.Lines[1];
        Assert.Equal(("preview-1", 1, true, 20, 900), (preview.Properties["Preview"], preview.Properties["Streams"], preview.Properties["HasLogin"], preview.Properties["WaitSeconds"], preview.Properties["LifetimeSeconds"]));
    }

    [Fact]
    public void The_text_form_of_a_message_prints_the_login_it_holds_which_is_why_none_is_ever_logged()
    {
        // This is what the runtime does today, written down so that nobody assumes otherwise. The
        // fields are marked debug_redact and Google.Protobuf does not act on the mark. Should a
        // later version begin to, this test fails: turn it round then, and keep the rule anyway.
        IMessage configuration = Carriers[typeof(DesiredConfiguration)];
        IMessage preview = Carriers[typeof(PreviewRequest)];

        Assert.All((string?[])[configuration.ToString(), preview.ToString(), JsonFormatter.ToDiagnosticString(configuration), $"{preview}"], text =>
        {
            Assert.Contains(Password, text, StringComparison.Ordinal);
            Assert.Contains(UserName, text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void The_check_finds_a_log_method_that_takes_a_message()
    {
        // The test assembly holds these on purpose (below); the check must report each of them,
        // and must not report the one that takes values only.
        Assembly tests = typeof(ContractLogTests).Assembly;

        IReadOnlyList<string> found = LogMethodsThatTakeAMessage(tests, [tests]);

        Assert.Equal(["LeakyLog.Bag", "LeakyLog.Built", "LeakyLog.Many", "LeakyLog.Whole", "LeakyLog.Wrapped"], found);
        Assert.Contains(LogMethodsOf(tests), method => method.Name == nameof(LeakyLog.Harmless));
    }

    [Fact]
    public void No_log_method_of_any_project_takes_a_message_of_the_contract()
    {
        // The projects come from the solution, not from what happens to lie in the test's folder:
        // a project the unit tests do not reference would otherwise go unchecked without a word.
        // The fix for a project named here is a ProjectReference in Bullseye.Tests.Unit.csproj.
        IReadOnlyList<SolutionProject> projects = SolutionFiles.Projects();

        Assert.Empty(NotBuiltBesideTheTests(projects));
        Assembly[] ours = [.. projects.Select(SolutionFiles.Load)];

        Assert.Contains(typeof(ContractLog).Assembly, ours);
        Assert.Contains(ours, assembly => assembly.GetName().Name == "Bullseye.Media.Host");
        Assert.True(ours.Sum(assembly => LogMethodsOf(assembly).Count()) > 20, "The check found too few log methods to be looking in the right place.");
        Assert.All(ours, assembly => Assert.Empty(LogMethodsThatTakeAMessage(assembly, ours)));
    }

    [Fact]
    public void The_projects_are_read_from_the_solution_and_one_without_an_assembly_here_is_named()
    {
        IReadOnlyList<SolutionProject> projects = SolutionFiles.Projects("""
            <Solution>
              <Folder Name="/src/">
                <Project Path="src/Bullseye.Media.Host/Bullseye.Media.Host.csproj" />
                <Project Path="src/Bullseye.Nowhere/Bullseye.Nowhere.csproj" />
              </Folder>
              <Folder Name="/tests/">
                <Project Path="tests/Bullseye.Tests.Unit/Bullseye.Tests.Unit.csproj" />
              </Folder>
              <Folder Name="/tools/">
                <Project Path="tools/GapCheck/GapCheck.csproj" />
              </Folder>
            </Solution>
            """);

        // A tool is named by its project file, not by its folder; the tests themselves are not listed.
        Assert.Equal(["Bullseye.Media.Host", "Bullseye.Nowhere", "gapcheck"], projects.Select(project => project.AssemblyName));
        Assert.Equal(["src/Bullseye.Nowhere/Bullseye.Nowhere.csproj"], NotBuiltBesideTheTests(projects));
    }

    /// <summary>The projects whose assembly was not built beside the tests, by the path the solution gives them.</summary>
    private static IReadOnlyList<string> NotBuiltBesideTheTests(IReadOnlyList<SolutionProject> projects) =>
        [.. projects.Where(project => !File.Exists(project.BesideTheTests)).Select(project => project.Path)];

    private static IEnumerable<MethodInfo> LogMethodsOf(Assembly assembly) =>
        assembly.GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(method => method.GetCustomAttribute<LoggerMessageAttribute>() is not null);

    /// <summary>
    /// The <c>[LoggerMessage]</c> methods with a parameter through which a message could reach the
    /// log: a message, a collection of them, or a type so wide (object, a type parameter) that one fits.
    /// </summary>
    private static IReadOnlyList<string> LogMethodsThatTakeAMessage(Assembly assembly, IReadOnlyCollection<Assembly> ours) =>
    [
        .. LogMethodsOf(assembly)
            .Where(method => method.GetParameters().Any(parameter => CouldHoldAMessage(parameter.ParameterType, ours)))
            .Select(method => $"{method.DeclaringType?.Name}.{method.Name}")
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>
    /// A message, a collection of them, a type so wide that one fits, or a type of ours that
    /// carries one of those in the open: a record around a message prints the message. It looks
    /// one level into our own types and no deeper, not into fields, and not into types of other
    /// libraries.
    /// </summary>
    private static bool CouldHoldAMessage(Type type, IReadOnlyCollection<Assembly> ours) =>
        IsOrHoldsAMessage(type) || Carried(type, ours).Any(IsOrHoldsAMessage);

    private static bool IsOrHoldsAMessage(Type type) =>
        type == typeof(object)
        || type.IsGenericParameter
        || typeof(IMessage).IsAssignableFrom(type)
        || (type.HasElementType && IsOrHoldsAMessage(type.GetElementType()!))
        || (type.IsGenericType && type.GetGenericArguments().Any(IsOrHoldsAMessage));

    /// <summary>What a type of ours carries in the open: the types of its public properties and of its public constructors' parameters.</summary>
    private static IEnumerable<Type> Carried(Type type, IReadOnlyCollection<Assembly> ours)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsEnum || !ours.Contains(type.Assembly)
            ? []
            : type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(property => property.PropertyType)
                .Concat(type.GetConstructors().SelectMany(constructor => constructor.GetParameters()).Select(parameter => parameter.ParameterType));
    }

    /// <summary>What must never be written: here only so that the check above is seen to find it.</summary>
    private static partial class LeakyLog
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera}")]
        public static partial void Whole(ILogger logger, CameraSettings camera);

        [LoggerMessage(Level = LogLevel.Information, Message = "Cameras {Cameras}")]
        public static partial void Many(ILogger logger, IReadOnlyList<CameraSettings> cameras);

        [LoggerMessage(Level = LogLevel.Information, Message = "Anything {Anything}")]
        public static partial void Bag(ILogger logger, object anything);

        [LoggerMessage(Level = LogLevel.Information, Message = "Wrapped {Wrapped}")]
        public static partial void Wrapped(ILogger logger, Wrapper wrapped);

        [LoggerMessage(Level = LogLevel.Information, Message = "Built {Built}")]
        public static partial void Built(ILogger logger, Builder built);

        [LoggerMessage(Level = LogLevel.Information, Message = "Summary {Summary} of {Camera}")]
        public static partial void Harmless(ILogger logger, Summary summary, string camera);
    }

    /// <summary>A record around a message: its text form prints the message, login and all.</summary>
    private sealed record Wrapper(string Id, CameraSettings Camera);

    /// <summary>The same hidden a little better: nothing public but the constructor says what is inside.</summary>
    private sealed class Builder(IReadOnlyList<PreviewRequest> requests)
    {
        public override string ToString() => string.Join(", ", requests);
    }

    /// <summary>Values only: what a log method's parameter of our own type may look like.</summary>
    private sealed record Summary(string Id, int Streams, StreamRole Role);
}
