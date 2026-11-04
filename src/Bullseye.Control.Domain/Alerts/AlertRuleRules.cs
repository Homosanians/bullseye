using System.Globalization;

namespace Bullseye.Control.Domain.Alerts;

/// <summary>One thing wrong with a list of rules: where (<c>rules[2].name</c>), and what, in plain words that never repeat what was sent.</summary>
public sealed record RuleProblem(string Path, string Message);

/// <summary>
/// The limits of alert rules (1d question 13): at most <see cref="MaxRules"/> rules, names of 1 to <see cref="MaxNameLength"/>
/// characters unique whatever the case, at most <see cref="MaxEntries"/> entries in each include or leave-out list, a Stays trigger of
/// <see cref="MinStaysSeconds"/> to <see cref="MaxStaysSeconds"/> seconds, a minimum score of 0 to 1 and a cooldown of 0 to a day. Every
/// problem is reported at once, each on the field it is about. Everything the database refuses is refused here first.
/// </summary>
public static class AlertRuleRules
{
    public const int MaxRules = 64;
    public const int MaxNameLength = 60;
    public const int MaxEntries = 64;
    public const int MinStaysSeconds = 5;
    public const int MaxStaysSeconds = 600;

    /// <summary>The Stays trigger's starting value in the rule editor.</summary>
    public const int DefaultStaysSeconds = 30;

    public static readonly TimeSpan MaxCooldown = TimeSpan.FromDays(1);

    /// <summary>Every problem of the whole list, in order; empty when it may be kept.</summary>
    public static IReadOnlyList<RuleProblem> Check(IReadOnlyList<AlertRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var problems = new List<RuleProblem>();
        if (rules.Count > MaxRules)
        {
            problems.Add(new RuleProblem("rules", Invariant($"At most {MaxRules} alert rules.")));
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < rules.Count; i++)
        {
            AlertRule rule = rules[i];
            string path = Invariant($"rules[{i}]");
            if (string.IsNullOrEmpty(rule.Id) || !ids.Add(rule.Id))
            {
                problems.Add(new RuleProblem(path + ".id", "Each rule needs an id of its own."));
            }

            string name = rule.Name ?? string.Empty;
            if (name.Trim().Length == 0 || name.Length > MaxNameLength)
            {
                problems.Add(new RuleProblem(path + ".name", Invariant($"Must be 1 to {MaxNameLength} characters.")));
            }
            else if (!names.Add(name))
            {
                problems.Add(new RuleProblem(path + ".name", "Another rule has this name."));
            }

            CheckConditions(rule.Conditions, path + ".conditions", problems);
            if (rule.Trigger.Kind == RuleTriggerKind.Stays
                ? rule.Trigger.StaysSeconds is not (>= MinStaysSeconds and <= MaxStaysSeconds)
                : rule.Trigger.StaysSeconds is not null)
            {
                problems.Add(new RuleProblem(path + ".trigger.staysSeconds", rule.Trigger.Kind == RuleTriggerKind.Stays
                    ? Invariant($"Must be {MinStaysSeconds} to {MaxStaysSeconds} seconds.")
                    : "Only a Stays trigger has seconds."));
            }

            if (rule.MinScore is { } score && (double.IsNaN(score) || score < 0 || score > 1))
            {
                problems.Add(new RuleProblem(path + ".minScore", "Must be 0 to 1."));
            }

            if (rule.Cooldown is { } cooldown && (cooldown < TimeSpan.Zero || cooldown > MaxCooldown))
            {
                problems.Add(new RuleProblem(path + ".cooldown", "Must be 0 seconds to a day."));
            }

            if (rule.Builtin is not (null or BuiltinRules.CameraEvents))
            {
                problems.Add(new RuleProblem(path + ".builtin", "Not a built-in rule."));
            }
        }

        return problems;
    }

    private static void CheckConditions(RuleConditions conditions, string path, List<RuleProblem> problems)
    {
        Entries(conditions.Cameras, path + ".cameras", problems);
        Entries(conditions.Zones, path + ".zones", problems);
        Entries(conditions.Labels, path + ".labels", problems);
        Entries(conditions.Sources, path + ".sources", problems);
        Entries(conditions.Kinds, path + ".kinds", problems);
        for (int j = 0; j < conditions.Zones.Include.Count + conditions.Zones.LeaveOut.Count; j++)
        {
            bool included = j < conditions.Zones.Include.Count;
            ZonePick pick = included ? conditions.Zones.Include[j] : conditions.Zones.LeaveOut[j - conditions.Zones.Include.Count];
            if ((pick.Name is null) == (pick.Id is null) || pick.Name is { Length: 0 } || pick.Id is { Length: 0 })
            {
                int at = included ? j : j - conditions.Zones.Include.Count;
                problems.Add(new RuleProblem(Invariant($"{path}.zones.{(included ? "include" : "leaveOut")}[{at}]"), "Name one zone by its name or by its id."));
            }
        }
    }

    private static void Entries<T>(Pick<T> pick, string path, List<RuleProblem> problems)
    {
        if (pick.Include.Count > MaxEntries)
        {
            problems.Add(new RuleProblem(path + ".include", Invariant($"At most {MaxEntries} entries.")));
        }

        if (pick.LeaveOut.Count > MaxEntries)
        {
            problems.Add(new RuleProblem(path + ".leaveOut", Invariant($"At most {MaxEntries} entries.")));
        }
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
