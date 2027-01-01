using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The control plane's database: one SQLite file in write-ahead-log mode. It is the source of
/// truth for cameras, settings, users and sessions; the media core never opens it.
/// <para>
/// One process has it open. A file beside it, <c>control.sqlite.lock</c>, is held open so that
/// nobody else can open it, from <see cref="Open(string)"/> to <see cref="Dispose"/>; a second
/// opening of the same file fails at once. The lock file stays for good, like the one beside a
/// key file: a lock is an open file and nothing else, so one left by a process that died is
/// simply opened by the next. It rests on the runtime's file locking, so with
/// <c>DOTNET_SYSTEM_IO_DISABLEFILELOCKING</c> set, or on a file system without locks, it excludes nobody.
/// </para>
/// <para>
/// The schema has a version. Opening a database of an older version first copies it, whole, to
/// <c>control.sqlite.v&lt;old&gt;.bak</c> and then runs the migrations after it in one transaction:
/// all of them happen or none. A database of a newer version is refused before anything is
/// written to it: an older release must not guess. So is a file that is not a database, and one
/// whose schema version or configuration version is not a number; the control database is never
/// set aside and made anew, because nothing else holds what is in it.
/// </para>
/// <para>
/// Power cuts. The log makes a commit all-or-nothing. Every connection also runs at
/// <c>synchronous = FULL</c>, so a commit has reached the disk when it returns. With the cheaper
/// <c>NORMAL</c> a power cut could take back the last commits without damaging the file, and that
/// is not enough here: a configuration version that was handed to the media core, which keeps what
/// it applied, would be handed out a second time for a different configuration. Changes are a
/// person's clicks, a few a day, and what an added module says of itself, one a minute at most, so the wait for the disk costs nothing that matters.
/// </para>
/// <para>
/// Threads. Every operation takes a connection of its own from a small pool
/// (<see cref="Connect"/>) and gives it back; a connection is never shared between threads. The
/// log lets any number of readers work beside the one writer, each seeing whole commits only.
/// Writers go one at a time: <see cref="Write{T}"/> holds a lock for the length of its
/// transaction, and a transaction that writes begins by taking the database's write lock, so
/// a writer that comes in by <see cref="Connect"/> alone waits for it (up to the connection's
/// thirty seconds) instead of failing half way.
/// </para>
/// <para>
/// The configuration version counts every change the media core has to hear of (a camera added
/// or removed, a login or a setting changed). It is taken inside the transaction that makes the
/// change, so a change that is rolled back takes no number. It never goes back and never starts
/// again: a stored version that cannot be read is an error, not zero.
/// </para>
/// <para>
/// On Unix the database, its backups and the lock file are made for their owner only (0600).
/// SQLite makes the log and its index (<c>-wal</c>, <c>-shm</c>) itself, with the mode of the
/// database file. Files that are already there keep the mode they have. Whoever makes the data
/// directory should make it for its owner only (0700).
/// </para>
/// </summary>
public sealed class ControlDatabase : IDisposable
{
    public const string FileName = "control.sqlite";
    public const int SchemaVersion = 42;

    private const string SiteIdKey = "site_id";
    private const string SchemaVersionKey = "schema_version";
    private const string ConfigVersionKey = "config_version";
    private const string ReplacementHoldKey = "replacement_hold";
    private const string EventJournalMarkKey = "event_journal_mark";
    private const string EventJournalMarkName = "mark of the event journal";
    private const int SqliteCorrupt = 11;
    private const int SqliteNotADatabase = 26;
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string _path;
    private readonly string _connectionString;
    private readonly FileStream _held;
    private readonly Lock _writing = new();
    private string? _siteId;

    private ControlDatabase(string path, FileStream held)
    {
        _path = path;
        _held = held;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, Pooling = true }.ToString();
    }

    /// <summary>
    /// One entry per schema version, applied in order. Never edit an entry that has shipped; add one
    /// and raise <see cref="SchemaVersion"/>. The <c>meta</c> table is made before the first entry.
    /// </summary>
    internal static IReadOnlyList<string> Migrations { get; } =
    [
        """
        CREATE TABLE cameras (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            manufacturer TEXT NOT NULL,
            model TEXT NOT NULL,
            host TEXT NOT NULL COLLATE NOCASE,
            device_service TEXT,
            main_profile TEXT,
            sub_profile TEXT,
            secret BLOB NOT NULL,
            created_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE retired_camera_ids (
            id TEXT PRIMARY KEY,
            retired_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE settings (
            scope TEXT PRIMARY KEY,
            json TEXT NOT NULL,
            updated_ms INTEGER NOT NULL,
            revision INTEGER NOT NULL DEFAULT 1
        ) WITHOUT ROWID;
        CREATE TABLE users (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            name_key TEXT NOT NULL UNIQUE,
            password_hash TEXT NOT NULL,
            role TEXT NOT NULL,
            created_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE sessions (
            token_hash BLOB PRIMARY KEY,
            user_id TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            created_ms INTEGER NOT NULL,
            last_seen_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX sessions_by_user ON sessions (user_id, last_seen_ms);
        CREATE TABLE known_browsers (
            token_hash BLOB PRIMARY KEY,
            user_id TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            created_ms INTEGER NOT NULL,
            last_seen_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX known_browsers_by_user ON known_browsers (user_id, last_seen_ms);
        """,

        // 2: a camera's trusted HTTPS certificate and one it presented instead.
        """
        ALTER TABLE cameras ADD COLUMN certificate TEXT;
        ALTER TABLE cameras ADD COLUMN offered_certificate TEXT;
        """,

        // 3: a counter per stream, raised when the camera's encoder was set and the stream must be connected to again.
        """
        ALTER TABLE cameras ADD COLUMN main_generation INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE cameras ADD COLUMN sub_generation INTEGER NOT NULL DEFAULT 0;
        """,

        // 4: what a camera's PTZ was found to do, and the presets Bullseye names. Both go with the camera.
        """
        CREATE TABLE ptz_capabilities (
            camera_id TEXT PRIMARY KEY REFERENCES cameras (id) ON DELETE CASCADE,
            json TEXT NOT NULL,
            tested_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE ptz_presets (
            camera_id TEXT NOT NULL REFERENCES cameras (id) ON DELETE CASCADE,
            key TEXT NOT NULL,
            kind TEXT NOT NULL,
            name TEXT NOT NULL,
            pan REAL,
            tilt REAL,
            zoom REAL,
            camera_name TEXT,
            last_seen_ms INTEGER,
            missing INTEGER NOT NULL DEFAULT 0,
            created_ms INTEGER NOT NULL,
            PRIMARY KEY (camera_id, key)
        ) WITHOUT ROWID;
        """,

        // 5: Users with permissions, notifications, mail, cases, share links.
        """
        ALTER TABLE users ADD COLUMN permissions TEXT NOT NULL DEFAULT '';
        ALTER TABLE users ADD COLUMN view_scope TEXT NOT NULL DEFAULT '{"kind":"allExcept","cameras":[]}';
        ALTER TABLE users ADD COLUMN edit_scope TEXT NOT NULL DEFAULT '{"kind":"noneExcept","cameras":[]}';
        ALTER TABLE users ADD COLUMN email TEXT;
        ALTER TABLE users ADD COLUMN email_key TEXT;
        ALTER TABLE users ADD COLUMN status TEXT NOT NULL DEFAULT 'active';
        ALTER TABLE users ADD COLUMN must_change_password INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE users ADD COLUMN last_active_ms INTEGER;
        CREATE UNIQUE INDEX users_by_email ON users (email_key) WHERE email_key IS NOT NULL;
        CREATE TABLE invites (
            token_hash BLOB PRIMARY KEY,
            user_id TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            created_ms INTEGER NOT NULL,
            expires_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX invites_by_user ON invites (user_id);
        CREATE TABLE notification_rules (
            user_id TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            trigger TEXT NOT NULL,
            push INTEGER NOT NULL,
            email INTEGER NOT NULL,
            PRIMARY KEY (user_id, trigger)
        ) WITHOUT ROWID;
        CREATE TABLE notification_scopes (
            user_id TEXT PRIMARY KEY REFERENCES users (id) ON DELETE CASCADE,
            cameras TEXT NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE push_subscriptions (
            id TEXT PRIMARY KEY,
            user_id TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            endpoint TEXT NOT NULL UNIQUE,
            p256dh BLOB NOT NULL,
            auth BLOB NOT NULL,
            label TEXT NOT NULL,
            created_ms INTEGER NOT NULL,
            last_delivered_ms INTEGER,
            failures INTEGER NOT NULL DEFAULT 0
        ) WITHOUT ROWID;
        CREATE INDEX push_by_user ON push_subscriptions (user_id);
        CREATE TABLE deliveries (
            event_id TEXT NOT NULL,
            phase TEXT NOT NULL,
            user_id TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            channel TEXT NOT NULL,
            state TEXT NOT NULL,
            attempts INTEGER NOT NULL DEFAULT 0,
            next_try_ms INTEGER,
            created_ms INTEGER NOT NULL,
            PRIMARY KEY (event_id, phase, user_id, channel)
        ) WITHOUT ROWID;
        CREATE INDEX deliveries_due ON deliveries (state, next_try_ms);
        CREATE TABLE mail_server (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            host TEXT NOT NULL,
            port INTEGER NOT NULL,
            security TEXT NOT NULL,
            user_name TEXT NOT NULL,
            secret BLOB,
            from_address TEXT NOT NULL,
            updated_ms INTEGER NOT NULL
        );
        CREATE TABLE cases (
            id TEXT PRIMARY KEY,
            title TEXT NOT NULL,
            summary TEXT NOT NULL DEFAULT '',
            status TEXT NOT NULL DEFAULT 'open',
            owner_id TEXT REFERENCES users (id) ON DELETE SET NULL,
            owner_name TEXT NOT NULL,
            created_ms INTEGER NOT NULL,
            updated_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE case_clips (
            id TEXT PRIMARY KEY,
            case_id TEXT NOT NULL REFERENCES cases (id) ON DELETE CASCADE,
            camera_id TEXT NOT NULL,
            stream TEXT NOT NULL,
            start_ms INTEGER NOT NULL,
            end_ms INTEGER NOT NULL,
            note TEXT NOT NULL DEFAULT '',
            added_by TEXT NOT NULL,
            added_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX case_clips_by_case ON case_clips (case_id, start_ms);
        CREATE INDEX case_clips_by_camera ON case_clips (camera_id, start_ms);
        CREATE TABLE share_links (
            id BLOB PRIMARY KEY,
            case_id TEXT NOT NULL REFERENCES cases (id) ON DELETE CASCADE,
            created_by TEXT NOT NULL,
            created_ms INTEGER NOT NULL,
            expires_ms INTEGER NOT NULL,
            max_viewers INTEGER NOT NULL,
            revoked_ms INTEGER
        ) WITHOUT ROWID;
        CREATE INDEX share_links_by_case ON share_links (case_id);
        CREATE TABLE share_viewers (
            link_id BLOB NOT NULL REFERENCES share_links (id) ON DELETE CASCADE,
            viewer_hash BLOB NOT NULL,
            first_ms INTEGER NOT NULL,
            last_ms INTEGER NOT NULL,
            PRIMARY KEY (link_id, viewer_hash)
        ) WITHOUT ROWID;
        """,

        // 6: What the box is, for good: its site id, written once by SiteId() at the first start.
        """
        CREATE TABLE system_identity (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        ) WITHOUT ROWID;
        """,

        // 7: Live views, their filled slots, and each user's order of All cameras. The first migration with a trigger.
        """
        CREATE TABLE live_views (
            id TEXT PRIMARY KEY,
            owner_id TEXT,
            name TEXT NOT NULL,
            name_key TEXT NOT NULL,
            shared INTEGER NOT NULL CHECK (shared IN (0, 1)),
            layout TEXT NOT NULL CHECK (layout IN ('auto', 'fixed')),
            preset TEXT,
            pages INTEGER NOT NULL DEFAULT 1 CHECK (pages BETWEEN 1 AND 8),
            cycle INTEGER NOT NULL DEFAULT 0 CHECK (cycle IN (0, 1)),
            cycle_seconds INTEGER NOT NULL DEFAULT 10 CHECK (cycle_seconds BETWEEN 5 AND 300),
            revision INTEGER NOT NULL DEFAULT 1,
            created_ms INTEGER NOT NULL,
            updated_ms INTEGER NOT NULL,
            CHECK ((layout = 'auto' AND preset IS NULL AND pages = 1) OR (layout = 'fixed' AND preset IS NOT NULL)),
            CHECK (shared = 1 OR owner_id IS NOT NULL)
        ) WITHOUT ROWID;
        CREATE UNIQUE INDEX live_views_private_names ON live_views (owner_id, name_key) WHERE shared = 0;
        CREATE UNIQUE INDEX live_views_shared_names ON live_views (name_key) WHERE shared = 1;
        CREATE TABLE live_view_slots (
            view_id TEXT NOT NULL REFERENCES live_views (id) ON DELETE CASCADE,
            position INTEGER NOT NULL CHECK (position >= 0 AND position < 200),
            camera_id TEXT NOT NULL REFERENCES cameras (id) ON DELETE CASCADE,
            PRIMARY KEY (view_id, position),
            UNIQUE (view_id, camera_id)
        ) WITHOUT ROWID;
        CREATE TABLE live_order (
            user_id TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            camera_id TEXT NOT NULL REFERENCES cameras (id) ON DELETE CASCADE,
            PRIMARY KEY (user_id, position),
            UNIQUE (user_id, camera_id)
        ) WITHOUT ROWID;
        -- A deleted user's private views go; their shared views stay, with no owner (owner question Q8).
        CREATE TRIGGER live_views_owner_deleted AFTER DELETE ON users
        BEGIN
            DELETE FROM live_views WHERE owner_id = OLD.id AND shared = 0;
            UPDATE live_views SET owner_id = NULL WHERE owner_id = OLD.id;
        END;
        """,

        // 8: What each camera said of its audio over ONVIF when it was last read, as JSON. Goes with the camera.
        """
        CREATE TABLE camera_audio (
            camera_id TEXT PRIMARY KEY REFERENCES cameras (id) ON DELETE CASCADE,
            facts_json TEXT NOT NULL,
            read_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        """,

        // 9: The name a deleted camera last had, so its footage is still named until it ages out. Null for ids retired before.
        """
        ALTER TABLE retired_camera_ids ADD COLUMN name TEXT;
        """,

        // 10: Each camera's zones; ZoneStore keeps them, and a camera's removal deletes them in its own transaction.
        """
        CREATE TABLE zones (
            id TEXT PRIMARY KEY,
            camera_id TEXT NOT NULL,
            name TEXT NOT NULL,
            kind TEXT NOT NULL CHECK (kind IN ('alert', 'exclude', 'motion_mask')),
            points TEXT NOT NULL,          -- JSON [[x,y],…], fractions 0..1
            labels TEXT NOT NULL DEFAULT '[]',
            schedule TEXT,                 -- JSON array of 7 strings of 24 '0'/'1', or null
            min_box_height REAL,           -- percent of the frame height, or null for the camera's value: smaller detections are dropped before the tracker
            color TEXT NOT NULL,
            updated_ms INTEGER NOT NULL,
            UNIQUE (camera_id, name)
        );
        CREATE INDEX zones_by_camera ON zones (camera_id);
        """,

        // 11: detection.wake replaces detection.motion_source at every layer that stored it: server is motion, camera is the
        // camera's events, both is the two. A value no release wrote is dropped, so the layer inherits. A touched layer takes a new revision.
        """
        UPDATE settings
        SET json = CASE json_extract(json, '$."detection.motion_source"')
                WHEN 'server' THEN json_set(json_remove(json, '$."detection.motion_source"'), '$."detection.wake"', json('["motion"]'))
                WHEN 'camera' THEN json_set(json_remove(json, '$."detection.motion_source"'), '$."detection.wake"', json('["camera_events"]'))
                WHEN 'both' THEN json_set(json_remove(json, '$."detection.motion_source"'), '$."detection.wake"', json('["motion","camera_events"]'))
                ELSE json_remove(json, '$."detection.motion_source"')
            END,
            revision = revision + 1
        WHERE json_valid(json) AND json_type(json, '$."detection.motion_source"') IS NOT NULL;
        """,

        // 12: The event footage mode replaces retention.event_days at every layer that stored it: a number becomes the
        // days mode with both streams' days equal to it (1 to 3650), the explicit "same as the total days" (null) becomes off, and
        // anything else is dropped, so the layer inherits. A global layer whose event days chose fixed days before the strategy
        // existed keeps them, as the retention strategy upgrade would have read them. retention.alert_hq_days and
        // retention.event_share are no longer settings and are dropped. A touched layer takes a new revision.
        """
        UPDATE settings
        SET json = json_set(json, '$."retention.strategy"', 'days')
        WHERE scope = 'global' AND json_valid(json)
            AND json_type(json, '$."retention.event_days"') IS NOT NULL AND json_type(json, '$."retention.strategy"') IS NULL;
        UPDATE settings
        SET json = CASE
                WHEN json_type(json, '$."retention.event_days"') IN ('integer', 'real') THEN json_set(
                    json_remove(json, '$."retention.event_days"'),
                    '$."retention.event_mode"', 'days',
                    '$."retention.event_hq_days"', MIN(MAX(CAST(json_extract(json, '$."retention.event_days"') AS INTEGER), 1), 3650),
                    '$."retention.event_lq_days"', MIN(MAX(CAST(json_extract(json, '$."retention.event_days"') AS INTEGER), 1), 3650))
                WHEN json_type(json, '$."retention.event_days"') = 'null' THEN json_set(json_remove(json, '$."retention.event_days"'), '$."retention.event_mode"', 'off')
                ELSE json_remove(json, '$."retention.event_days"')
            END,
            revision = revision + 1
        WHERE json_valid(json) AND json_type(json, '$."retention.event_days"') IS NOT NULL;
        UPDATE settings
        SET json = json_remove(json, '$."retention.alert_hq_days"', '$."retention.event_share"'),
            revision = revision + 1
        WHERE json_valid(json)
            AND (json_type(json, '$."retention.alert_hq_days"') IS NOT NULL OR json_type(json, '$."retention.event_share"') IS NOT NULL);
        """,

        // 13: The wanted audio codecs replace audio.auto_aac at every layer that stored it: on becomes ["AAC"]; a camera's
        // own off becomes its own empty list, so a global on still does not reach it; a global off, or anything else, is dropped, so the
        // layer inherits (the built-in value is empty). A touched layer takes a new revision.
        """
        UPDATE settings
        SET json = CASE
                WHEN json_type(json, '$."audio.auto_aac"') = 'true' THEN json_set(json_remove(json, '$."audio.auto_aac"'), '$."camera.prefer.audio_codecs"', json('["AAC"]'))
                WHEN json_type(json, '$."audio.auto_aac"') = 'false' AND scope <> 'global' THEN json_set(json_remove(json, '$."audio.auto_aac"'), '$."camera.prefer.audio_codecs"', json('[]'))
                ELSE json_remove(json, '$."audio.auto_aac"')
            END,
            revision = revision + 1
        WHERE json_valid(json) AND json_type(json, '$."audio.auto_aac"') IS NOT NULL;
        """,

        // 14: Alert rules decide what alerts. The rules are made from today's zones, settings and matrix by the one-shot day one
        // at the first start (DayOneMigration: SQL cannot make the rules' ids), which also moves detection.ptz_away_alerts into them.
        // matrix_from names the detector rows a user without a row of the rule takes their push from: the rows its alerts went by before.
        """
        CREATE TABLE alert_rules (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 60),
            enabled INTEGER NOT NULL DEFAULT 1,
            builtin TEXT CHECK (builtin IS NULL OR builtin IN ('camera_events')),
            conditions TEXT NOT NULL,
            trigger TEXT NOT NULL CHECK (trigger IN ('enters', 'stays')),
            stays_s INTEGER CHECK (stays_s IS NULL OR stays_s BETWEEN 5 AND 600),
            schedule TEXT,
            min_score REAL CHECK (min_score IS NULL OR min_score BETWEEN 0 AND 1),
            priority TEXT NOT NULL CHECK (priority IN ('normal', 'urgent')),
            push INTEGER NOT NULL DEFAULT 0,
            cooldown_ms INTEGER CHECK (cooldown_ms IS NULL OR cooldown_ms BETWEEN 0 AND 86400000),
            armed_only INTEGER NOT NULL DEFAULT 0,
            ptz_away_whole_frame INTEGER NOT NULL DEFAULT 0,
            from_zone_id TEXT,
            matrix_from TEXT NOT NULL DEFAULT '[]',
            position INTEGER NOT NULL,
            updated_ms INTEGER NOT NULL
        );
        CREATE UNIQUE INDEX alert_rules_by_name ON alert_rules (lower(name));
        CREATE TRIGGER alert_rules_at_most_64 BEFORE INSERT ON alert_rules
        WHEN (SELECT COUNT(*) FROM alert_rules) >= 64
        BEGIN
            SELECT RAISE(ABORT, 'At most 64 alert rules.');
        END;
        """,

        // 15: "Mute this rule for 1 h", per user: the user's notices of the rule wait until until_ms; the
        // feed still collects. A mute goes with its user and with its rule.
        """
        CREATE TABLE rule_mutes (
            user_id TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            rule_id TEXT NOT NULL REFERENCES alert_rules (id) ON DELETE CASCADE,
            until_ms INTEGER NOT NULL,
            PRIMARY KEY (user_id, rule_id)
        ) WITHOUT ROWID;
        """,

        // 16: Personal views of the Alerts feed: a user's own saved filters, the feed's tabs. A view has no priority,
        // review state or actions; it goes with its user. At most 20 per user, names unique per user whatever the case.
        """
        CREATE TABLE feed_views (
            id TEXT PRIMARY KEY,
            user_id TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            name TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 60),
            filter TEXT NOT NULL,
            position INTEGER NOT NULL,
            updated_ms INTEGER NOT NULL
        );
        CREATE UNIQUE INDEX feed_views_by_name ON feed_views (user_id, lower(name));
        CREATE TRIGGER feed_views_at_most_20 BEFORE INSERT ON feed_views
        WHEN (SELECT COUNT(*) FROM feed_views WHERE user_id = NEW.user_id) >= 20
        BEGIN
            SELECT RAISE(ABORT, 'At most 20 views.');
        END;
        """,

        // 17: The filters copy. One entity, the filter: conditions as typed JSON with a version, a revision raised on every change
        // of them. A private filter has its owner and goes with them (the key cascades); a public one belongs to the box (no owner) and keeps
        // created_by for the record, with no key, so it stays when its creator goes. Built-in filters are rows with fixed ids, never deleted.
        // Each user places filters for themselves (filter_places: order, pin, hide), never someone else's private one. At most 100 private
        // filters per user. A new user is placed the built-in and public filters. (making a public filter private must clear the other
        // users' places of it; the place triggers only guard new and moved places.) Today's rules and views are copied in by the one-shot FilterMigration (SQL cannot read their JSON or know
        // day one has run); alert_rules and feed_views stay, read by their routes until the filters sync.
        """
        CREATE TABLE filters (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 60),
            owner_user_id TEXT REFERENCES users (id) ON DELETE CASCADE,
            visibility TEXT NOT NULL CHECK (visibility IN ('private', 'public')),
            built_in TEXT UNIQUE CHECK (built_in IS NULL OR built_in IN ('all_events', 'detections') OR built_in LIKE 'system:_%'),
            conditions TEXT NOT NULL,
            revision INTEGER NOT NULL DEFAULT 1 CHECK (revision >= 1),
            created_by TEXT,
            created_ms INTEGER NOT NULL,
            updated_ms INTEGER NOT NULL,
            CHECK ((visibility = 'private') = (owner_user_id IS NOT NULL)),
            CHECK (built_in IS NULL OR visibility = 'public')
        );
        CREATE UNIQUE INDEX filters_private_by_name ON filters (owner_user_id, lower(name)) WHERE owner_user_id IS NOT NULL;
        CREATE UNIQUE INDEX filters_public_by_name ON filters (lower(name)) WHERE owner_user_id IS NULL AND built_in IS NULL;
        CREATE TRIGGER filters_private_at_most_100 BEFORE INSERT ON filters
        WHEN NEW.owner_user_id IS NOT NULL AND (SELECT COUNT(*) FROM filters WHERE owner_user_id = NEW.owner_user_id) >= 100
        BEGIN
            SELECT RAISE(ABORT, 'At most 100 private filters.');
        END;
        CREATE TRIGGER filters_private_at_most_100_on_change BEFORE UPDATE OF owner_user_id ON filters
        WHEN NEW.owner_user_id IS NOT NULL AND NEW.owner_user_id IS NOT OLD.owner_user_id
            AND (SELECT COUNT(*) FROM filters WHERE owner_user_id = NEW.owner_user_id) >= 100
        BEGIN
            SELECT RAISE(ABORT, 'At most 100 private filters.');
        END;
        CREATE TRIGGER filters_built_in_stay BEFORE DELETE ON filters
        WHEN OLD.built_in IN ('all_events', 'detections')
        BEGIN
            SELECT RAISE(ABORT, 'A built-in filter cannot be deleted.');
        END;
        CREATE TABLE filter_places (
            user_id TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            filter_id TEXT NOT NULL REFERENCES filters (id) ON DELETE CASCADE,
            position INTEGER NOT NULL,
            pinned INTEGER NOT NULL DEFAULT 0 CHECK (pinned IN (0, 1)),
            hidden INTEGER NOT NULL DEFAULT 0 CHECK (hidden IN (0, 1)),
            PRIMARY KEY (user_id, filter_id)
        ) WITHOUT ROWID;
        CREATE INDEX filter_places_by_filter ON filter_places (filter_id);
        CREATE TRIGGER filter_places_own_or_public BEFORE INSERT ON filter_places
        WHEN (SELECT owner_user_id FROM filters WHERE id = NEW.filter_id) IS NOT NULL
            AND (SELECT owner_user_id FROM filters WHERE id = NEW.filter_id) <> NEW.user_id
        BEGIN
            SELECT RAISE(ABORT, 'A private filter is placed by its owner only.');
        END;
        CREATE TRIGGER filter_places_own_or_public_on_change BEFORE UPDATE OF user_id, filter_id ON filter_places
        WHEN (SELECT owner_user_id FROM filters WHERE id = NEW.filter_id) IS NOT NULL
            AND (SELECT owner_user_id FROM filters WHERE id = NEW.filter_id) <> NEW.user_id
        BEGIN
            SELECT RAISE(ABORT, 'A private filter is placed by its owner only.');
        END;
        CREATE TRIGGER users_get_filter_places AFTER INSERT ON users
        BEGIN
            INSERT INTO filter_places (user_id, filter_id, position)
            SELECT NEW.id, id, ROW_NUMBER() OVER (
                    ORDER BY CASE built_in WHEN 'all_events' THEN 0 WHEN 'detections' THEN 1 ELSE 2 END, created_ms, id) - 1
            FROM filters WHERE owner_user_id IS NULL;
        END;
        INSERT INTO filters (id, name, owner_user_id, visibility, built_in, conditions, revision, created_by, created_ms, updated_ms)
        VALUES
            ('00000000000000000000000000000001', 'All events', NULL, 'public', 'all_events', '{"version":1,"all":[]}', 1, NULL,
                CAST(strftime('%s', 'now') AS INTEGER) * 1000, CAST(strftime('%s', 'now') AS INTEGER) * 1000),
            ('00000000000000000000000000000002', 'Detections', NULL, 'public', 'detections',
                '{"version":1,"all":[{"kind":"label","include":[],"leaveOut":[]}]}', 1, NULL,
                CAST(strftime('%s', 'now') AS INTEGER) * 1000, CAST(strftime('%s', 'now') AS INTEGER) * 1000);
        """,

        // 18: The subscriptions copy. A subscription is one user's "notify me about this filter": its channels (a JSON array of
        // channel names), level, break between notices (null: the camera's notifications.break_time), quiet hours (seven days of 24 hours, as a
        // schedule), who set it, whether its user may leave it, and until when it is paused. One per user and filter; it goes with its
        // user and with its filter. There is no "only while armed" (Armed is deferred). The system filters (built_in 'system:<trigger>')
        // are made by the one-shot SubscriptionMigration (their ids are hashes SQL cannot make); like the other built-ins they are never deleted,
        // and they are no one's place in the feed: a new user is placed the public filters but not them.
        """
        CREATE TABLE subscriptions (
            id TEXT PRIMARY KEY,
            user_id TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            filter_id TEXT NOT NULL REFERENCES filters (id) ON DELETE CASCADE,
            channels TEXT NOT NULL,
            level TEXT NOT NULL DEFAULT 'normal' CHECK (level IN ('normal', 'important', 'critical')),
            break_ms INTEGER CHECK (break_ms IS NULL OR break_ms BETWEEN 0 AND 86400000),
            quiet_hours TEXT,
            set_by TEXT NOT NULL CHECK (set_by IN ('self', 'admin')),
            set_by_user_id TEXT,
            policy TEXT NOT NULL DEFAULT 'may_leave' CHECK (policy IN ('may_leave', 'mandatory')),
            paused_until_ms INTEGER,
            created_ms INTEGER NOT NULL,
            updated_ms INTEGER NOT NULL,
            UNIQUE (user_id, filter_id)
        );
        CREATE INDEX subscriptions_by_filter ON subscriptions (filter_id);
        CREATE TRIGGER filters_system_stay BEFORE DELETE ON filters
        WHEN OLD.built_in LIKE 'system:%'
        BEGIN
            SELECT RAISE(ABORT, 'A built-in filter cannot be deleted.');
        END;
        DROP TRIGGER users_get_filter_places;
        CREATE TRIGGER users_get_filter_places AFTER INSERT ON users
        BEGIN
            INSERT INTO filter_places (user_id, filter_id, position)
            SELECT NEW.id, id, ROW_NUMBER() OVER (
                    ORDER BY CASE built_in WHEN 'all_events' THEN 0 WHEN 'detections' THEN 1 ELSE 2 END, created_ms, id) - 1
            FROM filters WHERE owner_user_id IS NULL AND (built_in IS NULL OR built_in NOT LIKE 'system:%');
        END;
        """,

        // 19: The rules copy. A rule on a filter is an admin's record on top of it: its kind, its params (typed JSON
        // with a version), on or off, off until a moment (then on again by itself), and who made it (null: the migration). It goes with its
        // filter. The kind has no CHECK: a later action (ptz_autotrack, webhook, mqtt, siren) is a new kind, never a change of this table.
        // The one-shot FilterRuleMigration fills it from today's alert rules.
        """
        CREATE TABLE filter_rules (
            id TEXT PRIMARY KEY,
            filter_id TEXT NOT NULL REFERENCES filters (id) ON DELETE CASCADE,
            kind TEXT NOT NULL,
            params TEXT NOT NULL,
            enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
            off_until_ms INTEGER,
            made_by_user_id TEXT,
            created_ms INTEGER NOT NULL,
            updated_ms INTEGER NOT NULL
        );
        CREATE INDEX filter_rules_by_filter ON filter_rules (filter_id);
        """,

        // 20: The switchover. One stamp for the filters, the subscriptions and the rules on filters: every write of any of
        // them, by whatever path (a store, a sync inside an old route's write, a migration, a cascade), raises it. The readers at event time
        // (the dispatcher's subscriptions, the rules' reader) keep them in memory and read them again only when the stamp has moved.
        """
        CREATE TABLE filter_stamp (id INTEGER PRIMARY KEY CHECK (id = 1), stamp INTEGER NOT NULL);
        INSERT INTO filter_stamp (id, stamp) VALUES (1, 0);
        CREATE TRIGGER filters_stamp_insert AFTER INSERT ON filters BEGIN UPDATE filter_stamp SET stamp = stamp + 1; END;
        CREATE TRIGGER filters_stamp_update AFTER UPDATE ON filters BEGIN UPDATE filter_stamp SET stamp = stamp + 1; END;
        CREATE TRIGGER filters_stamp_delete AFTER DELETE ON filters BEGIN UPDATE filter_stamp SET stamp = stamp + 1; END;
        CREATE TRIGGER subscriptions_stamp_insert AFTER INSERT ON subscriptions BEGIN UPDATE filter_stamp SET stamp = stamp + 1; END;
        CREATE TRIGGER subscriptions_stamp_update AFTER UPDATE ON subscriptions BEGIN UPDATE filter_stamp SET stamp = stamp + 1; END;
        CREATE TRIGGER subscriptions_stamp_delete AFTER DELETE ON subscriptions BEGIN UPDATE filter_stamp SET stamp = stamp + 1; END;
        CREATE TRIGGER filter_rules_stamp_insert AFTER INSERT ON filter_rules BEGIN UPDATE filter_stamp SET stamp = stamp + 1; END;
        CREATE TRIGGER filter_rules_stamp_update AFTER UPDATE ON filter_rules BEGIN UPDATE filter_stamp SET stamp = stamp + 1; END;
        CREATE TRIGGER filter_rules_stamp_delete AFTER DELETE ON filter_rules BEGIN UPDATE filter_stamp SET stamp = stamp + 1; END;
        """,

        // 21: The switchover (owner's decision): a filter's note, a short line about how it came to be, for example the limits a feed view
        // had that filters dropped ("Rule limit removed: open the Front door filter instead."). Null for most filters.
        """
        ALTER TABLE filters ADD COLUMN note TEXT;
        """,

        // 22: A user who signs up after a filter notifies everyone is covered too. A public filter's audience "everyone": a user
        // made later is given the admin's subscription (may leave) at these channels and level. No row: the chosen users, the subscriptions
        // as they stand. A user who left an "everyone" subscription is kept out: never given it again, by an arrival or the audience set again.
        """
        CREATE TABLE filter_audiences (
            filter_id TEXT PRIMARY KEY REFERENCES filters (id) ON DELETE CASCADE,
            audience TEXT NOT NULL CHECK (audience IN ('everyone')),
            channels TEXT NOT NULL,
            level TEXT NOT NULL DEFAULT 'normal' CHECK (level IN ('normal', 'important', 'critical')),
            set_by_user_id TEXT,
            updated_ms INTEGER NOT NULL
        );
        -- An audience is a public filter's (E2 review): whatever path makes one private (the routes refuse it today), it goes, and
        -- coming back public joins no one by itself.
        CREATE TRIGGER filters_audience_private AFTER UPDATE OF visibility ON filters
        WHEN NEW.visibility = 'private'
        BEGIN
            DELETE FROM filter_audiences WHERE filter_id = NEW.id;
        END;
        CREATE TABLE filter_audience_leaves (
            filter_id TEXT NOT NULL REFERENCES filters (id) ON DELETE CASCADE,
            user_id TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            left_ms INTEGER NOT NULL,
            PRIMARY KEY (filter_id, user_id)
        );
        """,

        // 23: Delivery settings: HOW notices reach a user, one row per user, none until they change anything (the defaults
        // are today's behaviour). The channels each level must not use (a JSON object of level to channel names: kept as the ones turned off, so
        // a channel added later starts on), quiet hours (seven days of 24 hours, as a schedule) on the wall clock of the user's time zone (null:
        // the box's), and a pause of all but critical notices. A push device's label the user named themselves is kept when the browser
        // subscribes again; a device that moves to another user is named by the browser again.
        """
        CREATE TABLE delivery_settings (
            user_id TEXT PRIMARY KEY REFERENCES users (id) ON DELETE CASCADE,
            channels_off TEXT NOT NULL DEFAULT '{}',
            quiet_hours TEXT,
            time_zone TEXT,
            paused_until_ms INTEGER,
            updated_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        ALTER TABLE push_subscriptions ADD COLUMN named INTEGER NOT NULL DEFAULT 0 CHECK (named IN (0, 1));
        -- A subscription follows the channels its user's Settings give its level (1), or has its own as a visible override (0). Every
        -- subscription made before keeps its own channels until DeliveryChannelsMigration sets each user's levels and lets those that match follow.
        ALTER TABLE subscriptions ADD COLUMN follows_level INTEGER NOT NULL DEFAULT 0 CHECK (follows_level IN (0, 1));
        """,

        // 24: The identities and lists of the modules (plates and faces, one schema), the
        // per-list cooldowns, the re-index runs, and the sub-to-main offset of each camera. Every table but the offsets carries
        // the module that made its rows, so "delete this module's data" is one WHERE module = ? each (ModuleTableRules.Shared); a child
        // row also goes with its parent (ON DELETE CASCADE), and the manifests name the children first so the audited counts are each
        // table's own. A child's keys name its parent and its module together, so a row can only hang from a parent of its own module and
        // no cascade of one module reaches another's rows. The offsets are the camera's, measured for every tier-2 module, and are the
        // core's. A list with no cooldown of its own follows notifications.break_time. The re-index runs are swept by their task.
        """
        CREATE TABLE identities (
            id TEXT PRIMARY KEY,
            module TEXT NOT NULL,
            kind TEXT NOT NULL CHECK (kind IN ('person', 'plate', 'reid_cluster')),
            name TEXT,
            created_ms INTEGER NOT NULL,
            created_by TEXT NOT NULL,
            updated_ms INTEGER NOT NULL,
            UNIQUE (id, module)) WITHOUT ROWID;
        CREATE INDEX identities_by_module ON identities (module, kind);
        CREATE TABLE identity_members (
            id TEXT PRIMARY KEY,
            identity_id TEXT NOT NULL,
            module TEXT NOT NULL,
            member_kind TEXT NOT NULL,
            value TEXT NOT NULL,
            search_key TEXT,
            created_ms INTEGER NOT NULL,
            FOREIGN KEY (identity_id, module) REFERENCES identities (id, module) ON DELETE CASCADE) WITHOUT ROWID;
        CREATE INDEX identity_members_by_key ON identity_members (module, search_key);
        CREATE INDEX identity_members_by_identity ON identity_members (identity_id, module);
        CREATE TABLE lists (
            id TEXT PRIMARY KEY,
            module TEXT NOT NULL,
            name TEXT NOT NULL,
            rule_id TEXT,
            cooldown_s INTEGER CHECK (cooldown_s IS NULL OR cooldown_s >= 0),
            created_ms INTEGER NOT NULL,
            UNIQUE (module, name),
            UNIQUE (id, module)) WITHOUT ROWID;
        CREATE TABLE list_members (
            list_id TEXT NOT NULL,
            identity_id TEXT NOT NULL,
            module TEXT NOT NULL,
            added_ms INTEGER NOT NULL,
            added_by TEXT NOT NULL,
            PRIMARY KEY (list_id, identity_id),
            FOREIGN KEY (list_id, module) REFERENCES lists (id, module) ON DELETE CASCADE,
            FOREIGN KEY (identity_id, module) REFERENCES identities (id, module) ON DELETE CASCADE) WITHOUT ROWID;
        CREATE INDEX list_members_by_list ON list_members (list_id, module);
        CREATE INDEX list_members_by_identity ON list_members (identity_id, module);
        CREATE INDEX list_members_by_module ON list_members (module);
        CREATE TABLE list_cooldowns (
            list_id TEXT NOT NULL,
            identity_id TEXT NOT NULL,
            camera_id TEXT NOT NULL,
            module TEXT NOT NULL,
            last_push_ms INTEGER NOT NULL,
            held INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (list_id, identity_id, camera_id),
            FOREIGN KEY (list_id, module) REFERENCES lists (id, module) ON DELETE CASCADE,
            FOREIGN KEY (identity_id, module) REFERENCES identities (id, module) ON DELETE CASCADE) WITHOUT ROWID;
        CREATE INDEX list_cooldowns_by_list ON list_cooldowns (list_id, module);
        CREATE INDEX list_cooldowns_by_identity ON list_cooldowns (identity_id, module);
        CREATE INDEX list_cooldowns_by_module ON list_cooldowns (module);
        CREATE TABLE camera_stream_offsets (
            camera_id TEXT PRIMARY KEY,
            offset_ms INTEGER NOT NULL,
            measured_ms INTEGER NOT NULL,
            drift_ms INTEGER) WITHOUT ROWID;
        CREATE TABLE reindex_runs (
            id TEXT PRIMARY KEY,
            camera_id TEXT NOT NULL,
            module TEXT NOT NULL,
            from_ms INTEGER NOT NULL,
            to_ms INTEGER NOT NULL,
            model_version TEXT NOT NULL,
            state TEXT NOT NULL CHECK (state IN ('queued', 'running', 'done', 'cancelled')),
            total INTEGER NOT NULL DEFAULT 0,
            done INTEGER NOT NULL DEFAULT 0,
            gone INTEGER NOT NULL DEFAULT 0,
            requested_by TEXT NOT NULL,
            requested_ms INTEGER NOT NULL) WITHOUT ROWID;
        CREATE INDEX reindex_runs_by_module ON reindex_runs (module, requested_ms);
        """,

        // 25: The face recognition module's own tables (ModuleTableRules: named after its id), so its
        // data delete takes every row of them and no module column is needed. faces_samples is a person's gallery: the aligned crop's file
        // and its vector (little-endian float16, with its model and version), kept until the person is deleted, so no events purge reaches
        // it. Its key to the identity does not cascade: a sample's crop file has to be deleted with its row, so a person with samples is
        // deleted only through FaceSampleStore, never by deleting the identity row alone. The reviewed matches (faces_verdicts) go with
        // their identity. faces_identity_deletions records a person's delete across both databases step by
        // step, so it outlives the identity row and a restart resumes it.
        """
        CREATE TABLE IF NOT EXISTS faces_samples (
            id TEXT PRIMARY KEY,
            identity_id TEXT NOT NULL REFERENCES identities (id),
            crop_ref TEXT NOT NULL,
            source TEXT NOT NULL CHECK (source IN ('sighting', 'upload')),
            source_object_id TEXT,
            quality REAL NOT NULL,
            model TEXT NOT NULL,
            model_version TEXT NOT NULL,
            dim INTEGER NOT NULL CHECK (dim > 0),
            vector BLOB NOT NULL CHECK (length(vector) = 2 * dim),
            added_by TEXT NOT NULL,
            added_ms INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS faces_samples_by_identity ON faces_samples (identity_id, quality);
        CREATE INDEX IF NOT EXISTS faces_samples_by_crop ON faces_samples (crop_ref);
        CREATE TABLE IF NOT EXISTS faces_verdicts (
            sighting_id TEXT NOT NULL,
            identity_id TEXT NOT NULL REFERENCES identities (id) ON DELETE CASCADE,
            user_id TEXT NOT NULL,
            verdict TEXT NOT NULL CHECK (verdict IN ('right', 'wrong')),
            score REAL NOT NULL,
            at_ms INTEGER NOT NULL,
            PRIMARY KEY (sighting_id, identity_id)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS faces_verdicts_by_identity ON faces_verdicts (identity_id);
        CREATE TABLE IF NOT EXISTS faces_identity_deletions (
            identity_id TEXT PRIMARY KEY,
            started_ms INTEGER NOT NULL,
            step TEXT NOT NULL,
            done_ms INTEGER) WITHOUT ROWID;
        """,

        // 26: One urgency scale: the filter carries the urgency, and each subscription only a nudge of it, -1, 0 or +1 (±2 kept
        // by UrgencyMigration where a level differed by two). Null: a subscription from before, which goes at its own level until the
        // migration sets its nudge, so no one's delivery changes on the day it runs.
        """
        ALTER TABLE subscriptions ADD COLUMN nudge INTEGER CHECK (nudge IS NULL OR nudge BETWEEN -2 AND 2);
        -- 1: the nudge is the one the migration kept (a level from before), so a quieter one under a critical filter still goes as it went;
        -- 0: the user's own (a quieter nudge keeps the critical guarantee).
        ALTER TABLE subscriptions ADD COLUMN nudge_kept INTEGER NOT NULL DEFAULT 0 CHECK (nudge_kept IN (0, 1));
        -- An audience "everyone" gives people added later the admin's nudge of the filter's urgency; null: one from before, at its level.
        ALTER TABLE filter_audiences ADD COLUMN nudge INTEGER CHECK (nudge IS NULL OR nudge BETWEEN -2 AND 2);
        """,

        // 27: A re-index run's jobs that failed or were dropped (module off, invalid, purged with their tracks),
        // and those read with nothing found (they keep their rows), so done, gone, failed and unchanged add up to the total.
        """
        ALTER TABLE reindex_runs ADD COLUMN failed INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE reindex_runs ADD COLUMN unchanged INTEGER NOT NULL DEFAULT 0;
        """,

        // 28: One urgency scale, its words in the store: an alert rule's priority is its urgency, and urgent is critical. A new
        // column, not a rebuild: the old one's CHECK knows only normal and urgent, and dropping the table would cascade to its rows elsewhere.
        // The notes the switchover wrote on views that had an urgency list say Critical too: users read them.
        """
        ALTER TABLE alert_rules ADD COLUMN urgency TEXT NOT NULL DEFAULT 'normal' CHECK (urgency IN ('normal', 'critical'));
        UPDATE alert_rules SET urgency = CASE priority WHEN 'urgent' THEN 'critical' ELSE 'normal' END;
        ALTER TABLE alert_rules DROP COLUMN priority;
        UPDATE filters SET note = replace(replace(note,
                'Urgent limit removed: urgent events have their own lane.', 'Critical limit removed: critical events have their own lane.'),
                'Normal limit removed: urgent events have their own lane,', 'Normal limit removed: critical events have their own lane,')
            WHERE note LIKE '%limit removed: urgent events have their own lane%';
        """,

        // 29: Permissions layer 1: a user's level of each feature (cases, a module's), as "feature=level" by comma,
        // "cases=manage,plates=view". Empty for everyone: a feature not named follows the user's preset (FeatureRules.DefaultFor), which is
        // the migration itself, so no row is rewritten. A case's creator is its owner_id already (null once they are deleted: admins only).
        """
        ALTER TABLE users ADD COLUMN features TEXT NOT NULL DEFAULT '';
        """,

        // 30: Zones are places, masks hide. The kinds named by what they do: an alert zone is a zone, an exclusion zone an
        // object mask (no labels: every label), a motion mask as it was. A rebuild, as the CHECK names the kinds; nothing refers to zones,
        // and the copy keeps the order (rowid). An alert zone's labels and schedule stay in their columns for day one (DayOneRules) on a
        // box that has not run it; they are never answered. The hard limits (16 zones and masks a camera, 3 to 24 points each) are
        // triggers, so that a zone of 25 to 32 points from before is still read: ZonePointsMigration simplifies it to 24 at the next start.
        """
        CREATE TABLE zones_places (
            id TEXT PRIMARY KEY,
            camera_id TEXT NOT NULL,
            name TEXT NOT NULL,
            kind TEXT NOT NULL CHECK (kind IN ('zone', 'object_mask', 'motion_mask')),
            points TEXT NOT NULL,          -- JSON [[x,y],…], fractions 0..1
            labels TEXT NOT NULL DEFAULT '[]',
            schedule TEXT,                 -- an alert zone's from before alert rules, for day one only
            min_box_height REAL,
            color TEXT NOT NULL,
            updated_ms INTEGER NOT NULL,
            UNIQUE (camera_id, name)
        );
        INSERT INTO zones_places (id, camera_id, name, kind, points, labels, schedule, min_box_height, color, updated_ms)
            SELECT id, camera_id, name, CASE kind WHEN 'alert' THEN 'zone' WHEN 'exclude' THEN 'object_mask' ELSE kind END,
                   points, labels, schedule, min_box_height, color, updated_ms
            FROM zones ORDER BY rowid;
        DROP TABLE zones;
        ALTER TABLE zones_places RENAME TO zones;
        CREATE INDEX zones_by_camera ON zones (camera_id);
        CREATE TRIGGER zones_limits_insert BEFORE INSERT ON zones
        BEGIN
            SELECT RAISE(ABORT, 'A zone or mask has 3 to 24 points.')
                WHERE NOT json_valid(NEW.points) OR json_type(NEW.points) <> 'array' OR json_array_length(NEW.points) NOT BETWEEN 3 AND 24;
            SELECT RAISE(ABORT, 'A camera has at most 16 zones and masks together.')
                WHERE (SELECT count(*) FROM zones WHERE camera_id = NEW.camera_id) >= 16;
        END;
        CREATE TRIGGER zones_limits_update BEFORE UPDATE OF points ON zones
        BEGIN
            SELECT RAISE(ABORT, 'A zone or mask has 3 to 24 points.')
                WHERE NOT json_valid(NEW.points) OR json_type(NEW.points) <> 'array' OR json_array_length(NEW.points) NOT BETWEEN 3 AND 24;
        END;
        """,

        // 31: The privacy mask, the fourth kind: blacked out wherever the picture is shown. A rebuild again, as the CHECK
        // names the kinds; the copy keeps the order (rowid), and the index and the limit triggers, which go with the old table, are made anew.
        """
        CREATE TABLE zones_privacy (
            id TEXT PRIMARY KEY,
            camera_id TEXT NOT NULL,
            name TEXT NOT NULL,
            kind TEXT NOT NULL CHECK (kind IN ('zone', 'object_mask', 'motion_mask', 'privacy_mask')),
            points TEXT NOT NULL,          -- JSON [[x,y],…], fractions 0..1
            labels TEXT NOT NULL DEFAULT '[]',
            schedule TEXT,                 -- an alert zone's from before alert rules, for day one only
            min_box_height REAL,
            color TEXT NOT NULL,
            updated_ms INTEGER NOT NULL,
            UNIQUE (camera_id, name)
        );
        INSERT INTO zones_privacy (id, camera_id, name, kind, points, labels, schedule, min_box_height, color, updated_ms)
            SELECT id, camera_id, name, kind, points, labels, schedule, min_box_height, color, updated_ms FROM zones ORDER BY rowid;
        DROP TABLE zones;
        ALTER TABLE zones_privacy RENAME TO zones;
        CREATE INDEX zones_by_camera ON zones (camera_id);
        CREATE TRIGGER zones_limits_insert BEFORE INSERT ON zones
        BEGIN
            SELECT RAISE(ABORT, 'A zone or mask has 3 to 24 points.')
                WHERE NOT json_valid(NEW.points) OR json_type(NEW.points) <> 'array' OR json_array_length(NEW.points) NOT BETWEEN 3 AND 24;
            SELECT RAISE(ABORT, 'A camera has at most 16 zones and masks together.')
                WHERE (SELECT count(*) FROM zones WHERE camera_id = NEW.camera_id) >= 16;
        END;
        CREATE TRIGGER zones_limits_update BEFORE UPDATE OF points ON zones
        BEGIN
            SELECT RAISE(ABORT, 'A zone or mask has 3 to 24 points.')
                WHERE NOT json_valid(NEW.points) OR json_type(NEW.points) <> 'array' OR json_array_length(NEW.points) NOT BETWEEN 3 AND 24;
        END;
        """,

        // 32: A case clip keeps the event it was added from, so the case player can open that event (its details and Find similar). Null for a
        // clip of a time range, and for every clip added before.
        """
        ALTER TABLE case_clips ADD COLUMN event_id TEXT;
        """,

        // 33: Home and Away (2026-11-23). The one row of the mode state: the weekly schedule (JSON, 168 mode ids, or null for none) and
        // the manual switch with who made it, and the active mode as last worked out (to log a change that fell while the server was
        // stopped). No row is the first run: no schedule and no switch, so Home all week. And each mode's layer of
        // settings; version 1 writes only the box-wide one (camera_id NULL).
        """
        CREATE TABLE mode_state (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            schedule TEXT,
            manual_mode TEXT,
            manual_set_at TEXT,
            manual_hold TEXT CHECK (manual_hold IN ('schedule', 'indefinite')),
            manual_by_kind TEXT CHECK (manual_by_kind IN ('user', 'token')),
            manual_by_id TEXT,
            manual_by_name TEXT,
            last_mode TEXT,
            last_reason TEXT,
            last_until TEXT
        );
        CREATE TABLE mode_layers (
            mode_id TEXT NOT NULL,
            camera_id TEXT NULL,
            layer TEXT NOT NULL
        );
        CREATE UNIQUE INDEX mode_layers_key ON mode_layers (mode_id, ifnull(camera_id, ''));
        """,

        // 34: mode tokens, for any outside automation: a named secret that may only read and switch the mode. Only the secret's
        // SHA-256 is kept (lower-case hex); the secret itself is shown once, when the token is made. created_by is the admin's user id,
        // created_by_name their name then. A revoked token (by an admin, or with the admin who made it) keeps its row, for the audit.
        """
        CREATE TABLE mode_tokens (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            hash TEXT NOT NULL UNIQUE,
            created_by TEXT NOT NULL,
            created_by_name TEXT NOT NULL,
            created TEXT NOT NULL,
            last_used TEXT,
            revoked TEXT
        );
        """,

        // 35: Each match threshold an admin accepted from reviewed matches, the threshold before it and what it was
        // proposed from. Any row makes the threshold calibrated, so a name may be called high. The faces module's own table (its data delete
        // takes it, and the threshold is uncalibrated again).
        """
        CREATE TABLE faces_calibrations (
            id INTEGER PRIMARY KEY,
            threshold REAL NOT NULL,
            previous REAL NOT NULL,
            reviewed INTEGER NOT NULL,
            wrong INTEGER NOT NULL,
            user_id TEXT NOT NULL,
            at_ms INTEGER NOT NULL);
        """,

        // 36: Faces access (PR 463): the camera a gallery sample's face was seen on, so its picture is shown only
        // to a viewer of that camera after retention took its track. Null for an uploaded photo and for every sample from before: such a
        // picture is shown only to a user who sees every camera (FaceReaders).
        """
        ALTER TABLE faces_samples ADD COLUMN camera_id TEXT;
        """,

        // 37: Plates precision, stage 1: the static places a module learns per camera (the camera's clock read as a plate), in fractions of
        // the main picture. first_ms and last_ms are the earliest and latest moments it was seen (a sighting, a hit or a fitted read),
        // learned_ms when it was learned (null while a candidate), blocked_ms when a read fitting a format last landed on it (it is then never
        // learned). A sighting is one track's read on it, one per track, with the vehicle's box then (vx1..vy2, null when its path did not
        // say): a place is learned only from vehicles in varied positions. Learned places have an index of their own, as each job reads
        // them. Only new tables: nothing stored before is touched. Both go with their module (the module column) and the sightings with
        // their place.
        """
        CREATE TABLE tier2_static_places (
            id TEXT PRIMARY KEY,
            module TEXT NOT NULL,
            camera_id TEXT NOT NULL,
            x REAL NOT NULL,
            y REAL NOT NULL,
            width REAL NOT NULL,
            height REAL NOT NULL,
            first_ms INTEGER NOT NULL,
            last_ms INTEGER NOT NULL,
            learned_ms INTEGER,
            blocked_ms INTEGER
        ) WITHOUT ROWID;
        CREATE INDEX tier2_static_places_by_camera ON tier2_static_places (module, camera_id);
        CREATE INDEX tier2_static_places_learned ON tier2_static_places (module, camera_id) WHERE learned_ms IS NOT NULL AND blocked_ms IS NULL;
        CREATE TABLE tier2_static_sightings (
            place_id TEXT NOT NULL REFERENCES tier2_static_places (id) ON DELETE CASCADE,
            module TEXT NOT NULL,
            object_id TEXT NOT NULL,
            at_ms INTEGER NOT NULL,
            vx1 REAL,
            vy1 REAL,
            vx2 REAL,
            vy2 REAL,
            PRIMARY KEY (place_id, object_id)
        ) WITHOUT ROWID;
        """,

        // 38: Preferences: what follows one person from browser to browser, one row per user, none until they save one.
        // The theme (system, light or dark; null: never saved, so the first browser's own choice is moved here once) and the language
        // (null: the browser's). Only the user's own row is read or written (PreferencesApi); it goes with the user.
        """
        CREATE TABLE user_preferences (
            user_id TEXT PRIMARY KEY REFERENCES users (id) ON DELETE CASCADE,
            theme TEXT CHECK (theme IN ('system', 'light', 'dark')),
            language TEXT,
            updated_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        """,

        // 39: The video codec a user set by hand on a stream, null for none: the wanted codecs of the settings leave that stream alone.
        """
        ALTER TABLE cameras ADD COLUMN main_video_by_hand TEXT;
        ALTER TABLE cameras ADD COLUMN sub_video_by_hand TEXT;
        """,

        // 40: The module a filter is of: the filter made with a module's list. Null for a person's filter and for Bullseye's own. A list
        // names its filter, so the ones there already are told from the lists; one that names a filter that is gone, a private one or a
        // built-in one says nothing. Names are unique among people's public filters and within each module, so a list never has to give
        // way to a person's filter of the same name; a name that gave way before stays as it is. Columns are added, never a rebuild: a
        // dropped table would take the places, the subscriptions and the rules with it.
        """
        ALTER TABLE filters ADD COLUMN module TEXT CHECK (module IS NULL OR (visibility = 'public' AND built_in IS NULL));
        UPDATE filters SET module = (SELECT lists.module FROM lists WHERE lists.rule_id = filters.id ORDER BY lists.id LIMIT 1)
            WHERE visibility = 'public' AND built_in IS NULL AND id IN (SELECT rule_id FROM lists WHERE rule_id IS NOT NULL);
        DROP INDEX filters_public_by_name;
        CREATE UNIQUE INDEX filters_public_by_name ON filters (lower(name)) WHERE owner_user_id IS NULL AND built_in IS NULL AND module IS NULL;
        CREATE UNIQUE INDEX filters_module_by_name ON filters (module, lower(name)) WHERE module IS NOT NULL;
        """,

        // 41: Access tokens take the place of mode tokens: what a token may do (rights, the bits of TokenRights), on which cameras (a JSON
        // array of ids; null is all cameras, later ones too; an empty array is none) and until when (null: until revoked). The hash is what
        // it was, lower-case hex of SHA-256 over the whole key, so each mode token goes on working with the secret it has, with the two
        // rights it had: 24 is see the mode and switch it. replaced_by is the id of the token made to take this one's place. The rows are
        // counted before the old table goes: automations hang on them, and a move that lost one is undone whole.
        """
        CREATE TABLE access_tokens (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            hash TEXT NOT NULL UNIQUE,
            rights INTEGER NOT NULL,
            cameras TEXT,
            created_by TEXT NOT NULL,
            created_by_name TEXT NOT NULL,
            created TEXT NOT NULL,
            expires TEXT,
            last_used TEXT,
            revoked TEXT,
            replaced_by TEXT
        );
        INSERT INTO access_tokens (id, name, hash, rights, cameras, created_by, created_by_name, created, expires, last_used, revoked)
            SELECT id, name, hash, 24, NULL, created_by, created_by_name, created, NULL, last_used, revoked FROM mode_tokens;
        CREATE TEMP TABLE moved (same INTEGER CHECK (same = 1));
        INSERT INTO moved SELECT (SELECT COUNT(*) FROM mode_tokens) = (SELECT COUNT(*) FROM access_tokens);
        DROP TABLE moved;
        DROP TABLE mode_tokens;
        """,

        // 42: The modules people add. The number is drawn at random (AddedModuleStore) and never counted: a module's events and filters name it,
        // and the events are in another database, so a count would begin again with this one put back alone. At most 2^53 - 1, the largest a
        // browser reads exactly. Its manifests are in the form it sends them in. rights and cameras are as in access_tokens (cameras null: all, later
        // ones too; an empty array: none). One key each, lower-case hex of SHA-256 over the whole key, and none once the module is being removed;
        // who made it is not a reference, as the module outlives them.
        // And a module can switch the mode: its table takes one as who did, which a CHECK can learn only in a new table.
        """
        CREATE TABLE added_modules (
            number INTEGER PRIMARY KEY CHECK (number BETWEEN 1 AND 9007199254740991),
            manifest TEXT,
            asked TEXT,
            revision INTEGER NOT NULL DEFAULT 0 CHECK (revision BETWEEN 0 AND 2147483647),
            refused_revision INTEGER CHECK (refused_revision BETWEEN 0 AND 2147483647),
            old_kinds TEXT NOT NULL DEFAULT '{}',
            rights INTEGER NOT NULL DEFAULT 0 CHECK (rights BETWEEN 0 AND 2147483647),
            cameras TEXT,
            allowed INTEGER NOT NULL DEFAULT 0 CHECK (allowed IN (0, 1)),
            switched_on INTEGER NOT NULL DEFAULT 1 CHECK (switched_on IN (0, 1)),
            ordinal INTEGER CHECK (ordinal BETWEEN 1 AND 2147483647),
            key_hash TEXT UNIQUE,
            key_maker_id TEXT NOT NULL,
            key_maker_name TEXT NOT NULL,
            key_made_ms INTEGER NOT NULL CHECK (typeof(key_made_ms) = 'integer'),
            key_first_used_ms INTEGER CHECK (typeof(key_first_used_ms) IN ('integer', 'null')),
            key_ended TEXT,
            created_ms INTEGER NOT NULL CHECK (typeof(created_ms) = 'integer'),
            created_by_name TEXT NOT NULL,
            last_seen_ms INTEGER CHECK (typeof(last_seen_ms) IN ('integer', 'null')),
            counted_day TEXT,
            counted_events INTEGER NOT NULL DEFAULT 0 CHECK (counted_events BETWEEN 0 AND 2147483647),
            stage TEXT NOT NULL DEFAULT 'live' CHECK (stage IN ('live', 'removing', 'remains'))
        );
        CREATE TABLE mode_state_42 (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            schedule TEXT,
            manual_mode TEXT,
            manual_set_at TEXT,
            manual_hold TEXT CHECK (manual_hold IN ('schedule', 'indefinite')),
            manual_by_kind TEXT CHECK (manual_by_kind IN ('user', 'token', 'module')),
            manual_by_id TEXT,
            manual_by_name TEXT,
            last_mode TEXT,
            last_reason TEXT,
            last_until TEXT
        );
        INSERT INTO mode_state_42 (id, schedule, manual_mode, manual_set_at, manual_hold, manual_by_kind, manual_by_id, manual_by_name, last_mode, last_reason, last_until)
            SELECT id, schedule, manual_mode, manual_set_at, manual_hold, manual_by_kind, manual_by_id, manual_by_name, last_mode, last_reason, last_until FROM mode_state;
        DROP TABLE mode_state;
        ALTER TABLE mode_state_42 RENAME TO mode_state;
        """,
    ];

    /// <exception cref="InvalidDataException">The stored version is not a whole number of zero or more.</exception>
    public long ConfigVersion
    {
        get
        {
            using SqliteConnection connection = Connect();
            return ReadConfigVersion(connection, null, _path);
        }
    }

    /// <exception cref="InvalidDataException">
    /// The file is a database of a newer release, or not a database this release can read, or its
    /// schema version or configuration version is not a number. It is left as it is.
    /// </exception>
    /// <exception cref="IOException">The database is already open, here or in another process.</exception>
    public static ControlDatabase Open(string path) => Open(path, Migrations);

    /// <summary>Opens with the given migrations as the whole history, so that tests can have a version after the last real one.</summary>
    internal static ControlDatabase Open(string path, IReadOnlyList<string> migrations)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(migrations);
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        int latest = migrations.Count;
        FileStream held = TakeLock(full);
        ControlDatabase? database = null;
        try
        {
            if (File.Exists(full) && new FileInfo(full).Length > 0)
            {
                // What is there is looked at through a connection that cannot write, before anything else touches it.
                RefuseNewer(full, LookAtVersions(full), latest);
            }
            else
            {
                // An empty file is a new database to SQLite; making it here is what gives it its mode.
                CreateOwnerOnly(full).Dispose();
            }

            database = new ControlDatabase(full, held);
            using SqliteConnection connection = database.Connect();

            // The journal mode is kept in the file; asking again for the mode it has changes nothing.
            if (ReadText(connection, "PRAGMA journal_mode = WAL;") is not "wal")
            {
                throw new IOException($"The database {full} could not be put into write-ahead-log mode. Keep the data directory on a local disk.");
            }

            int found = ReadSchemaVersion(connection, null, full);
            RefuseNewer(full, found, latest);
            if (found < latest)
            {
                if (found > 0)
                {
                    Backup(connection, full, found);
                }

                Migrate(connection, full, found, migrations);
            }

            // Written at the first start, so that the box has its id before anything makes a row with it. A test database
            // that stops at an earlier schema has no table for it.
            if (migrations.Count >= SchemaVersion)
            {
                _ = database.SiteId();
            }

            return database;
        }
        catch
        {
            if (database is null)
            {
                held.Dispose();
            }
            else
            {
                database.Dispose();
            }

            throw;
        }
    }

    /// <summary>
    /// A new open connection, for the caller to dispose. Connections are pooled, so one per operation
    /// is cheap. Begin a transaction that writes with <c>BeginTransaction()</c> or
    /// <c>BeginTransaction(deferred: false)</c>, never deferred: it then waits for another writer
    /// at its start, where waiting works, and not at its first write, where it does not.
    /// </summary>
    public SqliteConnection Connect()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();

            // Not kept in the file: every connection has to be told.
            Execute(connection, null, "PRAGMA synchronous = FULL;");

            // A deleted row's bytes are overwritten with zeros, so a deleted person's gallery vector is not left in a free page.
            Execute(connection, null, "PRAGMA secure_delete = ON;");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Makes one change: <paramref name="change"/> runs inside a transaction that is committed when
    /// it returns and undone when it throws. One change runs at a time in this process.
    /// </summary>
    public T Write<T>(Func<SqliteConnection, SqliteTransaction, T> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_writing)
        {
            using SqliteConnection connection = Connect();
            using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
            T result = change(connection, transaction);
            transaction.Commit();
            return result;
        }
    }

    /// <summary>
    /// The id of this box: 16 random bytes in hex, made the first time it is asked for and never changed after.
    /// Rows from many boxes can later meet in one place under (site id, id). The first start asks for it at once, so it is
    /// written then. Two callers at once get the same id: the insert ignores a second one and the value is read back.
    /// </summary>
    public string SiteId() => _siteId ??= Write((connection, transaction) =>
    {
        using (SqliteCommand insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = "INSERT OR IGNORE INTO system_identity (key, value) VALUES ($key, $value);";
            insert.Parameters.AddWithValue("$key", SiteIdKey);
            insert.Parameters.AddWithValue("$value", Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)));
            insert.ExecuteNonQuery();
        }

        using SqliteCommand read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT value FROM system_identity WHERE key = $key;";
        read.Parameters.AddWithValue("$key", SiteIdKey);
        return (string)read.ExecuteScalar()!;
    });

    /// <summary>Takes the next configuration version inside the caller's transaction.</summary>
    /// <exception cref="InvalidDataException">
    /// The stored version is not a whole number of zero or more, or is the last there is. Nothing is written.
    /// </exception>
    public long NextConfigVersion(SqliteConnection connection, SqliteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        long current = ReadConfigVersion(connection, transaction, _path);
        if (current == long.MaxValue)
        {
            throw new InvalidDataException($"The database {_path} has used up its configuration versions: the last one is taken. Nothing was changed.");
        }

        long next = checked(current + 1);
        WriteNumber(connection, transaction, ConfigVersionKey, next);
        return next;
    }

    /// <summary>
    /// Raises the configuration version to <paramref name="floor"/> when it is below it, in one
    /// transaction; a version that is there already or higher stays. For the one who learns that the
    /// media core has applied a version this database does not know of (a database restored from a
    /// backup): the next change must get a number above that one.
    /// </summary>
    /// <returns>The configuration version afterwards: the larger of the two.</returns>
    /// <exception cref="InvalidDataException">The stored version is not a whole number of zero or more.</exception>
    public long EnsureConfigVersionAtLeast(long floor)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(floor);
        return Write((connection, transaction) =>
        {
            long current = ReadConfigVersion(connection, transaction, _path);
            if (current >= floor)
            {
                return current;
            }

            WriteNumber(connection, transaction, ConfigVersionKey, floor);
            return floor;
        });
    }

    /// <summary>
    /// The replacement of what the media core runs that waits for an admin's confirmation, or null.
    /// Kept in the <c>meta</c> table (no schema change), so a restart of the control plane holds it
    /// still. A value that cannot be read is taken for a hold of everything: holding is the safe side.
    /// </summary>
    public StoredReplacementHold? ReplacementHold()
    {
        using SqliteConnection connection = Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", ReplacementHoldKey);
        if (command.ExecuteScalar() is not string text)
        {
            return null;
        }

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<StoredReplacementHold>(text) ?? new StoredReplacementHold(long.MaxValue, [], true, 0);
        }
        catch (System.Text.Json.JsonException)
        {
            return new StoredReplacementHold(long.MaxValue, [], true, 0);
        }
    }

    /// <summary>Records a held replacement, replacing one that was there.</summary>
    public void SetReplacementHold(StoredReplacementHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);
        string text = System.Text.Json.JsonSerializer.Serialize(hold);
        Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
            command.Parameters.AddWithValue("$key", ReplacementHoldKey);
            command.Parameters.AddWithValue("$value", text);
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>Forgets a held replacement.</summary>
    /// <returns>False when none was held.</returns>
    public bool ClearReplacementHold() => Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", ReplacementHoldKey);
        return command.ExecuteNonQuery() > 0;
    });

    /// <summary>
    /// The highest number of a change of an event this database was told of (<see cref="RaiseEventJournalMark"/>); zero before the first.
    /// Kept here because a copy of the logs database, put back, brings its own old numbers with it.
    /// </summary>
    /// <exception cref="InvalidDataException">The stored mark is not a whole number of zero or more.</exception>
    public long EventJournalMark()
    {
        using SqliteConnection connection = Connect();
        return ReadNumber(connection, null, EventJournalMarkKey, EventJournalMarkName, _path) ?? 0;
    }

    /// <summary>Writes the mark over one that is no number and so cannot be raised.</summary>
    public void WriteEventJournalMarkAfresh(long seen)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seen);
        Write((connection, transaction) =>
        {
            WriteNumber(connection, transaction, EventJournalMarkKey, seen);
            return 0;
        });
    }

    /// <summary>Raises the mark to <paramref name="seen"/>; one that is there already or higher stays.</summary>
    /// <exception cref="InvalidDataException">The stored mark is not a whole number of zero or more.</exception>
    public void RaiseEventJournalMark(long seen)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seen);
        Write((connection, transaction) =>
        {
            if (seen > (ReadNumber(connection, transaction, EventJournalMarkKey, EventJournalMarkName, _path) ?? 0))
            {
                WriteNumber(connection, transaction, EventJournalMarkKey, seen);
            }

            return 0;
        });
    }

    /// <summary>
    /// Closes this database's idle connections and lets go of its lock. Other databases in the
    /// process are not touched. A connection still out is closed when its holder disposes it.
    /// </summary>
    public void Dispose()
    {
        using (var connection = new SqliteConnection(_connectionString))
        {
            SqliteConnection.ClearPool(connection);
        }

        _held.Dispose();
    }

    private static void RefuseNewer(string full, int found, int latest)
    {
        if (found > latest)
        {
            throw new InvalidDataException(
                $"The database {full} has schema version {found}; this release knows version {latest}. It was written by a newer release and is left as it is.");
        }
    }

    /// <summary>
    /// Opens the lock file so that no one else can. It is not waited for: a database that is open
    /// stays open for as long as its process runs.
    /// </summary>
    private static FileStream TakeLock(string full)
    {
        string lockPath = full + ".lock";
        try
        {
            return OpenOwnerOnly(lockPath, FileMode.OpenOrCreate);
        }
        catch (IOException error)
        {
            throw new IOException(
                $"The database {full} is already open, or its lock file {lockPath} cannot be opened: {error.Message} Run one control plane on a data directory.",
                error);
        }
    }

    private static FileStream CreateOwnerOnly(string path) => OpenOwnerOnly(path, FileMode.Create);

    private static FileStream OpenOwnerOnly(string path, FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerOnly;
        }

        return new FileStream(path, options);
    }

    /// <summary>
    /// The schema version of the file, read without the means to change it; the configuration
    /// version is checked on the way.
    /// <para>
    /// A database that was closed properly has no log beside it, and is then read as a file that
    /// cannot change (<c>immutable</c>), which makes no file beside it either. When a log or a
    /// journal is there, a process died with the database open; the look then goes the ordinary
    /// read-only way, which reads the log and may leave the log's index file (<c>-shm</c>) behind.
    /// </para>
    /// </summary>
    private static int LookAtVersions(string full)
    {
        bool leftOpen = HasContent(full + "-wal") || HasContent(full + "-journal");
        var look = new SqliteConnectionStringBuilder
        {
            DataSource = leftOpen ? full : new Uri(full).AbsoluteUri + "?immutable=1",
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        try
        {
            using var connection = new SqliteConnection(look.ToString());
            connection.Open();
            int version = ReadSchemaVersion(connection, null, full);
            if (version > 0)
            {
                ReadConfigVersion(connection, null, full);
            }

            return version;
        }
        catch (SqliteException error) when (error.SqliteErrorCode is SqliteNotADatabase or SqliteCorrupt)
        {
            throw new InvalidDataException(
                $"The file {full} is not a database this release can read (SQLite error {error.SqliteErrorCode}). It is left as it is; restore it from a backup, or move it away to start with an empty database.",
                error);
        }
    }

    private static bool HasContent(string path) => File.Exists(path) && new FileInfo(path).Length > 0;

    /// <summary>Zero for a database that has no version yet: a new one.</summary>
    private static int ReadSchemaVersion(SqliteConnection connection, SqliteTransaction? transaction, string full)
    {
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'meta';";
            if (command.ExecuteScalar() is null)
            {
                return 0;
            }
        }

        // A version that cannot be read must not be taken for "none": that would run every migration again.
        long version = ReadNumber(connection, transaction, SchemaVersionKey, "schema version", full) ?? 0;
        return version <= int.MaxValue
            ? (int)version
            : throw new InvalidDataException($"The database {full} has a schema version that no release has. It is left as it is.");
    }

    /// <summary>Zero for a database in which nothing has changed yet.</summary>
    private static long ReadConfigVersion(SqliteConnection connection, SqliteTransaction? transaction, string full) =>
        ReadNumber(connection, transaction, ConfigVersionKey, "configuration version", full) ?? 0;

    /// <summary>
    /// A whole copy of the database as it is now, under the old version's name. SQLite writes the
    /// copy itself (<c>VACUUM INTO</c>), so it holds every commit whether or not the log has been
    /// folded into the main file, which a copy of the file alone would not. It is written under
    /// another name, flushed, and moved into place, so a file of the backup's name is always whole.
    /// </summary>
    private static void Backup(SqliteConnection connection, string full, int found)
    {
        string backup = string.Create(CultureInfo.InvariantCulture, $"{full}.v{found}.bak");
        string temporary = backup + ".tmp";

        // SQLite fills an empty file that is there, and one made here has the mode given here.
        CreateOwnerOnly(temporary).Dispose();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "VACUUM INTO $path;";
            command.Parameters.AddWithValue("$path", temporary);
            command.ExecuteNonQuery();
        }

        using (var stream = new FileStream(temporary, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            stream.Flush(flushToDisk: true);
        }

        // A copy left by an earlier try at this migration is older than this one.
        File.Move(temporary, backup, overwrite: true);
    }

    private static void Migrate(SqliteConnection connection, string full, int found, IReadOnlyList<string> migrations)
    {
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        Execute(connection, transaction, "CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;");
        if (ReadSchemaVersion(connection, transaction, full) != found)
        {
            throw new IOException($"The database {full} was changed by another process while it was being opened. Run one control plane on a data directory.");
        }

        for (int version = found; version < migrations.Count; version++)
        {
            Execute(connection, transaction, migrations[version]);
        }

        WriteNumber(connection, transaction, SchemaVersionKey, migrations.Count);
        transaction.Commit();
    }

    /// <summary>Null when the key is not there.</summary>
    /// <exception cref="InvalidDataException">The key is there and its value is not a whole number of zero or more.</exception>
    private static long? ReadNumber(SqliteConnection connection, SqliteTransaction? transaction, string key, string what, string full)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() switch
        {
            null => null,

            // Digits only: no sign, no point, no spaces, and nothing larger than a long.
            string text when long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) => value,
            _ => throw new InvalidDataException(
                $"The database {full} has a {what} that is not a whole number of zero or more. It is left as it is; restore it from a backup."),
        };
    }

    private static void WriteNumber(SqliteConnection connection, SqliteTransaction transaction, string key, long value)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value.ToString(CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    private static string? ReadText(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() as string;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

/// <summary>
/// A replacement of what the media core runs, held until an admin confirms it.
/// </summary>
/// <param name="Runs">The media core's version when it was first held.</param>
/// <param name="WouldStop">The cameras it runs that the database did not list then.</param>
/// <param name="AnotherControlPlane">Held because another control plane pushes to the same media core.</param>
/// <param name="SinceUnixMs">When it was first held.</param>
public sealed record StoredReplacementHold(long Runs, IReadOnlyList<string> WouldStop, bool AnotherControlPlane, long SinceUnixMs);
