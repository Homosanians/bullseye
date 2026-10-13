using System.Text.RegularExpressions;
using Bullseye.Contracts.Media;
using Google.Protobuf.Reflection;

namespace Bullseye.Tests.Unit.Contracts;

/// <summary>
/// The contract's messages print the camera logins they hold, so product code never turns one
/// into text. The check on log methods (<see cref="ContractLogTests"/>) sees parameter types
/// only; this one reads the source for the ways a message becomes a string before it gets there.
/// </summary>
/// <remarks>
/// It is a guard over the text of the source, not a compiler, and it is honest about that:
/// <list type="bullet">
/// <item>It knows a name as a message only where the file declares it with its type written out
/// (<c>Wire.CameraSettings camera</c>, <c>List&lt;Wire.CameraSettings&gt; cameras</c>,
/// <c>x = new Wire.PreviewRequest</c>), and then for the whole file, whatever the scope. A name
/// declared with <c>var</c> from a call, a lambda parameter without a type, a tuple element and a
/// message passed through a generic helper are not seen.</item>
/// <item>From such a name it follows the properties of the contract that are messages themselves
/// (<c>desired.Cameras[0]</c>), and no other expression: not the result of a method, not a cast.</item>
/// <item>It reads one line at a time, so an expression broken over lines can slip through, and
/// a line that only looks like code (inside a string) can be reported.</item>
/// <item>The contract's project itself and everything under <c>obj</c> and <c>bin</c> is left out.</item>
/// </list>
/// What it does catch is the plain mistake, which is the likely one: <c>$"{request}"</c>,
/// <c>desired.ToString()</c>, <c>"…" + camera</c>, <c>string.Join(", ", desired.Cameras)</c>,
/// and any use of the formatter. Review and the log-method check remain the other halves.
/// </remarks>
public partial class ContractTextGuardTests
{
    private static readonly string[] SourceFolders = ["src", "tools"];

    public static TheoryData<string, string> Offending => new()
    {
        { "ToString", "string text = desired.ToString();" },
        { "ToString", "string text = desired?.ToString() ?? string.Empty;" },
        { "ToString", "string text = desired.Cameras[0].ToString();" },
        { "ToString", "string text = held.ToString();" },
        { "interpolated", "throw new ArgumentException($\"Cannot use {desired}\");" },
        { "interpolated", "string text = $\"{preview,20} was refused\";" },
        { "interpolated", "string text = $\"first camera {desired.Cameras[0]}\";" },
        { "interpolated", "string text = $\"{made:G}\";" },
        { "string.Join", "string text = string.Join(\", \", cameras);" },
        { "string.Join", "string text = string.Join(\", \", desired.Cameras);" },
        { "string.Format", "string text = string.Format(CultureInfo.InvariantCulture, \"{0}\", preview);" },
        { "string.Concat", "string text = string.Concat(\"camera \", desired.GlobalRetention);" },
        { "added to a string", "string text = \"refused: \" + desired;" },
        { "added to a string", "string text = preview + \" was refused\";" },
        { "ToDiagnosticString", "string text = Google.Protobuf.JsonFormatter.ToDiagnosticString(anything);" },
        { "JsonFormatter", "string text = JsonFormatter.Default.Format(anything);" },
    };

    public static TheoryData<string> Harmless => new()
    {
        "string text = $\"version {desired.Version} with {desired.Cameras.Count} camera(s)\";",
        "string text = desired.Version.ToString(CultureInfo.InvariantCulture);",
        "string text = string.Join(\" \", problems);",
        "string text = \"camera \" + desired.Cameras[0].Id;",
        "throw new ArgumentException(string.Join(\" \", problems), nameof(desired));",
        "HostLog.ConfigurationRefused(logger, desired.Version, string.Join(\" \", problems));",
        "// A comment may say desired.ToString() and JsonFormatter: it is not code.",
        "string text = $\"{{desired}} is how a placeholder is written\";",
        "string text = undesired.ToString() + $\"{predesired}\";",
    };

    /// <summary>A file as Task 23 will write them: the contract under an alias, beside a type of the core with a contract type's name.</summary>
    private static string InAFile(string line) => $$"""
        using Wire = Bullseye.Contracts.Media;

        namespace Bullseye.Media.Host;

        public sealed class Sample(Wire.PreviewRequest preview)
        {
            private readonly Wire.DesiredConfiguration? held;

            public string Text(Wire.DesiredConfiguration desired, IReadOnlyList<Wire.CameraSettings> cameras, IReadOnlyList<string> problems)
            {
                var made = new Wire.StatusReply();
                {{line}}
                return text;
            }
        }
        """;

    [Theory]
    [MemberData(nameof(Offending))]
    public void The_scan_finds_a_message_that_is_turned_into_text(string what, string line)
    {
        string finding = Assert.Single(ContractTextGuard.Findings("Sample.cs", InAFile(line)));

        Assert.StartsWith("Sample.cs(12): ", finding, StringComparison.Ordinal);
        Assert.Contains(what, finding, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Harmless))]
    public void The_scan_leaves_alone_a_value_taken_out_of_a_message(string line)
    {
        Assert.Empty(ContractTextGuard.Findings("Sample.cs", InAFile(line)));
    }

    [Fact]
    public void A_type_of_the_core_that_shares_a_name_with_the_contract_is_not_taken_for_a_message()
    {
        // Bullseye.Media.Host has its own StreamStatus. Under an alias only Wire.StreamStatus is the contract's.
        const string aliased = """
            using Wire = Bullseye.Contracts.Media;
            StreamStatus own = Next();
            Wire.StreamStatus sent = Map(own);
            string a = $"{own}";
            string b = $"{sent}";
            """;

        Assert.Equal(["Sample.cs(5): 'sent' is interpolated into a string"], ContractTextGuard.Findings("Sample.cs", aliased));

        // With the namespace imported whole, the bare name is the contract's.
        Assert.Single(ContractTextGuard.Findings("Sample.cs", "using Bullseye.Contracts.Media;\nStreamStatus sent = Next();\nstring b = sent.ToString();\n"));
    }

    [Fact]
    public void A_file_that_does_not_use_the_contract_is_not_read_further()
    {
        Assert.Empty(ContractTextGuard.Findings("Sample.cs", "string text = desired.ToString() + JsonFormatter.Default.Format(desired);"));
    }

    [Fact]
    public void No_source_file_turns_a_message_of_the_contract_into_text()
    {
        string[] files =
        [
            .. SourceFolders
                .SelectMany(folder => Directory.EnumerateFiles(SolutionFiles.File(folder), "*.cs", SearchOption.AllDirectories))
                .Select(file => Path.GetRelativePath(SolutionFiles.Root, file).Replace('\\', '/'))
                .Where(file => !file.StartsWith("src/Bullseye.Contracts/", StringComparison.Ordinal)
                    && !file.Contains("/obj/", StringComparison.Ordinal)
                    && !file.Contains("/bin/", StringComparison.Ordinal)),
        ];

        Assert.True(files.Length > 50, $"Only {files.Length} source files were found: the scan is not looking in the right place.");
        Assert.Empty(files.SelectMany(file => ContractTextGuard.Findings(file, File.ReadAllText(SolutionFiles.File(file.Split('/'))))));
    }
}

/// <summary>The scan itself: the lines of one source file on which a message of the contract is turned into text.</summary>
internal static partial class ContractTextGuard
{
    private const string Namespace = "Bullseye.Contracts.Media";

    private static readonly string Messages = Alternatives(MediaCoreReflection.Descriptor.MessageTypes.Select(message => message.Name));

    /// <summary>The properties of the contract's messages that are messages or lists of them: what leads from one message to another.</summary>
    private static readonly string MessageProperties = Alternatives(
        MediaCoreReflection.Descriptor.MessageTypes
            .SelectMany(message => message.Fields.InDeclarationOrder())
            .Where(field => field.FieldType == FieldType.Message)
            .Select(field => field.PropertyName)
            .Distinct(StringComparer.Ordinal));

    /// <summary>Each as <c>file(line): what</c>. Empty for a file that does not name the contract's namespace.</summary>
    public static IReadOnlyList<string> Findings(string file, string text)
    {
        if (!text.Contains(Namespace, StringComparison.Ordinal))
        {
            return [];
        }

        // How this file may spell a contract type: through an alias, by the full namespace, or bare when the namespace is imported.
        string qualifier = $@"(?:global::)?(?:{Alternatives(AliasOfTheContract().Matches(text).Select(match => match.Groups["alias"].Value).Append(Namespace))})\s*\.\s*";
        string type = $@"(?<![\w.]){(ImportOfTheContract().IsMatch(text) ? $"(?:{qualifier})?" : qualifier)}(?:{Messages})\b";
        const string name = @"(?<name>[A-Za-z_]\w*)";
        string[] declarations =
        [
            $@"{type}\??(?:\[\])?\s+{name}\s*(?:[=;,){{]|\bin\b)",
            $@"<[^<>]*{type}\??\s*>\??\s+{name}\s*(?:[=;,){{]|\bin\b)",
            $@"\b{name}\s*=\s*new\s+{type}",
        ];
        string[] names =
        [
            .. declarations
                .SelectMany(pattern => Regex.Matches(text, pattern, RegexOptions.CultureInvariant))
                .Select(match => match.Groups["name"].Value)
                .Distinct(StringComparer.Ordinal),
        ];

        (string What, Regex Pattern)[] uses = [.. names.SelectMany(Uses)];
        var findings = new List<string>();
        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.TrimStart().StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (string token in (string[])["ToDiagnosticString", "JsonFormatter"])
            {
                if (Regex.IsMatch(line, $@"\b{token}\b", RegexOptions.CultureInvariant))
                {
                    findings.Add($"{file}({i + 1}): {token} writes a message out whole");
                    break;
                }
            }

            findings.AddRange(uses.Where(use => use.Pattern.IsMatch(line)).Select(use => $"{file}({i + 1}): {use.What}").Take(1));
        }

        return [.. findings.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The ways one name that holds a message becomes text, each with the words to report it in.</summary>
    private static IEnumerable<(string What, Regex Pattern)> Uses(string name)
    {
        // The name itself, or a message reached from it: desired, desired.Cameras, desired.Cameras[0].Retention.
        string held = $@"(?<![\w.]){Regex.Escape(name)}(?:\s*\??\s*\.\s*(?:{MessageProperties})\b(?:\s*\[[^\]]*\])?)*";
        yield return ($"'{name}' is turned into text with ToString", Compiled($@"{held}\s*\??\s*\.\s*ToString\s*\("));
        yield return ($"'{name}' is interpolated into a string", Compiled($@"\$@?""[^\n]*(?<!\{{)\{{\s*{held}\s*[}}:,]|@\$""[^\n]*(?<!\{{)\{{\s*{held}\s*[}}:,]"));
        // Among the call's own arguments: up to its closing bracket, stepping over one level of brackets inside.
        const string before = @"[^\n()]*(?:\([^\n()]*\)[^\n()]*)*";
        foreach (string method in (string[])["Format", "Concat", "Join"])
        {
            yield return ($"'{name}' is passed to string.{method}", Compiled($@"\b[Ss]tring\s*\.\s*{method}\s*\({before}{held}\s*[,)]"));
        }

        yield return ($"'{name}' is added to a string", Compiled($@"""\s*\+\s*{held}(?![\w.(\[?])|{held}\s*\+\s*[$@]*"""));
    }

    private static Regex Compiled(string pattern) => new(pattern, RegexOptions.CultureInvariant);

    private static string Alternatives(IEnumerable<string> words) => string.Join('|', words.Select(Regex.Escape));

    [GeneratedRegex(@"\busing\s+(?<alias>\w+)\s*=\s*Bullseye\.Contracts\.Media\s*;")]
    private static partial Regex AliasOfTheContract();

    [GeneratedRegex(@"\busing\s+Bullseye\.Contracts\.Media\s*;")]
    private static partial Regex ImportOfTheContract();
}
