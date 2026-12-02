using System.Reflection;
using System.Runtime.CompilerServices;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Defence in depth for a refused <c>logs.sqlite</c> (review of PR 571): every hosted service of the production root that resolved
/// the logs database or a store kept in it is gated by <see cref="NeedsLogs{TService}"/>, so none of them runs, throws and stops the
/// host when it is refused.
/// </summary>
public sealed class LogDatabaseGateTests
{
    /// <summary>
    /// Hosted services that hold a store kept in the logs and run anyway, each with the reason it never throws out of its work when the
    /// logs are refused. A new entry needs the same: a reason, and a test of it with the logs refused.
    /// </summary>
    private static readonly HashSet<string> RunsAnyway = new(StringComparer.Ordinal)
    {
        // The recorder link: recording and health go on. It reads the events only for the event footage set, whose failure it catches
        // and says; the recorder then keeps the set it holds, so no footage is let go (MediaLink.SendEventFootageWhenDueAsync).
        "MediaLink",

        // Reads the tier-2 backlog through the services it was given; one sample never throws (AiLoadSampler.SampleOnce).
        "AiLoadSampler",

        // Reads the audit only when it has not run; it catches every failure at its start and runs again at the next.
        "FilterMigration",

        // Tells an automatic update's outcome as an event; telling is caught and tried again at the next look.
        "AutoUpdate",
    };

    [Fact]
    public async Task Every_hosted_service_that_resolved_a_store_of_the_logs_is_gated()
    {
        using var directory = new TempDirectory();
        SeedNewer(Path.Combine(directory.Path, LogDatabase.FileName));
        ControlOptions options = ControlHostFixture.OptionsFor(directory.Path, withAdmin: true);
        await using WebApplication app = ControlApp.Build(options, ControlHostFixture.UseTestServerWithoutNetwork, TextWriter.Null);

        List<string> ungated = [];
        foreach (IHostedService service in app.Services.GetServices<IHostedService>())
        {
            Type type = service.GetType();
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(NeedsLogs<>))
            {
                continue;
            }

            if (Reaches(service) && !RunsAnyway.Contains(type.Name))
            {
                ungated.Add(type.Name);
            }
        }

        Assert.True(ungated.Count == 0, "Not gated: " + string.Join(", ", ungated));
    }

    internal static void SeedNewer(string path)
    {
        using LogDatabase first = LogDatabase.Open(path, TimeProvider.System, NullLogger.Instance);
        first.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE meta SET value = '99' WHERE key = 'schema_version';";
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// Whether the service resolved the logs database or a store kept in it: it holds the database, or holds something that holds it
    /// (a store), directly or through a delegate it was given (its closure) or a collection. Not further: every service can reach
    /// the logs through the event bus, and only what it reads or writes itself is its own.
    /// </summary>
    private static bool Reaches(object service) =>
        Held(service).Any(value => value is LogDatabase || Held(value).Any(inner => inner is LogDatabase));

    /// <summary>What an object holds in its fields, with a delegate's closure and a collection's items in place of the delegate or collection.</summary>
    private static List<object> Held(object holder)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance) { holder };
        var pending = new Queue<object>(Fields(holder));
        List<object> held = [];
        while (pending.Count > 0)
        {
            object value = pending.Dequeue();
            if (!seen.Add(value))
            {
                continue;
            }

            if (value is Delegate each)
            {
                foreach (Delegate part in each.GetInvocationList())
                {
                    if (part.Target is { } target)
                    {
                        // A closure is the delegate's own state: what it captured is what the holder was given.
                        IEnumerable<object> captured = target.GetType().IsDefined(typeof(CompilerGeneratedAttribute)) ? Fields(target) : [target];
                        foreach (object one in captured)
                        {
                            pending.Enqueue(one);
                        }
                    }
                }

                continue;
            }

            if (value is System.Collections.ICollection items)
            {
                foreach (object? item in items)
                {
                    if (item is not null)
                    {
                        pending.Enqueue(item);
                    }
                }

                continue;
            }

            held.Add(value);
        }

        return held;
    }

    private static IEnumerable<object> Fields(object holder)
    {
        for (Type? level = holder.GetType(); level is not null && level != typeof(object); level = level.BaseType)
        {
            foreach (FieldInfo field in level.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!field.FieldType.IsValueType && !field.FieldType.IsPointer && field.GetValue(holder) is { } value and not string)
                {
                    yield return value;
                }
            }
        }
    }
}
