using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Objects;
using Bullseye.Control.Domain.Settings;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// An object: from an event of the camera's (Profile M), or a track of our detector. The first thirteen columns are
/// those both write; the rest are the detector's, which <see cref="ObjectStore.Upsert(ObjectRow)"/> leaves as they are and only
/// <see cref="ObjectStore.UpsertDetector"/> writes. The camera-object readers (<see cref="ObjectStore.ByEvent"/>, <see cref="ObjectStore.InItem"/>,
/// <see cref="ObjectStore.StaleOpen"/>) leave them unset; <see cref="ObjectStore.ByTrack"/> and <see cref="ObjectStore.Find"/> read them all.
/// </summary>
/// <param name="Source">The source of the event the object comes from, never rewritten: two sources never share a row.</param>
/// <param name="EndReason"><c>event</c> when its event ended, <c>idle</c> when the idle rule ended it, null while it is open.</param>
/// <param name="MaxScore">The highest confidence seen, from 0 to 1; null when none was given.</param>
/// <param name="LastUpdate">When the object last changed (<c>updated_ms</c>): what the idle rule reads.</param>
/// <param name="BoxPath">The box path's records, as the AI host sends them.</param>
/// <param name="GroundPointPath">The ground-point path's records, the same way.</param>
/// <param name="ZonesEntered">The ids of the zones the object was in.</param>
/// <param name="BestFrameAt">When the best frame was taken, on the unified timeline.</param>
/// <param name="BestFrameRef">The best frame's file, relative to <c>&lt;data&gt;/objects/</c> (<c>BestFrameStore</c>).</param>
/// <param name="Stream">The stream the detector read: <c>sub</c>.</param>
/// <param name="Model">The model that made the object, and its version: on every derived value.</param>
/// <param name="PtzAway">Seen while the PTZ camera was away from its home preset.</param>
/// <param name="Weak">A weak detection (<c>detection.keep_weak</c>): it never passed the camera's threshold, and has no review item.</param>
public sealed record ObjectRow(string Id, string CameraId, string Source, string Label, string? SubLabel,
    DateTimeOffset Start, DateTimeOffset? End, string? EndReason, double? MaxScore, string? TrackId,
    string? EventId, string? ReviewItemId, DateTimeOffset LastUpdate,
    byte[]? BoxPath = null, byte[]? GroundPointPath = null, IReadOnlyList<string>? ZonesEntered = null,
    DateTimeOffset? BestFrameAt = null, string? BestFrameRef = null, string? Stream = null, string? Model = null,
    string? ModelVersion = null, bool PtzAway = false, bool Weak = false);

/// <summary>
/// A review item: a span of a camera's time that holds objects. Its end is null while it is open: one of its objects is.
/// <para>
/// A reader takes an open item's span as reaching <see cref="ReviewGrouping.MaxLength"/> past its start at most: an object that
/// keeps updating can hold it open for longer, and once it closes its end is bounded there (<see cref="ReviewGrouping.Bound"/>).
/// Only a camera's latest item can be open.
/// </para>
/// </summary>
/// <param name="Severity"><c>detection</c> or <c>alert</c>; every item of a camera's object is a <c>detection</c>.</param>
public sealed record ReviewItemRow(string Id, string CameraId, DateTimeOffset Start, DateTimeOffset? End, string Severity);

/// <summary>
/// <c>objects</c>, <c>review_items</c> and <c>object_links</c> in <c>logs.sqlite</c>. Times are unix
/// milliseconds. Objects go with their events, in the events purge (<see cref="EventStore.Purge"/>).
/// <para>
/// Grouping lives here so that every source writes through it: <see cref="Place"/>, <see cref="Upsert(ObjectRow)"/> and
/// <see cref="Settle"/> each read the neighbouring items and write in one transaction of the log database's writer, which takes
/// one change at a time. So two writers, of one source or of two, can never read the same neighbours and make items that overlap,
/// and a failed write leaves nothing half done.
/// </para>
/// </summary>
public sealed class ObjectStore(LogDatabase database, TimeProvider time)
{
    /// <summary>The severity of a review item that holds no alert: every item starts as one.</summary>
    public const string Detection = "detection";

    /// <summary>The severity of a review item one of whose objects alerted (an alert rule). An item never goes back from it.</summary>
    public const string Alert = "alert";

    /// <summary>The end reason of an object whose event ended.</summary>
    public const string EndedByEvent = "event";

    /// <summary>The end reason of an object the idle rule ended (<see cref="ReviewGrouping.StaleAfter"/>).</summary>
    public const string EndedIdle = "idle";

    private const string ObjectColumns = "id, camera_id, source, label, sub_label, start_ms, end_ms, end_reason, max_score, track_id, event_id, review_item_id, updated_ms";
    private const string FullColumns = ObjectColumns + ", box_path, ground_point_path, zones_entered, best_frame_at_ms, best_frame_ref, stream, model, model_version, ptz_away, weak";
    private const string ItemColumns = "id, camera_id, start_ms, end_ms, severity";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>
    /// Told of every review item a placed object opened, once its transaction is written (a scene at each item's start). Called on
    /// the writer's thread, possibly under a caller's lock: it must be quick and must not throw.
    /// </summary>
    public Action<ReviewItemRow>? ItemStarted { get; set; }

    /// <summary>Where a failing <see cref="ItemStarted"/> is logged. Without it, the failure is let go silently.</summary>
    public ILogger? Logger { get; set; }

    /// <summary>
    /// Makes a new object and puts it in the review item its own times choose (<see cref="ReviewGrouping.Choose"/>): a <c>detection</c>
    /// item it opens, or one it joins, whose times then grow within the rules. The item before it closes within its bounds when it now
    /// has one after it. All of it is one transaction.
    /// </summary>
    /// <returns>The object as stored, with its review item. An object of the same event that is there already is returned unchanged.</returns>
    public ObjectRow Place(ObjectRow made)
    {
        ArgumentNullException.ThrowIfNull(made);
        ReviewItemRow? opened = null;
        ObjectRow placed = database.Write((connection, transaction) =>
        {
            opened = null;
            if (made.EventId is { } eventId && ByEvent(connection, transaction, eventId) is { } existing)
            {
                return existing;
            }

            return PlaceIn(connection, transaction, made, WriteObject, item => opened = item);
        });
        Opened(opened);
        return placed;
    }

    /// <summary>
    /// Writes an object of our detector with every column, in one transaction: a new one is placed in the review item its times choose,
    /// as <see cref="Place"/> places one; a known one (by id) is changed and its item settled. Nothing is written when the object's event
    /// is no longer in the log (a purge came between the caller's read and this write), so a purged object is never made again.
    /// </summary>
    /// <returns>The object as stored, with its review item; null when its event is gone.</returns>
    public ObjectRow? UpsertDetector(ObjectRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        ReviewItemRow? opened = null;
        ObjectRow? stored = database.Write((connection, transaction) =>
        {
            opened = null;
            if (!EventExists(connection, transaction, row.EventId))
            {
                return null;
            }

            if (ById(connection, transaction, row.Id) is not { } existing)
            {
                if (row.Weak)
                {
                    // A weak detection joins no review item, so it makes no span on the timeline and can never be an alert.
                    WriteDetector(connection, transaction, row with { ReviewItemId = null });
                    return row with { ReviewItemId = null };
                }

                return PlaceIn(connection, transaction, row, WriteDetector, item => opened = item);
            }

            ObjectRow kept = row with { ReviewItemId = existing.ReviewItemId ?? row.ReviewItemId };
            WriteDetector(connection, transaction, kept);
            if (kept.ReviewItemId is { } item)
            {
                Settle(connection, transaction, item);
            }

            return kept;
        });
        Opened(opened);
        return stored;
    }

    /// <summary>
    /// Places an object found later, inside the transaction that writes its event. It tells no one of a review item it opens: it is no reason for a scene at that moment.
    /// </summary>
    internal ObjectRow PlaceQuietly(SqliteConnection connection, SqliteTransaction transaction, ObjectRow row) =>
        PlaceIn(connection, transaction, row, WriteDetector);

    private void Opened(ReviewItemRow? item)
    {
        if (item is null || ItemStarted is not { } started)
        {
            return;
        }

        try
        {
            started(item);
        }
#pragma warning disable CA1031 // The write is committed: a listener's failure must not make it look failed to the caller.
        catch (Exception error)
#pragma warning restore CA1031
        {
            if (Logger is { } logger)
            {
                Hosting.ControlLog.ReviewItemListenerFailed(logger, item.CameraId, error.GetType().Name, error.Message);
            }
        }
    }

    /// <summary>Makes the review item an alert; its <c>updated_ms</c> moves only when it was not one. False when there is no such item.</summary>
    public bool MakeAlert(string itemId)
    {
        ArgumentNullException.ThrowIfNull(itemId);
        return database.Write((connection, transaction) =>
        {
            if (ItemById(connection, transaction, itemId) is not { } item)
            {
                return false;
            }

            WriteItem(connection, transaction, item with { Severity = Alert });
            return true;
        });
    }

    /// <summary>
    /// Changes an object (or makes one without placing it), and settles its review item in the same transaction. An object's camera
    /// and source are fixed when it is made; the columns <see cref="ObjectRow"/> does not name are left as they are. Nothing is written
    /// when the object's event is no longer in the log: a purge between the caller's read and this write does not make the object again.
    /// </summary>
    public void Upsert(ObjectRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        database.Write((connection, transaction) =>
        {
            if (!EventExists(connection, transaction, row.EventId))
            {
                return 0;
            }

            WriteObject(connection, transaction, row);
            if (row.ReviewItemId is { } item)
            {
                Settle(connection, transaction, item);
            }

            return 0;
        });
    }

    /// <summary>
    /// Sets an item's end from its objects: open while one of them is, else the last of their ends; always within
    /// <see cref="ReviewGrouping.Bound"/>, so it spans no more than the maximum length and ends before the camera's next item. An item
    /// that holds no object is left as it is.
    /// </summary>
    public void Settle(string itemId)
    {
        ArgumentNullException.ThrowIfNull(itemId);
        database.Write((connection, transaction) =>
        {
            Settle(connection, transaction, itemId);
            return 0;
        });
    }

    /// <summary>The object made from the event <paramref name="eventId"/>; null when there is none (objects_by_event).</summary>
    public ObjectRow? ByEvent(string eventId)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        using SqliteConnection connection = database.Connect();
        return ByEvent(connection, null, eventId);
    }

    /// <summary>
    /// The object of each event whose best frame is kept, by the event's id: the one its data names, else the one made from it. An event
    /// with none is left out. One page of events, read through the primary key and <c>objects_by_event</c>.
    /// </summary>
    public IReadOnlyDictionary<string, string> WithBestFrame(IReadOnlyList<(string EventId, string? ObjectId)> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        Dictionary<string, string> found = new(StringComparer.Ordinal);
        if (events.Count == 0)
        {
            return found;
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM objects WHERE id = $object AND best_frame_ref IS NOT NULL "
            + "UNION ALL SELECT id FROM (SELECT id FROM objects WHERE event_id = $event AND best_frame_ref IS NOT NULL ORDER BY id LIMIT 1) LIMIT 1;";
        SqliteParameter named = command.Parameters.Add("$object", SqliteType.Text);
        SqliteParameter made = command.Parameters.Add("$event", SqliteType.Text);
        foreach ((string eventId, string? objectId) in events)
        {
            named.Value = (object?)objectId ?? DBNull.Value;
            made.Value = eventId;
            if (command.ExecuteScalar() is string id)
            {
                found[eventId] = id;
            }
        }

        return found;
    }

    /// <summary>
    /// The object made from the event with its paths and the zones it entered, as a filter reads it (the subscription path); null when
    /// there is none.
    /// </summary>
    public ObjectRow? FullByEvent(string eventId)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {FullColumns} FROM objects WHERE event_id = $event ORDER BY id LIMIT 1;";
        command.Parameters.AddWithValue("$event", eventId);
        return ReadObjects(command, full: true).FirstOrDefault();
    }

    /// <summary>
    /// Our detector's object of the track <paramref name="trackId"/> on the camera; null when there is none. An open one is found through
    /// <c>objects_open_detector</c>, an ended one through <c>objects_by_camera</c> by its id, which begins with the track's start.
    /// </summary>
    public ObjectRow? ByTrack(string cameraId, string trackId, DateTimeOffset start)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(trackId);
        using SqliteConnection connection = database.Connect();
        using (SqliteCommand open = connection.CreateCommand())
        {
            open.CommandText = OpenByTrackQuery;
            open.Parameters.AddWithValue("$camera", cameraId);
            open.Parameters.AddWithValue("$track", trackId);
            if (ReadObjects(open, full: true).FirstOrDefault() is { } found)
            {
                return found;
            }
        }

        using SqliteCommand ended = connection.CreateCommand();
        ended.CommandText = EndedByTrackQuery;
        ended.Parameters.AddWithValue("$camera", cameraId);
        ended.Parameters.AddWithValue("$track", trackId);
        ended.Parameters.AddWithValue("$from", GlobalIds.Prefix(start));
        ended.Parameters.AddWithValue("$to", GlobalIds.Prefix(start.AddMilliseconds(1)));
        return ReadObjects(ended, full: true).FirstOrDefault();
    }

    /// <summary>The query of <see cref="ByTrack"/> for an open object: the detector's open index.</summary>
    internal const string OpenByTrackQuery = $"SELECT {FullColumns} FROM objects INDEXED BY objects_open_detector WHERE camera_id = $camera AND track_id = $track AND end_ms IS NULL AND source = '{AnalysisSources.ServerAnalytics}' LIMIT 1;";

    /// <summary>The query of <see cref="ByTrack"/> for an ended object: the ids of one millisecond of the camera's objects.</summary>
    internal const string EndedByTrackQuery = $"SELECT {FullColumns} FROM objects INDEXED BY objects_by_camera WHERE camera_id = $camera AND id >= $from AND id < $to AND track_id = $track AND source = '{AnalysisSources.ServerAnalytics}' LIMIT 1;";

    /// <summary>Our detector's open objects, on every camera (objects_open_detector): what an AI host's restart ends.</summary>
    public IReadOnlyList<ObjectRow> OpenDetector()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {FullColumns} FROM objects INDEXED BY objects_open_detector WHERE end_ms IS NULL AND source = '{AnalysisSources.ServerAnalytics}';";
        return ReadObjects(command, full: true);
    }

    /// <summary>
    /// Our detector's objects that started from <paramref name="from"/> to before <paramref name="to"/>, newest first, at most
    /// <paramref name="limit"/>, with every column: what the rule preview reads. Read by id, which sorts by start.
    /// </summary>
    public IReadOnlyList<ObjectRow> DetectorBetween(DateTimeOffset from, DateTimeOffset to, int limit)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {FullColumns} FROM objects WHERE id >= $from AND id < $to AND source = '{AnalysisSources.ServerAnalytics}' AND weak = 0 ORDER BY id DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$from", GlobalIds.Prefix(from));
        command.Parameters.AddWithValue("$to", GlobalIds.Prefix(to.AddMilliseconds(1)));
        command.Parameters.AddWithValue("$limit", limit);
        return ReadObjects(command, full: true);
    }

    /// <summary>
    /// Our detector's objects of a camera, weak ones left out, in view at some time from <paramref name="from"/> to <paramref name="to"/>, however long ago they began, with every
    /// column: those that started within the hour before by id, which sorts by start; longer ones through <c>objects_long_detector</c>; open ones through <c>objects_open_detector</c>.
    /// </summary>
    public IReadOnlyList<ObjectRow> DetectorAround(string cameraId, DateTimeOffset from, DateTimeOffset to, int limit)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        const string Where = $"camera_id = $camera AND source = '{AnalysisSources.ServerAnalytics}' AND weak = 0 AND start_ms <= $to";
        using SqliteConnection connection = database.Connect();
        var found = new Dictionary<string, ObjectRow>(StringComparer.Ordinal);
        foreach (string query in (string[])[
            $"SELECT {FullColumns} FROM objects INDEXED BY objects_by_camera WHERE {Where} AND id >= $low AND id < $high AND (end_ms IS NULL OR end_ms >= $from) ORDER BY id LIMIT $limit;",
            $"SELECT {FullColumns} FROM objects INDEXED BY objects_long_detector WHERE {Where} AND end_ms - start_ms > 3600000 AND end_ms >= $from LIMIT $limit;",
            $"SELECT {FullColumns} FROM objects INDEXED BY objects_open_detector WHERE {Where} AND end_ms IS NULL LIMIT $limit;"])
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = query;
            command.Parameters.AddWithValue("$camera", cameraId);
            command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$limit", limit);
            if (query.Contains("$from", StringComparison.Ordinal))
            {
                command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
            }

            if (query.Contains("$low", StringComparison.Ordinal))
            {
                command.Parameters.AddWithValue("$low", GlobalIds.Prefix(from - TimeSpan.FromHours(1)));
                command.Parameters.AddWithValue("$high", GlobalIds.Prefix(to.AddMilliseconds(1)));
            }

            foreach (ObjectRow row in ReadObjects(command, full: true))
            {
                found[row.Id] = row;
            }
        }

        return [.. found.Values];
    }

    /// <summary>
    /// Our detector's ended objects of a camera, weak ones left out, that started from <paramref name="from"/> and ended by <paramref name="endedBy"/>,
    /// newest start first, at most <paramref name="limit"/>, with every column. Read by id through <c>objects_by_camera</c>, which sorts by start.
    /// </summary>
    public IReadOnlyList<ObjectRow> DetectorEnded(string cameraId, DateTimeOffset from, DateTimeOffset endedBy, int limit)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {FullColumns} FROM objects INDEXED BY objects_by_camera WHERE camera_id = $camera AND id >= $from AND id < $to"
            + $" AND source = '{AnalysisSources.ServerAnalytics}' AND weak = 0 AND end_ms IS NOT NULL AND end_ms <= $endedBy ORDER BY id DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$camera", cameraId);
        command.Parameters.AddWithValue("$from", GlobalIds.Prefix(from));
        command.Parameters.AddWithValue("$to", GlobalIds.Prefix(endedBy.AddMilliseconds(1)));
        command.Parameters.AddWithValue("$endedBy", endedBy.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$limit", limit);
        return ReadObjects(command, full: true);
    }

    /// <summary>How many of our detector's objects started from <paramref name="from"/> to before <paramref name="to"/>.</summary>
    public int CountDetectorBetween(DateTimeOffset from, DateTimeOffset to)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM objects WHERE id >= $from AND id < $to AND source = '{AnalysisSources.ServerAnalytics}' AND weak = 0;";
        command.Parameters.AddWithValue("$from", GlobalIds.Prefix(from));
        command.Parameters.AddWithValue("$to", GlobalIds.Prefix(to.AddMilliseconds(1)));
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>True when the review item is an alert (a track already an alert has its plate read ahead of other work).</summary>
    public bool IsAlert(string itemId)
    {
        ArgumentNullException.ThrowIfNull(itemId);
        using SqliteConnection connection = database.Connect();
        return ItemById(connection, null, itemId)?.Severity == Alert;
    }

    /// <summary>The object of id <paramref name="id"/> with every column; null when there is none.</summary>
    public ObjectRow? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        return ById(connection, null, id);
    }

    /// <summary>
    /// The best frames of a camera's objects taken before <paramref name="before"/>: their refs are cleared in one transaction and returned,
    /// for the caller to delete the files after it, and so are those of every object that started before the UTC day of
    /// <paramref name="before"/>, whose day folders the sweep deletes. It reads the camera's objects that started before then, by id.
    /// </summary>
    public IReadOnlyList<string> TakeBestFramesBefore(string cameraId, DateTimeOffset before)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT id, best_frame_ref FROM objects INDEXED BY objects_by_camera
                WHERE camera_id = $camera AND id < $below AND best_frame_ref IS NOT NULL AND (id < $day OR best_frame_at_ms < $before);
                """;
            command.Parameters.AddWithValue("$camera", cameraId);
            command.Parameters.AddWithValue("$below", GlobalIds.Prefix(before));

            // A file's folder is the UTC day of its object's start, and the sweep deletes the folders of the days before that of the
            // footage: every object that started before that day loses its ref with them, whenever its best frame was taken.
            command.Parameters.AddWithValue("$day", GlobalIds.Prefix(new DateTimeOffset(before.UtcDateTime.Date, TimeSpan.Zero)));
            command.Parameters.AddWithValue("$before", before.ToUnixTimeMilliseconds());
            var taken = new List<(string Id, string Ref)>();
            using (SqliteDataReader reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    taken.Add((reader.GetString(0), reader.GetString(1)));
                }
            }

            foreach ((string id, _) in taken)
            {
                using SqliteCommand clear = connection.CreateCommand();
                clear.Transaction = transaction;
                clear.CommandText = "UPDATE objects SET best_frame_ref = NULL WHERE id = $id;";
                clear.Parameters.AddWithValue("$id", id);
                clear.ExecuteNonQuery();
            }

            return (IReadOnlyList<string>)[.. taken.Select(row => row.Ref)];
        });
    }

    /// <summary>
    /// Object linking from the side of an object that has just ended: links it to each object of the other source (ours and the camera's Profile M)
    /// on its camera that <see cref="ObjectLinker.Links"/> pairs it with, in one transaction. The candidates are read by id, from those that
    /// started up to the longest a camera event lasts (<see cref="SettingLimits.MaxEventDuration"/>) before it to those that started within
    /// <see cref="ObjectLinker.StartWithin"/> after its end. Neither object changes.
    /// </summary>
    /// <returns>How many links were written; none for an object still open or of another source.</returns>
    public int LinkSameMoment(ObjectRow ended)
    {
        ArgumentNullException.ThrowIfNull(ended);
        string? other = ended.Source switch
        {
            AnalysisSources.ServerAnalytics => CameraEventSources.ProfileM,
            CameraEventSources.ProfileM => AnalysisSources.ServerAnalytics,
            _ => null,
        };
        if (ended.End is not { } end || other is null || ended.Weak)
        {
            return 0;
        }

        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"SELECT {ObjectColumns} FROM objects INDEXED BY objects_by_camera WHERE camera_id = $camera AND id >= $from AND id < $to AND source = $source AND weak = 0;";
            command.Parameters.AddWithValue("$camera", ended.CameraId);
            command.Parameters.AddWithValue("$from", GlobalIds.Prefix(ended.Start - SettingLimits.MaxEventDuration));
            command.Parameters.AddWithValue("$to", GlobalIds.Prefix(end + ObjectLinker.StartWithin + TimeSpan.FromMilliseconds(1)));
            command.Parameters.AddWithValue("$source", other);
            LinkCandidate[] candidates = [.. ReadObjects(command).Select(row => new LinkCandidate(row.Id, row.Label, row.Start, row.End))];
            IReadOnlyList<(string ObjectId, double Score)> links = ObjectLinker.Links(new LinkCandidate(ended.Id, ended.Label, ended.Start, end), candidates);
            foreach ((string objectId, double score) in links)
            {
                InsertLink(connection, transaction, ended.Id, objectId, ObjectLinker.SameMoment, score);
            }

            return links.Count;
        });
    }

    /// <summary>The objects of a review item (objects_by_review_item).</summary>
    public IReadOnlyList<ObjectRow> InItem(string reviewItemId)
    {
        ArgumentNullException.ThrowIfNull(reviewItemId);
        using SqliteConnection connection = database.Connect();
        return InItem(connection, null, reviewItemId);
    }

    /// <summary>The camera's item that starts at or before <paramref name="at"/>, and the first that starts after it (review_items_by_camera).</summary>
    public (ReviewItemRow? AtOrBefore, ReviewItemRow? After) ItemsAround(string cameraId, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        using SqliteConnection connection = database.Connect();
        return ItemsAround(connection, null, cameraId, at);
    }

    /// <summary>Makes the review item, or changes its times and severity. Its <c>updated_ms</c> moves only when one of them changes.</summary>
    public void Upsert(ReviewItemRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        database.Write((connection, transaction) => WriteItem(connection, transaction, row));
    }

    /// <summary>Open objects whose last update is older than <paramref name="before"/> (objects_open).</summary>
    public IReadOnlyList<ObjectRow> StaleOpen(DateTimeOffset before)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = StaleOpenQuery;
        command.Parameters.AddWithValue("$before", before.ToUnixTimeMilliseconds());
        return ReadObjects(command);
    }

    /// <summary>The query of <see cref="StaleOpen"/>: it reads the open objects' index across cameras, never the table (the open set is small).</summary>
    internal const string StaleOpenQuery = $"SELECT {ObjectColumns} FROM objects INDEXED BY objects_open WHERE end_ms IS NULL AND updated_ms < $before;";

    /// <summary>
    /// Links two objects, the pair in ordinal order so that it has one row whatever the order it is given in; a second link of the
    /// pair changes its reason and score and keeps the time it was made.
    /// </summary>
    public void Link(string objectIdA, string objectIdB, string reason, double? score)
    {
        ArgumentException.ThrowIfNullOrEmpty(objectIdA);
        ArgumentException.ThrowIfNullOrEmpty(objectIdB);
        ArgumentException.ThrowIfNullOrEmpty(reason);
        if (string.Equals(objectIdA, objectIdB, StringComparison.Ordinal))
        {
            throw new ArgumentException("An object is not linked to itself.", nameof(objectIdB));
        }

        database.Write((connection, transaction) => InsertLink(connection, transaction, objectIdA, objectIdB, reason, score));
    }

    private int InsertLink(SqliteConnection connection, SqliteTransaction transaction, string objectIdA, string objectIdB, string reason, double? score)
    {
        (string a, string b) = string.CompareOrdinal(objectIdA, objectIdB) < 0 ? (objectIdA, objectIdB) : (objectIdB, objectIdA);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO object_links (object_id_a, object_id_b, reason, score, created_ms) VALUES ($a, $b, $reason, $score, $created)
            ON CONFLICT (object_id_a, object_id_b) DO UPDATE SET reason = excluded.reason, score = excluded.score;
            """;
        command.Parameters.AddWithValue("$a", a);
        command.Parameters.AddWithValue("$b", b);
        command.Parameters.AddWithValue("$reason", reason);
        command.Parameters.AddWithValue("$score", score is { } value ? value : DBNull.Value);
        command.Parameters.AddWithValue("$created", time.GetUtcNow().ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery();
    }

    /// <summary>Places <paramref name="made"/> in the item its times choose and writes it with <paramref name="write"/>; within the caller's transaction.</summary>
    private ObjectRow PlaceIn(SqliteConnection connection, SqliteTransaction transaction, ObjectRow made, Action<SqliteConnection, SqliteTransaction, ObjectRow> write,
        Action<ReviewItemRow>? opened = null)
    {
        (ReviewItemRow? before, ReviewItemRow? after) = ItemsAround(connection, transaction, made.CameraId, made.Start);
        string itemId;
        switch (ReviewGrouping.Choose(made.Start, made.End, Span(before), Span(after)))
        {
            case ReviewChoice.Into into:
                itemId = into.ItemId;
                ReviewItemRow joined = into.ItemId == before?.Id ? before : after!;
                WriteItem(connection, transaction, joined with { Start = into.NewStart, End = into.NewEnd });
                break;
            case ReviewChoice.New fresh:
                itemId = GlobalIds.New(fresh.Start, Random);
                ReviewItemRow newItem = new(itemId, made.CameraId, fresh.Start, fresh.End, Detection);
                WriteItem(connection, transaction, newItem);
                opened?.Invoke(newItem);
                break;
            default:
                throw new InvalidOperationException("Not a review choice.");
        }

        ObjectRow placed = made with { ReviewItemId = itemId };
        write(connection, transaction, placed);
        Settle(connection, transaction, itemId);
        if (before is not null && before.Id != itemId)
        {
            Settle(connection, transaction, before.Id);
        }

        return placed;
    }

    /// <summary>True when <paramref name="eventId"/> is null or names an event in the log.</summary>
    private static bool EventExists(SqliteConnection connection, SqliteTransaction transaction, string? eventId)
    {
        if (eventId is null)
        {
            return true;
        }

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM events WHERE id = $id;";
        command.Parameters.AddWithValue("$id", eventId);
        return command.ExecuteScalar() is not null;
    }

    private static ObjectRow? ById(SqliteConnection connection, SqliteTransaction? transaction, string id)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {FullColumns} FROM objects WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return ReadObjects(command, full: true).FirstOrDefault();
    }

    /// <summary>Writes every column of a detector's object; its camera and source stay what they were made with.</summary>
    private static void WriteDetector(SqliteConnection connection, SqliteTransaction transaction, ObjectRow row)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT INTO objects ({FullColumns})
            VALUES ($id, $camera, $source, $label, $sub, $start, $end, $reason, $score, $track, $event, $item, $updated,
                $box, $ground, $zones, $best_at, $best_ref, $stream, $model, $model_version, $ptz_away, $weak)
            ON CONFLICT (id) DO UPDATE SET label = excluded.label, sub_label = excluded.sub_label, start_ms = excluded.start_ms,
                end_ms = excluded.end_ms, end_reason = excluded.end_reason, max_score = excluded.max_score, track_id = excluded.track_id,
                event_id = excluded.event_id, review_item_id = excluded.review_item_id, updated_ms = excluded.updated_ms,
                box_path = excluded.box_path, ground_point_path = excluded.ground_point_path, zones_entered = excluded.zones_entered,
                best_frame_at_ms = excluded.best_frame_at_ms, best_frame_ref = excluded.best_frame_ref, stream = excluded.stream,
                model = excluded.model, model_version = excluded.model_version, ptz_away = excluded.ptz_away, weak = excluded.weak;
            """;
        Bind(command, row);
        command.Parameters.AddWithValue("$box", (object?)row.BoxPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$ground", (object?)row.GroundPointPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$zones", JsonSerializer.Serialize(row.ZonesEntered ?? []));
        command.Parameters.AddWithValue("$best_at", row.BestFrameAt is { } at ? at.ToUnixTimeMilliseconds() : DBNull.Value);
        command.Parameters.AddWithValue("$best_ref", (object?)row.BestFrameRef ?? DBNull.Value);
        command.Parameters.AddWithValue("$stream", (object?)row.Stream ?? DBNull.Value);
        command.Parameters.AddWithValue("$model", (object?)row.Model ?? DBNull.Value);
        command.Parameters.AddWithValue("$model_version", (object?)row.ModelVersion ?? DBNull.Value);
        command.Parameters.AddWithValue("$ptz_away", row.PtzAway ? 1 : 0);
        command.Parameters.AddWithValue("$weak", row.Weak ? 1 : 0);
        command.ExecuteNonQuery();
    }

    private void Settle(SqliteConnection connection, SqliteTransaction transaction, string itemId)
    {
        if (ItemById(connection, transaction, itemId) is not { } self)
        {
            return;
        }

        List<ObjectRow> members = InItem(connection, transaction, itemId);
        if (members.Count == 0)
        {
            return;
        }

        ReviewItemRow? next = FirstItem(connection, transaction, self.CameraId, "start_ms > $at ORDER BY start_ms", self.Start.ToUnixTimeMilliseconds());
        DateTimeOffset? end = members.Any(member => member.End is null) ? null : members.Max(member => member.End);
        DateTimeOffset? bounded = ReviewGrouping.Bound(self.Start, end, Span(next));
        if (bounded != self.End)
        {
            WriteItem(connection, transaction, self with { End = bounded });
        }
    }

    private static void WriteObject(SqliteConnection connection, SqliteTransaction transaction, ObjectRow row)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT INTO objects ({ObjectColumns})
            VALUES ($id, $camera, $source, $label, $sub, $start, $end, $reason, $score, $track, $event, $item, $updated)
            ON CONFLICT (id) DO UPDATE SET label = excluded.label, sub_label = excluded.sub_label, start_ms = excluded.start_ms,
                end_ms = excluded.end_ms, end_reason = excluded.end_reason, max_score = excluded.max_score, track_id = excluded.track_id,
                event_id = excluded.event_id, review_item_id = excluded.review_item_id, updated_ms = excluded.updated_ms;
            """;
        Bind(command, row);
        command.ExecuteNonQuery();
    }

    /// <summary>Binds the thirteen columns both sources write.</summary>
    private static void Bind(SqliteCommand command, ObjectRow row)
    {
        command.Parameters.AddWithValue("$id", row.Id);
        command.Parameters.AddWithValue("$camera", row.CameraId);
        command.Parameters.AddWithValue("$source", row.Source);
        command.Parameters.AddWithValue("$label", row.Label);
        command.Parameters.AddWithValue("$sub", (object?)row.SubLabel ?? DBNull.Value);
        command.Parameters.AddWithValue("$start", row.Start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end", row.End is { } end ? end.ToUnixTimeMilliseconds() : DBNull.Value);
        command.Parameters.AddWithValue("$reason", (object?)row.EndReason ?? DBNull.Value);
        command.Parameters.AddWithValue("$score", row.MaxScore is { } score ? score : DBNull.Value);
        command.Parameters.AddWithValue("$track", (object?)row.TrackId ?? DBNull.Value);
        command.Parameters.AddWithValue("$event", (object?)row.EventId ?? DBNull.Value);
        command.Parameters.AddWithValue("$item", (object?)row.ReviewItemId ?? DBNull.Value);
        command.Parameters.AddWithValue("$updated", row.LastUpdate.ToUnixTimeMilliseconds());
    }

    private int WriteItem(SqliteConnection connection, SqliteTransaction transaction, ReviewItemRow row)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        // An alert item stays one, whatever a writer with an older read of it says.
        command.CommandText = $"""
            INSERT INTO review_items (id, camera_id, start_ms, end_ms, severity, updated_ms)
            VALUES ($id, $camera, $start, $end, $severity, $updated)
            ON CONFLICT (id) DO UPDATE SET start_ms = excluded.start_ms, end_ms = excluded.end_ms,
                severity = CASE WHEN review_items.severity = '{Alert}' THEN '{Alert}' ELSE excluded.severity END, updated_ms = excluded.updated_ms
            WHERE start_ms IS NOT excluded.start_ms OR end_ms IS NOT excluded.end_ms
                OR (severity IS NOT excluded.severity AND review_items.severity IS NOT '{Alert}');
            """;
        command.Parameters.AddWithValue("$id", row.Id);
        command.Parameters.AddWithValue("$camera", row.CameraId);
        command.Parameters.AddWithValue("$start", row.Start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end", row.End is { } end ? end.ToUnixTimeMilliseconds() : DBNull.Value);
        command.Parameters.AddWithValue("$severity", row.Severity);
        command.Parameters.AddWithValue("$updated", time.GetUtcNow().ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery();
    }

    private static ObjectRow? ByEvent(SqliteConnection connection, SqliteTransaction? transaction, string eventId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {ObjectColumns} FROM objects WHERE event_id = $event ORDER BY id LIMIT 1;";
        command.Parameters.AddWithValue("$event", eventId);
        return ReadObjects(command).FirstOrDefault();
    }

    private static List<ObjectRow> InItem(SqliteConnection connection, SqliteTransaction? transaction, string reviewItemId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {ObjectColumns} FROM objects WHERE review_item_id = $item;";
        command.Parameters.AddWithValue("$item", reviewItemId);
        return ReadObjects(command);
    }

    private static (ReviewItemRow? AtOrBefore, ReviewItemRow? After) ItemsAround(SqliteConnection connection, SqliteTransaction? transaction, string cameraId, DateTimeOffset at)
    {
        long ms = at.ToUnixTimeMilliseconds();
        return (FirstItem(connection, transaction, cameraId, "start_ms <= $at ORDER BY start_ms DESC", ms),
            FirstItem(connection, transaction, cameraId, "start_ms > $at ORDER BY start_ms", ms));
    }

    private static ReviewItemRow? ItemById(SqliteConnection connection, SqliteTransaction? transaction, string itemId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {ItemColumns} FROM review_items WHERE id = $id;";
        command.Parameters.AddWithValue("$id", itemId);
        return ReadItem(command);
    }

    private static ReviewItemRow? FirstItem(SqliteConnection connection, SqliteTransaction? transaction, string cameraId, string condition, long at)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {ItemColumns} FROM review_items WHERE camera_id = $camera AND {condition} LIMIT 1;";
        command.Parameters.AddWithValue("$camera", cameraId);
        command.Parameters.AddWithValue("$at", at);
        return ReadItem(command);
    }

    private static ReviewItemRow? ReadItem(SqliteCommand command)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new ReviewItemRow(
            reader.GetString(0),
            reader.GetString(1),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)),
            reader.IsDBNull(3) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
            reader.GetString(4));
    }

    private static ReviewSpan? Span(ReviewItemRow? row) => row is null ? null : new ReviewSpan(row.Id, row.Start, row.End);

    /// <param name="full">True when the command reads <see cref="FullColumns"/>: the detector's columns are read too.</param>
    private static List<ObjectRow> ReadObjects(SqliteCommand command, bool full = false)
    {
        var rows = new List<ObjectRow>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ObjectRow row = new(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
                reader.IsDBNull(6) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetDouble(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(12)));
            if (full)
            {
                row = row with
                {
                    BoxPath = reader.IsDBNull(13) ? null : (byte[])reader.GetValue(13),
                    GroundPointPath = reader.IsDBNull(14) ? null : (byte[])reader.GetValue(14),
                    ZonesEntered = JsonSerializer.Deserialize<string[]>(reader.GetString(15)) ?? [],
                    BestFrameAt = reader.IsDBNull(16) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(16)),
                    BestFrameRef = reader.IsDBNull(17) ? null : reader.GetString(17),
                    Stream = reader.IsDBNull(18) ? null : reader.GetString(18),
                    Model = reader.IsDBNull(19) ? null : reader.GetString(19),
                    ModelVersion = reader.IsDBNull(20) ? null : reader.GetString(20),
                    PtzAway = reader.GetInt64(21) != 0,
                    Weak = reader.GetInt64(22) != 0,
                };
            }

            rows.Add(row);
        }

        return rows;
    }
}
