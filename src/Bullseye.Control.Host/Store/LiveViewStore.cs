using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Domain.LiveViews;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

public enum LiveViewWriteOutcome
{
    Written,
    NotFound,
    Stale,
    Invalid,
}

public sealed record LiveViewWrite(LiveViewWriteOutcome Outcome, StoredLiveView? View, LiveViewFieldError? Error);

/// <summary>
/// Live views, their filled slots and each user's order of All cameras (<c>live_views</c>, <c>live_view_slots</c>,
/// <c>live_order</c>). Every write is one transaction on the database's writing lock. May be used from several threads at once.
/// </summary>
public sealed class LiveViewStore(ControlDatabase database, TimeProvider time)
{
    private const string ViewColumns =
        "v.id, v.owner_id, u.name, v.name, v.shared, v.layout, v.preset, v.pages, v.cycle, v.cycle_seconds, v.revision, v.updated_ms";

    private const string ViewFrom = "FROM live_views v LEFT JOIN users u ON u.id = v.owner_id";

    /// <summary>The user's own private views, then the shared ones; each group by name.</summary>
    public IReadOnlyList<StoredLiveView> ListFor(string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        const string Where = "WHERE v.shared = 1 OR v.owner_id = $user";
        var views = new List<(Row Row, string Id)>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = $"SELECT {ViewColumns} {ViewFrom} {Where} ORDER BY v.shared, v.name_key, v.id;";
            command.Parameters.AddWithValue("$user", userId);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                Row row = ReadRow(reader);
                views.Add((row, row.Id));
            }
        }

        var slots = new Dictionary<string, List<(int Position, string Camera)>>(StringComparer.Ordinal);
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = $"SELECT s.view_id, s.position, s.camera_id FROM live_view_slots s JOIN live_views v ON v.id = s.view_id {Where} ORDER BY s.view_id, s.position;";
            command.Parameters.AddWithValue("$user", userId);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                string id = reader.GetString(0);
                if (!slots.TryGetValue(id, out List<(int, string)>? list))
                {
                    slots[id] = list = [];
                }

                list.Add((reader.GetInt32(1), reader.GetString(2)));
            }
        }

        // The caller knows their own name: OwnerName is for views of someone else.
        return [.. views.Select(v =>
        {
            StoredLiveView built = Build(v.Row, slots.GetValueOrDefault(v.Id) ?? []);
            return string.Equals(built.OwnerId, userId, StringComparison.Ordinal) ? built with { OwnerName = null } : built;
        })];
    }

    /// <summary>One view of any owner, or null.</summary>
    public StoredLiveView? Get(string viewId)
    {
        ArgumentNullException.ThrowIfNull(viewId);
        using SqliteConnection connection = database.Connect();
        return Load(connection, null, viewId);
    }

    /// <returns>The stored view, or a name clash or limit as a field error.</returns>
    public LiveViewWrite Create(string ownerId, LiveViewDraft draft)
    {
        ArgumentNullException.ThrowIfNull(ownerId);
        ArgumentNullException.ThrowIfNull(draft);
        if (Shape(draft) is { } shape)
        {
            return Invalid(shape);
        }

        string name = draft.Name!.Trim();
        string key = NameKey(name);
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        string id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        try
        {
            return database.Write((connection, transaction) =>
            {
                if (Refusal(connection, transaction, ownerId, draft.Shared, key, exceptId: null, countsTowardLimit: true) is { } refusal)
                {
                    return Invalid(refusal);
                }

                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = """
                        INSERT INTO live_views (id, owner_id, name, name_key, shared, layout, preset, pages, cycle, cycle_seconds, revision, created_ms, updated_ms)
                        VALUES ($id, $owner, $name, $key, $shared, $layout, $preset, $pages, $cycle, $seconds, 1, $now, $now);
                        """;
                    Bind(command, id, ownerId, name, key, draft);
                    command.Parameters.AddWithValue("$now", now);
                    command.ExecuteNonQuery();
                }

                WriteSlots(connection, transaction, id, draft.Slots);
                return new LiveViewWrite(LiveViewWriteOutcome.Written, Load(connection, transaction, id), null);
            });
        }
        catch (SqliteException exception) when (exception.SqliteExtendedErrorCode == SqliteConstraintForeignKey)
        {
            return Invalid(new LiveViewFieldError("slots", "No such camera."));
        }
    }

    /// <returns>Changed, NotFound, Stale (revision differs; nothing written), or a field error.</returns>
    public LiveViewWrite Update(string viewId, long revision, LiveViewDraft draft, string? newOwnerId = null)
    {
        ArgumentNullException.ThrowIfNull(viewId);
        ArgumentNullException.ThrowIfNull(draft);
        LiveViewFieldError? shape = Shape(draft);
        string name = (draft.Name ?? string.Empty).Trim();
        string key = NameKey(name);
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        try
        {
            return database.Write((connection, transaction) =>
            {
                // The order of the checks: NotFound, then Stale, then the shape of the draft.
                StoredLiveView? current = Load(connection, transaction, viewId);
                if (current is null)
                {
                    return new LiveViewWrite(LiveViewWriteOutcome.NotFound, null, null);
                }

                if (current.Revision != revision)
                {
                    return new LiveViewWrite(LiveViewWriteOutcome.Stale, current, null);
                }

                if (shape is not null)
                {
                    return Invalid(shape);
                }

                string? owner = newOwnerId ?? current.OwnerId;
                if (!draft.Shared && owner is null)
                {
                    return Invalid(new LiveViewFieldError("owner", "A private view needs an owner."));
                }

                // The limit counts the views already in the target group; a view that stays in its group is not counted again.
                bool sameGroup = current.Shared == draft.Shared && (draft.Shared || string.Equals(current.OwnerId, owner, StringComparison.Ordinal));
                if (Refusal(connection, transaction, owner, draft.Shared, key, exceptId: viewId, countsTowardLimit: !sameGroup) is { } refusal)
                {
                    return Invalid(refusal);
                }

                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = """
                        UPDATE live_views SET owner_id = $owner, name = $name, name_key = $key, shared = $shared, layout = $layout,
                            preset = $preset, pages = $pages, cycle = $cycle, cycle_seconds = $seconds,
                            revision = revision + 1, updated_ms = $now
                        WHERE id = $id;
                        """;
                    Bind(command, viewId, owner, name, key, draft);
                    command.Parameters.AddWithValue("$now", now);
                    command.ExecuteNonQuery();
                }

                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = "DELETE FROM live_view_slots WHERE view_id = $id;";
                    command.Parameters.AddWithValue("$id", viewId);
                    command.ExecuteNonQuery();
                }

                WriteSlots(connection, transaction, viewId, draft.Slots);
                return new LiveViewWrite(LiveViewWriteOutcome.Written, Load(connection, transaction, viewId), null);
            });
        }
        catch (SqliteException exception) when (exception.SqliteExtendedErrorCode == SqliteConstraintForeignKey)
        {
            return Invalid(new LiveViewFieldError("slots", "No such camera."));
        }
    }

    /// <returns>False when there is no such view.</returns>
    public bool Delete(string viewId)
    {
        ArgumentNullException.ThrowIfNull(viewId);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM live_views WHERE id = $id;";
            command.Parameters.AddWithValue("$id", viewId);
            return command.ExecuteNonQuery() > 0;
        });
    }

    /// <summary>The user's saved order of All cameras.</summary>
    public IReadOnlyList<string> Order(string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT camera_id FROM live_order WHERE user_id = $user ORDER BY position;";
        command.Parameters.AddWithValue("$user", userId);
        var order = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            order.Add(reader.GetString(0));
        }

        return order;
    }

    /// <summary>Replaces the user's order whole, in one transaction.</summary>
    /// <exception cref="ArgumentException">More than <see cref="LiveViewRules.OrderMax"/> ids, or one twice.</exception>
    /// <exception cref="SqliteException">There is no such user or camera.</exception>
    public void SaveOrder(string userId, IReadOnlyList<string> order)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(order);
        if (order.Count > LiveViewRules.OrderMax || order.Distinct(StringComparer.Ordinal).Count() != order.Count)
        {
            throw new ArgumentException("The order is too long or names a camera twice.", nameof(order));
        }

        database.Write((connection, transaction) =>
        {
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM live_order WHERE user_id = $user;";
                command.Parameters.AddWithValue("$user", userId);
                command.ExecuteNonQuery();
            }

            using SqliteCommand insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO live_order (user_id, position, camera_id) VALUES ($user, $position, $camera);";
            SqliteParameter position = insert.Parameters.Add("$position", SqliteType.Integer);
            SqliteParameter camera = insert.Parameters.Add("$camera", SqliteType.Text);
            insert.Parameters.AddWithValue("$user", userId);
            for (int i = 0; i < order.Count; i++)
            {
                position.Value = i;
                camera.Value = order[i];
                insert.ExecuteNonQuery();
            }

            return 0;
        });
    }

    private const int SqliteConstraintForeignKey = 787;

    private static LiveViewWrite Invalid(LiveViewFieldError error) => new(LiveViewWriteOutcome.Invalid, null, error);

    /// <summary>The shape checks that need no store. Cameras are the database's to refuse (foreign key).</summary>
    private static LiveViewFieldError? Shape(LiveViewDraft draft)
    {
        IReadOnlyList<LiveViewFieldError> errors = LiveViewRules.Check(draft, static _ => true);
        return errors.Count > 0 ? errors[0] : null;
    }

    /// <summary>The name is made like <c>users.name_key</c>: trimmed, normalised, upper case by the invariant culture.</summary>
    private static string NameKey(string trimmedName) => trimmedName.Normalize(NormalizationForm.FormKC).ToUpperInvariant();

    private static LiveViewFieldError? Refusal(SqliteConnection connection, SqliteTransaction transaction, string? ownerId, bool shared, string key, string? exceptId, bool countsTowardLimit)
    {
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = shared
                ? "SELECT 1 FROM live_views WHERE shared = 1 AND name_key = $key AND id <> $except;"
                : "SELECT 1 FROM live_views WHERE shared = 0 AND owner_id = $owner AND name_key = $key AND id <> $except;";
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$except", exceptId ?? string.Empty);
            if (!shared)
            {
                command.Parameters.AddWithValue("$owner", ownerId);
            }

            if (command.ExecuteScalar() is not null)
            {
                return new LiveViewFieldError("name", shared ? "A shared view of this name exists." : "You already have a view of this name.");
            }
        }

        if (!countsTowardLimit)
        {
            return null;
        }

        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = shared
                ? "SELECT COUNT(*) FROM live_views WHERE shared = 1;"
                : "SELECT COUNT(*) FROM live_views WHERE shared = 0 AND owner_id = $owner;";
            if (!shared)
            {
                command.Parameters.AddWithValue("$owner", ownerId);
            }

            long count = (long)command.ExecuteScalar()!;
            if (shared && count >= LiveViewRules.SharedMax)
            {
                return new LiveViewFieldError("name", "Bullseye already has 50 shared views. Delete one first.");
            }

            if (!shared && count >= LiveViewRules.PrivateMax)
            {
                return new LiveViewFieldError("name", "You have 50 views. Delete one first.");
            }
        }

        return null;
    }

    private static void Bind(SqliteCommand command, string id, string? owner, string name, string key, LiveViewDraft draft)
    {
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$owner", (object?)owner ?? DBNull.Value);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$shared", draft.Shared ? 1 : 0);
        command.Parameters.AddWithValue("$layout", draft.Layout == LiveViewLayout.Fixed ? "fixed" : "auto");
        command.Parameters.AddWithValue("$preset", (object?)(draft.Layout == LiveViewLayout.Fixed ? draft.Preset : null) ?? DBNull.Value);
        command.Parameters.AddWithValue("$pages", draft.Layout == LiveViewLayout.Fixed ? draft.Pages : 1);
        command.Parameters.AddWithValue("$cycle", draft.Cycle ? 1 : 0);
        command.Parameters.AddWithValue("$seconds", draft.CycleSeconds);
    }

    private static void WriteSlots(SqliteConnection connection, SqliteTransaction transaction, string viewId, IReadOnlyList<string?> slots)
    {
        using SqliteCommand insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO live_view_slots (view_id, position, camera_id) VALUES ($view, $position, $camera);";
        SqliteParameter position = insert.Parameters.Add("$position", SqliteType.Integer);
        SqliteParameter camera = insert.Parameters.Add("$camera", SqliteType.Text);
        insert.Parameters.AddWithValue("$view", viewId);
        for (int i = 0; i < slots.Count; i++)
        {
            if (slots[i] is { } id)
            {
                position.Value = i;
                camera.Value = id;
                insert.ExecuteNonQuery();
            }
        }
    }

    private static StoredLiveView? Load(SqliteConnection connection, SqliteTransaction? transaction, string viewId)
    {
        Row row;
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"SELECT {ViewColumns} {ViewFrom} WHERE v.id = $id;";
            command.Parameters.AddWithValue("$id", viewId);
            using SqliteDataReader reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            row = ReadRow(reader);
        }

        var slots = new List<(int, string)>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT position, camera_id FROM live_view_slots WHERE view_id = $id ORDER BY position;";
            command.Parameters.AddWithValue("$id", viewId);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                slots.Add((reader.GetInt32(0), reader.GetString(1)));
            }
        }

        return Build(row, slots);
    }

    private sealed record Row(string Id, string? OwnerId, string? OwnerName, string Name, bool Shared, LiveViewLayout Layout, string? Preset, int Pages, bool Cycle, int CycleSeconds, long Revision, long UpdatedMs);

    private static Row ReadRow(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.IsDBNull(1) ? null : reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.GetString(3),
        reader.GetInt32(4) == 1,
        reader.GetString(5) == "fixed" ? LiveViewLayout.Fixed : LiveViewLayout.Auto,
        reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.GetInt32(7),
        reader.GetInt32(8) == 1,
        reader.GetInt32(9),
        reader.GetInt64(10),
        reader.GetInt64(11));

    private static StoredLiveView Build(Row row, IReadOnlyList<(int Position, string Camera)> stored)
    {
        string?[] slots;
        if (row.Layout == LiveViewLayout.Fixed)
        {
            int count = row.Preset is not null && LiveViewPresets.TryGet(row.Preset, out LiveViewPreset? preset)
                ? preset.SlotsPerPage * row.Pages
                : (stored.Count == 0 ? 0 : stored.Max(s => s.Position) + 1);
            slots = new string?[count];
            foreach ((int position, string camera) in stored)
            {
                if (position < count)
                {
                    slots[position] = camera;
                }
            }
        }
        else
        {
            // A deleted camera leaves a gap in the positions; an automatic view closes it.
            slots = [.. stored.OrderBy(s => s.Position).Select(s => (string?)s.Camera)];
        }

        return new StoredLiveView(
            row.Id, row.OwnerId, row.OwnerName, row.Name, row.Shared, row.Layout, row.Preset, row.Pages, slots,
            row.Cycle, row.CycleSeconds, row.Revision, DateTimeOffset.FromUnixTimeMilliseconds(row.UpdatedMs));
    }
}
