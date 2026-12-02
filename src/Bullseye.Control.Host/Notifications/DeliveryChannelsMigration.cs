using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Notifications;

/// <summary>A test's choice for the host it starts: hold the channels move back, to run it in the box's order itself. The box registers none.</summary>
public sealed record DeliveryChannelsChoice(bool Hold);

/// <summary>One user as <see cref="DeliveryChannelsMigration"/> set them: the channels of each level it set, and the subscriptions left with their own.</summary>
public sealed record DeliveryChannelsUser(string UserId, IReadOnlyDictionary<NoticeLevel, IReadOnlyList<string>> Levels, int Overrides)
{
    /// <summary>The levels as the log says them: <c>normal: push; important: push, email</c>.</summary>
    public string LevelsText => string.Join("; ", Levels.OrderBy(pair => pair.Key).Select(pair => $"{NoticeLevels.Name(pair.Key)}: {(pair.Value.Count == 0 ? "none" : string.Join(", ", pair.Value))}"));
}

/// <summary>What one run of <see cref="DeliveryChannelsMigration"/> did.</summary>
public sealed record DeliveryChannelsMove(IReadOnlyList<DeliveryChannelsUser> Users)
{
    public int Overrides => Users.Sum(user => user.Overrides);
}

/// <summary>
/// The subscriptions' channels become each user's channels for each level, with no notice changed (everyone who got a
/// notice still gets the same notice, strictly). Once, in one transaction with the <c>meta</c> key <see cref="DoneKey"/>, after the switchover's re-run and,
/// where it applies, the Camera alarms conversion made the subscriptions (it reads <see cref="SubscriptionMigration.ResyncKey"/> and
/// <see cref="Alerts.CameraAlarmsMigration.DoneKey"/>, never the order of start). A user who saved their own settings keeps them:
/// <list type="bullet">
/// <item>for each user and each level some of their subscriptions are at, a channel is on when most of those subscriptions had it (a tie keeps
/// it on); critical keeps at least push;</item>
/// <item>every subscription whose channels are that level's then follows the level; every other keeps its own channels as a visible override,
/// so each one goes by exactly the channels it went by;</item>
/// <item>a level none of a user's subscriptions is at keeps every channel; a user made later starts with every channel on.</item>
/// </list>
/// Each user is logged with their levels and overrides. A failure writes nothing, is logged, and is tried again at the next start.
/// </summary>
/// <param name="hold">For a test: do nothing at start, as a box whose conversion waits (the test runs it, in the box's order).</param>
/// <param name="afterCameraAlarms">True where the Camera alarms conversion applies (it is not held): the move waits for its key.</param>
public sealed class DeliveryChannelsMigration(ControlDatabase database, TimeProvider time, ILogger logger, bool hold = false, bool afterCameraAlarms = true) : IHostedService
{
    /// <summary>The <c>meta</c> key the migration writes when it has run.</summary>
    public const string DoneKey = "delivery_channels_from_subscriptions";

    /// <summary>The channels a subscription could have chosen before.</summary>
    private static readonly string[] Channels = ["push", "email"];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!hold && Run() is { } move)
            {
                foreach (DeliveryChannelsUser user in move.Users)
                {
                    ControlLog.DeliveryChannelsSet(logger, user.UserId, user.LevelsText, user.Overrides);
                }

                ControlLog.DeliveryChannelsMoved(logger, move.Users.Count, move.Overrides);
            }
        }
#pragma warning disable CA1031 // A failed migration writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.DeliveryChannelsFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs the migration unless it ran already or the subscriptions are not the box's yet.</summary>
    /// <param name="fail">For tests: called inside the transaction after the first user is written, to show a failure leaves nothing.</param>
    /// <returns>What it did; null when it did nothing.</returns>
    public DeliveryChannelsMove? Run(Action? fail = null)
    {
        DateTimeOffset now = time.GetUtcNow();
        return database.Write((connection, transaction) =>
        {
            // Only once the subscriptions are the box's (the switchover's re-run wrote its key) and the Camera alarms conversion made its own:
            // before, they are not what notifies. Not by the order of start: each key is read.
            if (Has(connection, transaction, DoneKey) || !Has(connection, transaction, SubscriptionMigration.ResyncKey)
                || (afterCameraAlarms && !Has(connection, transaction, Alerts.CameraAlarmsMigration.DoneKey)))
            {
                return (DeliveryChannelsMove?)null;
            }

            var users = new List<DeliveryChannelsUser>();
            // Each at the level it goes at (its filter's urgency with its nudge), never a stale stored level.
            IReadOnlyList<Domain.Filters.FilterRule> rules = FilterRuleStore.All(connection, transaction);
            foreach (IGrouping<string, Subscription> user in SubscriptionStore.All(connection, transaction)
                .Select(subscription => Urgencies.Effective(subscription, Domain.Filters.FilterRuleReader.UrgencyOf(rules, subscription.FilterId)))
                .Where(subscription => !subscription.FollowsLevel)
                .GroupBy(subscription => subscription.UserId, StringComparer.Ordinal)
                .OrderBy(user => user.Key, StringComparer.Ordinal))
            {
                DeliverySettings current = DeliverySettingsStore.Of(connection, transaction, user.Key);

                // A user who already saved their settings keeps them: their subscriptions that differ become overrides of those.
                bool saved = DeliverySettingsStore.Saved(connection, transaction, user.Key);
                var off = current.Off.ToDictionary(pair => pair.Key, pair => pair.Value);
                var levels = new Dictionary<NoticeLevel, IReadOnlyList<string>>();
                int overrides = 0;
                foreach (IGrouping<NoticeLevel, Subscription> level in user.GroupBy(subscription => subscription.Level))
                {
                    int count = level.Count();
                    List<string> on = saved
                        ? [.. Channels.Where(channel => current.Delivers(level.Key, channel))]
                        : [.. Channels.Where(channel => 2 * level.Count(subscription => subscription.On(channel)) >= count)];
                    if (level.Key == NoticeLevel.Critical && on.Count == 0)
                    {
                        on.Add("push");
                    }

                    levels[level.Key] = on;
                    if (!saved)
                    {
                        off[level.Key] = new HashSet<string>(Channels.Except(on, StringComparer.Ordinal), StringComparer.Ordinal);
                    }
                    foreach (Subscription subscription in level)
                    {
                        bool same = subscription.Channels.ToHashSet(StringComparer.Ordinal).SetEquals(on);
                        if (same)
                        {
                            Follow(connection, transaction, subscription.Id);
                        }
                        else
                        {
                            overrides++;
                        }
                    }
                }

                if (!saved)
                {
                    DeliverySettingsStore.Save(connection, transaction, user.Key, current with { Off = off }, now);
                }

                users.Add(new DeliveryChannelsUser(user.Key, levels, overrides));
                fail?.Invoke();
            }

            using SqliteCommand done = connection.CreateCommand();
            done.Transaction = transaction;
            done.CommandText = "INSERT INTO meta (key, value) VALUES ($key, '1') ON CONFLICT (key) DO NOTHING;";
            done.Parameters.AddWithValue("$key", DoneKey);
            done.ExecuteNonQuery();
            return new DeliveryChannelsMove(users);
        });
    }

    private static void Follow(SqliteConnection connection, SqliteTransaction transaction, string subscriptionId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE subscriptions SET follows_level = 1, channels = '[]' WHERE id = $id;";
        command.Parameters.AddWithValue("$id", subscriptionId);
        command.ExecuteNonQuery();
    }

    private static bool Has(SqliteConnection connection, SqliteTransaction transaction, string key)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() is not null;
    }
}
