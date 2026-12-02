using System.Globalization;
using Bullseye.Control.Host.Hosting;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The second database, <c>logs.sqlite</c>, beside <c>control.sqlite</c>: the event log and the audit
/// log. They go to a file of their own so that their writes never wait for the control database's
/// disk flush. It follows <see cref="ControlDatabase"/>'s pattern: a lock file held for as long as it
/// is open, a <c>meta</c> table with <c>schema_version</c>, one list of migrations, and one writer at a
/// time. It differs in three ways:
/// <list type="bullet">
/// <item>It runs at <c>synchronous = NORMAL</c>: a power cut may take back the last commits, never
/// damage the file. A log is not worth the wait.</item>
/// <item>A file that will not open as a database, or one written by a newer release, is not refused:
/// it is renamed to <c>logs.sqlite.unusable-&lt;unix ms&gt;</c> and a new one is made, with an Error line
/// in the log. The logs are not worth refusing to start over, and nothing is deleted.</item>
/// <item>Only the logs are in it: nothing the box needs to run.</item>
/// </list>
/// </summary>
public sealed class LogDatabase : IDisposable
{
    public const string FileName = "logs.sqlite";

    private const string SchemaVersionKey = "schema_version";
    private const int SqliteCorrupt = 11;
    private const int SqliteNotADatabase = 26;
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string _path;
    private readonly string _connectionString;
    private readonly FileStream _held;
    private readonly Lock _writing = new();

    private LogDatabase(string path, FileStream held)
    {
        _path = path;
        _held = held;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
    }

    /// <summary>
    /// One entry per schema version, applied in order. Never edit an entry that has shipped; add one.
    /// This list has one owner: the audit table is made here by the event log's task, and used by the audit's.
    /// </summary>
    internal static IReadOnlyList<string> Migrations { get; } =
    [
        """
        CREATE TABLE events (
            id TEXT PRIMARY KEY,
            source TEXT NOT NULL,
            kind TEXT NOT NULL,
            camera_id TEXT,
            severity TEXT NOT NULL,
            start_ms INTEGER NOT NULL,
            end_ms INTEGER,
            message TEXT NOT NULL,
            data TEXT NOT NULL DEFAULT '{}',
            updated_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX events_open ON events (source, kind, camera_id) WHERE end_ms IS NULL;
        CREATE INDEX events_by_camera ON events (camera_id, id);
        CREATE TABLE audit (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            at_ms INTEGER NOT NULL,
            actor_kind TEXT NOT NULL,
            actor_id TEXT,
            actor_name TEXT,
            action TEXT NOT NULL,
            outcome TEXT NOT NULL,
            camera_id TEXT,
            target TEXT,
            description TEXT NOT NULL,
            count INTEGER NOT NULL DEFAULT 1,
            source_address TEXT
        );
        CREATE INDEX audit_by_time ON audit (at_ms);
        CREATE INDEX audit_by_action ON audit (action, at_ms);
        """,
        """
        CREATE INDEX audit_by_actor ON audit (actor_name COLLATE NOCASE);
        CREATE INDEX audit_by_actor_id ON audit (actor_id);
        """,

        // Camera events (Task 35): the list of kinds reads these three columns of every row, and only these.
        """
        CREATE INDEX events_kinds ON events (source, kind, camera_id);
        """,

        // Search (Phase 1c, Task 2): the two indexes a search lane reads through, and the tables of a project decision (D18, D19).
        // Task 14 fills objects and review_items; object_links is made empty and first filled in 1d.
        // Times are unix milliseconds, as in events. Object and review-item ids are global ids (GlobalIds), so they begin with the start time like event ids.
        // box_path and ground_point_path stay empty in 1c; their format is fixed in 1d. zones_entered is a JSON array of zone ids.
        // object_links keeps object_id_a < object_id_b (ordinal), so a pair has one row. end_reason is 'event' when the event ended,
        // 'idle' when the idle rule ended the object (D19) and null while it is open. No foreign keys: objects go with their events,
        // in the events purge's own transaction (Task 14).
        """
        CREATE INDEX events_by_type ON events (source, kind, id);
        CREATE INDEX events_by_camera_type ON events (camera_id, source, kind, id);

        -- The 1c tables of "Data model for search" (D18, D19). Task 14 fills objects and review_items.
        CREATE TABLE review_items (
            id TEXT PRIMARY KEY,
            camera_id TEXT NOT NULL,
            start_ms INTEGER NOT NULL,
            end_ms INTEGER,
            severity TEXT NOT NULL CHECK (severity IN ('alert', 'detection')),
            updated_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX review_items_by_camera ON review_items (camera_id, start_ms);
        CREATE TABLE objects (
            id TEXT PRIMARY KEY,
            camera_id TEXT NOT NULL,
            source TEXT NOT NULL,
            label TEXT NOT NULL,
            sub_label TEXT,
            start_ms INTEGER NOT NULL,
            end_ms INTEGER,
            end_reason TEXT CHECK (end_reason IN ('event', 'idle')),
            best_frame_at_ms INTEGER,
            best_frame_ref TEXT,
            box_path BLOB,
            ground_point_path BLOB,
            zones_entered TEXT NOT NULL DEFAULT '[]',
            max_score REAL,
            track_id TEXT,
            stream TEXT,
            model TEXT,
            model_version TEXT,
            event_id TEXT,
            review_item_id TEXT,
            updated_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX objects_by_camera ON objects (camera_id, id);
        CREATE INDEX objects_by_label ON objects (source, label, id);
        CREATE INDEX objects_by_event ON objects (event_id) WHERE event_id IS NOT NULL;
        CREATE INDEX objects_by_review_item ON objects (review_item_id) WHERE review_item_id IS NOT NULL;
        CREATE INDEX objects_open ON objects (camera_id, updated_ms) WHERE end_ms IS NULL;
        CREATE TABLE object_links (
            object_id_a TEXT NOT NULL,
            object_id_b TEXT NOT NULL,
            reason TEXT NOT NULL,
            score REAL,
            created_ms INTEGER NOT NULL,
            PRIMARY KEY (object_id_a, object_id_b)
        ) WITHOUT ROWID;
        CREATE INDEX object_links_by_b ON object_links (object_id_b);
        """,

        // The event types a camera sent that made no event, their Detect being off (SeenKindStore): the Event types tree lists them.
        """
        CREATE TABLE seen_kinds (
            camera_id TEXT NOT NULL,
            source TEXT NOT NULL,
            kind TEXT NOT NULL,
            last_seen_ms INTEGER NOT NULL,
            PRIMARY KEY (camera_id, source, kind)
        ) WITHOUT ROWID;
        """,

        // Phase 1d, one entry for the whole plan (Task 13): the review marks of Task 15, the wrong detections of Tasks 15 and 17 (D29),
        // the index the detector ingest reads its open objects through, and D26's PTZ column. Review marks go with their review items
        // in the events purge; a wrong detection keeps its own copy of the objects, so it outlives them.
        """
        CREATE TABLE review_marks (
            review_item_id TEXT NOT NULL, user_id TEXT NOT NULL, reviewed_ms INTEGER NOT NULL,
            PRIMARY KEY (review_item_id, user_id)) WITHOUT ROWID;
        CREATE TABLE wrong_detections (
            id TEXT PRIMARY KEY,                  -- GlobalIds (D30)
            review_item_id TEXT NOT NULL, user_id TEXT NOT NULL, camera_id TEXT NOT NULL,
            marked_ms INTEGER NOT NULL,
            objects TEXT NOT NULL,                -- JSON: id, label, sub_label, max_score, best box, model, model_version, best_frame_at_ms
            UNIQUE (review_item_id, user_id)) WITHOUT ROWID;
        CREATE INDEX objects_open_detector ON objects (camera_id, track_id) WHERE end_ms IS NULL AND source = 'server_analytics';
        ALTER TABLE objects ADD COLUMN ptz_away INTEGER NOT NULL DEFAULT 0;   -- D26
        """,

        // Every match of an alert rule, one row per tracked object and rule (one per visit for Stays, or per camera event and
        // rule), with the rule's name and priority copied so a row reads the same after its rule is edited or deleted. Rows go with their
        // events in the events purge, through alert_matches_by_event.
        """
        CREATE TABLE alert_matches (
            id TEXT PRIMARY KEY,                 -- GlobalIds (D30)
            rule_id TEXT NOT NULL, rule_name TEXT NOT NULL, priority TEXT NOT NULL,
            camera_id TEXT NOT NULL,
            event_id TEXT NOT NULL,              -- the server_analytics event, or the camera's event
            object_id TEXT,                      -- null for a camera event
            review_item_id TEXT,
            start_ms INTEGER NOT NULL,           -- the match: entering, or the Stays moment
            end_ms INTEGER,                      -- the object's end
            trigger TEXT NOT NULL CHECK (trigger IN ('enters', 'stays', 'event', 'whole_frame', 'no_zone')),
            zones TEXT NOT NULL DEFAULT '[]',    -- zone ids that matched
            visit_ms INTEGER NOT NULL DEFAULT 0, -- Stays: the visit's in time; 0 for every other trigger
            pushed INTEGER NOT NULL DEFAULT 0,   -- some user was pushed for this row
            updated_ms INTEGER NOT NULL,
            UNIQUE (rule_id, event_id, visit_ms)) WITHOUT ROWID;
        CREATE INDEX alert_matches_by_time ON alert_matches (start_ms, id);
        CREATE INDEX alert_matches_by_camera ON alert_matches (camera_id, start_ms);
        CREATE INDEX alert_matches_by_rule ON alert_matches (rule_id, start_ms);
        CREATE INDEX alert_matches_by_event ON alert_matches (event_id);
        """,

        // A project decision, 1d Task 15d: the reviewed mark keys on the Alerts feed's row, not on the review item, and a wrong detection names the
        // row it was marked from. Both old tables were never written (no store wrote them), so they are dropped and made again empty.
        // Marks go with their rows in the events purge; a wrong detection keeps its own copy of the objects, so it outlives them (D29).
        """
        DROP TABLE review_marks;
        CREATE TABLE alert_marks (
            alert_id TEXT NOT NULL, user_id TEXT NOT NULL, reviewed_ms INTEGER NOT NULL,
            PRIMARY KEY (alert_id, user_id)) WITHOUT ROWID;
        CREATE INDEX alert_marks_by_user ON alert_marks (user_id);
        CREATE INDEX alert_matches_by_priority ON alert_matches (priority, id);  -- the feed: urgent first, then newest
        DROP TABLE wrong_detections;
        CREATE TABLE wrong_detections (
            id TEXT PRIMARY KEY,                  -- GlobalIds (D30)
            review_item_id TEXT NOT NULL, alert_id TEXT, user_id TEXT NOT NULL, camera_id TEXT NOT NULL,
            marked_ms INTEGER NOT NULL,
            objects TEXT NOT NULL,                -- JSON: id, label, sub_label, max_score, best box, model, model_version, best_frame_at_ms
            UNIQUE (review_item_id, user_id)) WITHOUT ROWID;
        CREATE INDEX wrong_detections_by_alert ON wrong_detections (alert_id) WHERE alert_id IS NOT NULL;
        """,

        // A project decision, filters rework F3 (R6): the notice log, the truth of what was sent ("Keep a log for pushes to see the truth").
        // One row per notice and channel, keyed as the delivery log is (event, phase, user, channel), with the subscription, its filter and the
        // filter's revision it matched, the level the channel sent, and the result as the delivery goes on (sending, sent, pending, failed,
        // skipped). Kept like the audit log: purged with it, by age. No foreign keys: the users and filters live in the control database.
        """
        CREATE TABLE notice_log (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            at_ms INTEGER NOT NULL,
            user_id TEXT NOT NULL,
            subscription_id TEXT NOT NULL,
            filter_id TEXT NOT NULL,
            filter_revision INTEGER NOT NULL,
            event_id TEXT NOT NULL,
            phase TEXT NOT NULL,
            trigger TEXT NOT NULL,
            channel TEXT NOT NULL,
            level TEXT NOT NULL CHECK (level IN ('normal', 'important', 'critical')),
            result TEXT NOT NULL,
            updated_ms INTEGER NOT NULL,
            UNIQUE (event_id, phase, user_id, channel));
        CREATE INDEX notice_log_by_user ON notice_log (user_id, at_ms);
        CREATE INDEX notice_log_by_time ON notice_log (at_ms);
        CREATE INDEX notice_log_by_subscription ON notice_log (subscription_id, event_id);
        """,

        // A project decision, filters rework F5b: the rules' verdict of each event (F4's precondition), written as the event arrives and kept
        // across restarts: its priority, whether it keeps footage, the filters carrying a rule that it passed, and of those the ones whose
        // urgent priority rule acted (a feed row or a notice through that filter is urgent). Add-only and sticky (once urgent or keeping,
        // always). Only an event some rule acted on has a row, so it is bounded by the event log, and its rows go with their events in the
        // events purge.
        """
        CREATE TABLE event_verdicts (
            event_id TEXT PRIMARY KEY,
            priority TEXT NOT NULL CHECK (priority IN ('normal', 'urgent')),
            keeps INTEGER NOT NULL CHECK (keeps IN (0, 1)),
            filters TEXT NOT NULL DEFAULT '[]',
            urgent TEXT NOT NULL DEFAULT '[]',
            updated_ms INTEGER NOT NULL) WITHOUT ROWID;
        """,

        // F5b review: the feed's urgent lane finds the few urgent verdicts through their own index, never by walking every alert row.
        """
        CREATE INDEX event_verdicts_urgent ON event_verdicts (event_id) WHERE urgent <> '[]';
        """,

        // Delivery settings: what the user's delivery settings did with each notice, beside its delivery's state: sent,
        // silent (an important notice in quiet hours), held (a normal one in quiet hours, not sent), paused (all paused, not critical) or
        // no_channel (no channel could carry it).
        """
        ALTER TABLE notice_log ADD COLUMN delivery TEXT NOT NULL DEFAULT 'sent' CHECK (delivery IN ('sent', 'silent', 'held', 'paused', 'no_channel'));
        """,

        // Filters rework F7 (detection.keep_weak): a weak detection's event and object, kept below the camera's threshold. Every row of before
        // is not weak. Today's screens read only weak = 0; a filter's label condition with a least confidence of its own reads both.
        """
        ALTER TABLE events ADD COLUMN weak INTEGER NOT NULL DEFAULT 0 CHECK (weak IN (0, 1));
        ALTER TABLE objects ADD COLUMN weak INTEGER NOT NULL DEFAULT 0 CHECK (weak IN (0, 1));

        -- The filter lists (kinds, sources, cameras) offer only what was seen at or above a camera's least score: their loose index scans read
        -- these, which hold no weak row.
        DROP INDEX events_kinds;
        CREATE INDEX events_kinds ON events (source, kind, camera_id) WHERE weak = 0;
        CREATE INDEX events_cameras ON events (camera_id) WHERE weak = 0 AND camera_id IS NOT NULL;
        """,

        // Phase 1f Task 10 (Q2, Q5, D5, D9, D15): the enrichments of our objects, every row with its module, model and version; the
        // tier-2 queue; and the tier-2 accelerator use per hour, camera and module. Every table carries the module that made its rows, so
        // "delete this module's data" is one WHERE module = ? each (ModuleTableRules.Shared). Enrichments and jobs go with their objects in
        // the events purge (a plate read follows event retention, Q5); the usage rows are hours of accounting, swept by the queue's task
        // (Task 9). The core's own jobs (the sub-to-main offset, Task 8) carry ModuleTableRules.Core, which no module id can be. No
        // camera or time index on enrichments: a camera's hour is a range of objects_by_camera (object ids begin with their start),
        // then enrichments_by_object.
        """
        CREATE TABLE enrichments (
            id TEXT PRIMARY KEY,
            object_id TEXT NOT NULL,
            module TEXT NOT NULL,
            kind TEXT NOT NULL,
            source TEXT NOT NULL,
            model TEXT NOT NULL,
            model_version TEXT NOT NULL,
            value TEXT NOT NULL,
            confidence REAL,
            search_key TEXT,
            crop_ref TEXT,
            at_ms INTEGER,
            created_ms INTEGER NOT NULL) WITHOUT ROWID;
        CREATE INDEX enrichments_by_object ON enrichments (object_id, module, kind);
        CREATE INDEX enrichments_by_key ON enrichments (kind, search_key) WHERE search_key IS NOT NULL;
        CREATE INDEX enrichments_by_module ON enrichments (module, created_ms);
        CREATE TABLE tier2_jobs (
            id TEXT PRIMARY KEY,
            object_id TEXT,
            camera_id TEXT NOT NULL,
            module TEXT NOT NULL,
            klass TEXT NOT NULL CHECK (klass IN ('alert', 'detection', 'catchup', 'reindex', 'offset')),
            from_ms INTEGER NOT NULL,
            to_ms INTEGER NOT NULL,
            moments TEXT NOT NULL DEFAULT '[]',
            state TEXT NOT NULL CHECK (state IN ('queued', 'running', 'held')),
            attempts INTEGER NOT NULL DEFAULT 0,
            reindex_id TEXT,
            not_before_ms INTEGER NOT NULL DEFAULT 0,
            enqueued_ms INTEGER NOT NULL) WITHOUT ROWID;
        CREATE INDEX tier2_jobs_next ON tier2_jobs (state, klass, module, enqueued_ms);
        CREATE INDEX tier2_jobs_by_object ON tier2_jobs (object_id) WHERE object_id IS NOT NULL;
        CREATE INDEX tier2_jobs_by_reindex ON tier2_jobs (reindex_id) WHERE reindex_id IS NOT NULL;
        CREATE INDEX tier2_jobs_by_module ON tier2_jobs (module);
        CREATE TABLE tier2_usage (
            hour_ms INTEGER NOT NULL,
            camera_id TEXT NOT NULL,
            module TEXT NOT NULL,
            accelerator_s REAL NOT NULL,
            wall_s REAL NOT NULL,
            skipped TEXT NOT NULL DEFAULT '{}',
            PRIMARY KEY (hour_ms, camera_id, module)) WITHOUT ROWID;
        CREATE INDEX tier2_usage_by_module ON tier2_usage (module);
        """,

        // Phase 1h Task 3 (Q3): the vectors of our objects and scenes, the spec's columns plus an id and the module that made the row
        // (ModuleTableRules.Shared), the vector little-endian float16 (EmbeddingVectors). 1h is the first to fill it (face vectors of
        // sightings; a person's gallery vectors are in faces_samples), so 1g adds nothing. The retentions find a kind's vectors by age. The vectors of an
        // object go with it in the events purge. A plain rowid table: a vector is too large a row for WITHOUT ROWID.
        """
        CREATE TABLE IF NOT EXISTS embeddings (
            id TEXT NOT NULL UNIQUE,
            owner_kind TEXT NOT NULL CHECK (owner_kind IN ('object', 'scene')),
            owner_id TEXT NOT NULL,
            module TEXT NOT NULL,
            kind TEXT NOT NULL CHECK (kind IN ('face', 'body', 'image')),
            model TEXT NOT NULL,
            model_version TEXT NOT NULL,
            dim INTEGER NOT NULL CHECK (dim > 0),
            vector BLOB NOT NULL CHECK (length(vector) = 2 * dim),
            created_ms INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS embeddings_by_owner ON embeddings (owner_kind, owner_id, kind);
        CREATE INDEX IF NOT EXISTS embeddings_by_module ON embeddings (module);
        CREATE INDEX IF NOT EXISTS embeddings_by_kind ON embeddings (kind, created_ms);
        -- A gallery sample's crop is its own file; before deleting one, FaceSampleStore checks no sighting names it.
        CREATE INDEX IF NOT EXISTS enrichments_by_crop ON enrichments (crop_ref) WHERE crop_ref IS NOT NULL;
        """,

        // One urgency scale, its words in the store: a match's and a verdict's priority is its urgency, urgent is critical, and
        // a verdict's urgent filters are its critical ones. The urgent matches are found through their index before it is renamed. The
        // verdicts' urgency is a new column, not a rebuild: the old one's CHECK knows only normal and urgent.
        """
        ALTER TABLE alert_matches RENAME COLUMN priority TO urgency;
        UPDATE alert_matches SET urgency = 'critical' WHERE urgency = 'urgent';
        DROP INDEX alert_matches_by_priority;
        CREATE INDEX alert_matches_by_urgency ON alert_matches (urgency, id);  -- the feed: critical first, then newest
        DROP INDEX event_verdicts_urgent;
        ALTER TABLE event_verdicts RENAME COLUMN urgent TO critical;
        ALTER TABLE event_verdicts ADD COLUMN urgency TEXT NOT NULL DEFAULT 'normal' CHECK (urgency IN ('normal', 'critical'));
        UPDATE event_verdicts SET urgency = 'critical' WHERE priority = 'urgent';
        ALTER TABLE event_verdicts DROP COLUMN priority;
        CREATE INDEX event_verdicts_critical ON event_verdicts (event_id) WHERE critical <> '[]';
        """,

        // "What happened" in plain words: why a notice was held back or reached no one, as the box decided it then
        // (NoticeReasons): the camera's break, the notice's own break, the window, the hourly cap, a retry no longer wanted, every channel off
        // or none set up. For a break or the window, when the push that started it went; the break, window or cap in force. Null on a row
        // that went, and on every row of before.
        """
        ALTER TABLE notice_log ADD COLUMN reason TEXT
            CHECK (reason IN ('break', 'own_break', 'window', 'hourly_cap', 'retry_dropped', 'channels_off', 'not_set_up'));
        ALTER TABLE notice_log ADD COLUMN reason_since_ms INTEGER;
        ALTER TABLE notice_log ADD COLUMN reason_limit INTEGER;
        """,

        // The privacy mask: where a read's crop and context picture were cut from, in fractions of the frame, so that a
        // camera's masks are laid over them for that part of the picture. Null on every row of before: on a camera with a mask such a
        // picture is not shown.
        """
        ALTER TABLE enrichments ADD COLUMN windows TEXT;
        """,

        // Phase 1g Task 5 (D9, D11), smart search's own tables (ModuleTableRules: named after its id, so its data delete takes every
        // row). A scene is a span of one camera's picture that one vector describes (the vector is in embeddings, owner_kind scene); a
        // still picture moves its to_ms forward rather than adding a row (D8). Its trigger is what made it: the interval timer, an event,
        // the end of a motion episode, or a picture change (D7), checked by SceneStore rather than a CHECK, which a WITHOUT ROWID table
        // could only widen by a rebuild. cost_ms is the job's wall time, for a scene's cost per camera. Scenes go
        // when their footage goes or after the module's vector_days setting (SceneSweep). The text vectors are the encoded queries by the hash
        // of their text (never the text), at most 1,000, the least recently used going first (TextVectorCache). A plain rowid table: a
        // vector is too large a row for WITHOUT ROWID. embeddings_by_module_time covers vector_days' sweep of a module's object vectors
        // by age (SceneSweep), so a vector that stays is never fetched.
        """
        CREATE TABLE smart_search_scenes (
            id TEXT PRIMARY KEY,
            camera_id TEXT NOT NULL,
            from_ms INTEGER NOT NULL,
            to_ms INTEGER NOT NULL CHECK (to_ms >= from_ms),
            trigger TEXT NOT NULL,
            event_id TEXT,
            mask_revision TEXT NOT NULL DEFAULT '',
            cost_ms INTEGER NOT NULL,
            model TEXT NOT NULL,
            model_version TEXT NOT NULL,
            created_ms INTEGER NOT NULL) WITHOUT ROWID;
        CREATE INDEX smart_search_scenes_by_camera ON smart_search_scenes (camera_id, from_ms);
        CREATE TABLE smart_search_text_vectors (
            text_hash TEXT NOT NULL,
            model TEXT NOT NULL,
            model_version TEXT NOT NULL,
            dim INTEGER NOT NULL CHECK (dim > 0),
            vector BLOB NOT NULL CHECK (length(vector) = 2 * dim),
            last_used_ms INTEGER NOT NULL,
            UNIQUE (text_hash, model, model_version));
        CREATE INDEX smart_search_text_vectors_by_use ON smart_search_text_vectors (last_used_ms);
        CREATE INDEX embeddings_by_module_time ON embeddings (module, owner_kind, kind, created_ms, owner_id);
        DROP INDEX embeddings_by_module;  -- its one column leads embeddings_by_module_time, which serves a module's data delete as well
        """,

        // Phase 1g Task 8 (D12): the vector index reads the scenes older than it holds by their end, so a query for the last hour reads
        // no scene that ended before it (VectorSearch.OlderScenes); the camera rides along for a query of some cameras.
        """
        CREATE INDEX smart_search_scenes_by_end ON smart_search_scenes (to_ms, camera_id);
        """,

        // Phase 1g Task 11: what a module's handling of privacy mask changes last did on each camera (MaskChangeStore), so a change made
        // while the box was down, or one whose handling failed, is handled at the next start: the masks' revision and polygons it handled
        // last, a count of answers stored since with masks it had not handled (dirty), and the re-index run it queued last, which the next
        // change cancels. A core table keyed by the module, like the tier-2 queue's rows.
        """
        CREATE TABLE mask_changes (
            module TEXT NOT NULL,
            camera_id TEXT NOT NULL,
            revision TEXT NOT NULL DEFAULT '',
            masks TEXT NOT NULL DEFAULT '[]',
            dirty INTEGER NOT NULL DEFAULT 0,
            run_id TEXT,
            PRIMARY KEY (module, camera_id)) WITHOUT ROWID;
        """,

        // A search by part of a plate, and one edit off it: the folded search key of every read with a text (any module's
        // whose value holds one, as TextReadStore reads them) in an FTS5 index of its three-character runs (the trigram tokenizer), so a
        // part is found through the index, never by walking every read. enrichments has no rowid, so enrichment_text_rows gives each indexed
        // read one; triggers keep both as reads are written and deleted (a read is never updated). The reads there already are go in after
        // the box is open (TextIndexFill), so a box with a million reads starts at once; until then a search uses the search key alone. A
        // box with no reads has nothing to fill. A release before this one cannot open the file after it (schema version 22).
        """
        CREATE TABLE enrichment_text_rows (row INTEGER PRIMARY KEY, id TEXT NOT NULL UNIQUE);
        CREATE VIRTUAL TABLE enrichment_texts USING fts5(key, tokenize = 'trigram');
        CREATE TRIGGER enrichment_texts_add AFTER INSERT ON enrichments
        WHEN new.search_key IS NOT NULL AND CASE WHEN json_valid(new.value) THEN json_extract(new.value, '$.text') END IS NOT NULL
        BEGIN
            INSERT INTO enrichment_text_rows (id) VALUES (new.id);
            INSERT INTO enrichment_texts (rowid, key) VALUES ((SELECT row FROM enrichment_text_rows WHERE id = new.id), new.search_key);
        END;
        CREATE TRIGGER enrichment_texts_drop AFTER DELETE ON enrichments
        WHEN old.search_key IS NOT NULL
        BEGIN
            DELETE FROM enrichment_texts WHERE rowid = (SELECT row FROM enrichment_text_rows WHERE id = old.id);
            DELETE FROM enrichment_text_rows WHERE id = old.id;
        END;
        INSERT INTO meta (key, value) SELECT 'enrichment_texts_filled', '1' WHERE NOT EXISTS (SELECT 1 FROM enrichments);
        """,

        // The catch-up. A vector says which recorded stream it was read from (NULL: before this column, the main stream).
        // tier2_catchup is what the sweep keeps between its passes and across a restart, per module: a small summary of the hours of a camera
        // with tracks or scene slots the model in use has not described (owner_kind hour, owner_id its start, state that of its scene slots), which
        // the search's "Not searched" and the status read instead of the objects; and the tracks it gave up on for that model (no footage on
        // either stream, failed, or read with nothing to say), with when each may be tried again (NULL: not for this model).
        """
        ALTER TABLE embeddings ADD COLUMN stream TEXT;
        CREATE TABLE tier2_catchup (
            module TEXT NOT NULL,
            owner_kind TEXT NOT NULL CHECK (owner_kind IN ('object', 'hour')),
            camera_id TEXT NOT NULL,
            owner_id TEXT NOT NULL,
            hour_ms INTEGER NOT NULL,
            model TEXT NOT NULL,
            model_version TEXT NOT NULL,
            state TEXT NOT NULL CHECK (state IN ('none', 'missing', 'queued', 'no_footage', 'failed', 'nothing')),
            retry_ms INTEGER,
            at_ms INTEGER NOT NULL,
            tracks INTEGER NOT NULL DEFAULT 0,
            tracks_left INTEGER NOT NULL DEFAULT 0,
            slots INTEGER NOT NULL DEFAULT 0,
            slots_left INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (module, owner_kind, camera_id, owner_id)) WITHOUT ROWID;
        CREATE INDEX tier2_catchup_by_owner ON tier2_catchup (owner_id) WHERE owner_kind = 'object';
        CREATE INDEX tier2_catchup_by_hour ON tier2_catchup (module, hour_ms);
        CREATE INDEX embeddings_from_sub ON embeddings (module, owner_id) WHERE stream = 'sub' AND owner_kind = 'object';
        """,

        // A second look at skipped frames (detection.recheck_skipped). skipped_spans holds what each camera's detector had no time for
        // until it was looked at (job_id: its job in the queue); recheck_counts what came of them, per camera. An event found that way says so in
        // found_later, which keeps it out of what protects footage. objects_long_detector finds the few tracks over an hour long, which reading by start would miss. The queue takes the new class: its table is made again, SQLite cannot change a CHECK.
        """
        ALTER TABLE events ADD COLUMN found_later INTEGER NOT NULL DEFAULT 0 CHECK (found_later IN (0, 1));
        CREATE TABLE skipped_spans (
            id INTEGER PRIMARY KEY,
            camera_id TEXT NOT NULL,
            from_ms INTEGER NOT NULL,
            to_ms INTEGER NOT NULL,
            frames INTEGER NOT NULL,
            cut_before INTEGER NOT NULL DEFAULT 0,
            cut_after INTEGER NOT NULL DEFAULT 0,
            job_id TEXT);
        CREATE INDEX objects_long_detector ON objects (camera_id, start_ms) WHERE end_ms - start_ms > 3600000 AND source = 'server_analytics' AND weak = 0;
        CREATE INDEX skipped_spans_by_camera ON skipped_spans (camera_id, to_ms);
        CREATE INDEX skipped_spans_by_job ON skipped_spans (job_id) WHERE job_id IS NOT NULL;
        CREATE TABLE recheck_counts (
            camera_id TEXT NOT NULL,
            outcome TEXT NOT NULL,
            count INTEGER NOT NULL,
            PRIMARY KEY (camera_id, outcome)) WITHOUT ROWID;
        CREATE TABLE tier2_jobs_new (
            id TEXT PRIMARY KEY,
            object_id TEXT,
            camera_id TEXT NOT NULL,
            module TEXT NOT NULL,
            klass TEXT NOT NULL CHECK (klass IN ('alert', 'detection', 'catchup', 'reindex', 'offset', 'recheck')),
            from_ms INTEGER NOT NULL,
            to_ms INTEGER NOT NULL,
            moments TEXT NOT NULL DEFAULT '[]',
            state TEXT NOT NULL CHECK (state IN ('queued', 'running', 'held')),
            attempts INTEGER NOT NULL DEFAULT 0,
            reindex_id TEXT,
            not_before_ms INTEGER NOT NULL DEFAULT 0,
            enqueued_ms INTEGER NOT NULL) WITHOUT ROWID;
        INSERT INTO tier2_jobs_new (id, object_id, camera_id, module, klass, from_ms, to_ms, moments, state, attempts, reindex_id, not_before_ms, enqueued_ms)
            SELECT id, object_id, camera_id, module, klass, from_ms, to_ms, moments, state, attempts, reindex_id, not_before_ms, enqueued_ms FROM tier2_jobs;
        DROP TABLE tier2_jobs;
        ALTER TABLE tier2_jobs_new RENAME TO tier2_jobs;
        CREATE INDEX tier2_jobs_next ON tier2_jobs (state, klass, module, enqueued_ms);
        CREATE INDEX tier2_jobs_by_object ON tier2_jobs (object_id) WHERE object_id IS NOT NULL;
        CREATE INDEX tier2_jobs_by_reindex ON tier2_jobs (reindex_id) WHERE reindex_id IS NOT NULL;
        CREATE INDEX tier2_jobs_by_module ON tier2_jobs (module);
        """,

        // A span skipped while a PTZ camera was away: looked at again as away frames, its zones paused, never joined to a span at home.
        """
        ALTER TABLE skipped_spans ADD COLUMN away INTEGER NOT NULL DEFAULT 0 CHECK (away IN (0, 1));
        """,

        // The mode (home, away) that was active when the event started (spec 2026-11-23). Null for an event from before modes existed, which a
        // Mode condition never matches. Written once, at insert: an event that runs past a switch keeps the mode it started in.
        """
        ALTER TABLE events ADD COLUMN mode TEXT NULL;
        """,

        // A second look that gave way part done keeps where it first started and the detector model its done part ran on: it starts
        // again from there when it goes on on another model. Null on a row from before, which goes on as it did.
        """
        ALTER TABLE tier2_jobs ADD COLUMN started_from_ms INTEGER NULL;
        ALTER TABLE tier2_jobs ADD COLUMN part_model TEXT NULL;
        ALTER TABLE tier2_jobs ADD COLUMN part_model_version TEXT NULL;
        """,

        // A skipped span whose second look failed for a real reason (nothing silently lost): kept and counted, but parked, so it is
        // neither queued again for ever nor joined, and it goes first when the camera is full. Every span from before waits as it did.
        """
        ALTER TABLE skipped_spans ADD COLUMN parked INTEGER NOT NULL DEFAULT 0 CHECK (parked IN (0, 1));
        """,

        // Split off (PR 548 review): the faces module's own table (named after its id, so its data delete takes every
        // row). One split is the tracks moved apart (apart = 1) and the tracks of the group they left (apart = 0): the unknown face groups
        // never join the two sides. Kept apart from the face rows, so a re-index, which writes those again, never loses a split; a row goes
        // with its object, whatever deletes it.
        """
        CREATE TABLE faces_group_splits (
            split_id TEXT NOT NULL,
            object_id TEXT NOT NULL,
            apart INTEGER NOT NULL CHECK (apart IN (0, 1)),
            created_ms INTEGER NOT NULL,
            PRIMARY KEY (split_id, object_id)) WITHOUT ROWID;
        CREATE INDEX faces_group_splits_by_object ON faces_group_splits (object_id);
        CREATE TRIGGER faces_group_splits_with_objects AFTER DELETE ON objects
        BEGIN
            DELETE FROM faces_group_splits WHERE object_id = old.id;
        END;
        """,

        // The measure class: an admin's measurement of what a module could read, whose answers are only counted. Safe to
        // run again: a copy left by a stopped run is dropped first, and the rebuild keeps every row and column as it is.
        """
        DROP TABLE IF EXISTS tier2_jobs_new;
        CREATE TABLE tier2_jobs_new (
            id TEXT PRIMARY KEY,
            object_id TEXT,
            camera_id TEXT NOT NULL,
            module TEXT NOT NULL,
            klass TEXT NOT NULL CHECK (klass IN ('alert', 'detection', 'catchup', 'reindex', 'offset', 'recheck', 'measure')),
            from_ms INTEGER NOT NULL,
            to_ms INTEGER NOT NULL,
            moments TEXT NOT NULL DEFAULT '[]',
            state TEXT NOT NULL CHECK (state IN ('queued', 'running', 'held')),
            attempts INTEGER NOT NULL DEFAULT 0,
            reindex_id TEXT,
            not_before_ms INTEGER NOT NULL DEFAULT 0,
            enqueued_ms INTEGER NOT NULL,
            started_from_ms INTEGER NULL,
            part_model TEXT NULL,
            part_model_version TEXT NULL) WITHOUT ROWID;
        INSERT INTO tier2_jobs_new (id, object_id, camera_id, module, klass, from_ms, to_ms, moments, state, attempts, reindex_id, not_before_ms, enqueued_ms,
                started_from_ms, part_model, part_model_version)
            SELECT id, object_id, camera_id, module, klass, from_ms, to_ms, moments, state, attempts, reindex_id, not_before_ms, enqueued_ms,
                started_from_ms, part_model, part_model_version FROM tier2_jobs;
        DROP TABLE tier2_jobs;
        ALTER TABLE tier2_jobs_new RENAME TO tier2_jobs;
        CREATE INDEX tier2_jobs_next ON tier2_jobs (state, klass, module, enqueued_ms);
        CREATE INDEX tier2_jobs_by_object ON tier2_jobs (object_id) WHERE object_id IS NOT NULL;
        CREATE INDEX tier2_jobs_by_reindex ON tier2_jobs (reindex_id) WHERE reindex_id IS NOT NULL;
        CREATE INDEX tier2_jobs_by_module ON tier2_jobs (module);
        """,

        // Correcting a face in place. Not <name>: a track that is not a person, kept apart from the face rows as the splits
        // are, so a re-index (which writes those again) or a catch-up never names the track as them again. The sample a name matched, kept
        // with the decision (one row a track, written whenever the track is decided): a track decided before has none. Both are the faces
        // module's own tables, and a row goes with its object, whatever deletes it.
        // Safe to run again: every table, index and trigger is created only if missing.
        """
        CREATE TABLE IF NOT EXISTS faces_not_person (
            object_id TEXT NOT NULL,
            identity_id TEXT NOT NULL,
            created_ms INTEGER NOT NULL,
            PRIMARY KEY (object_id, identity_id)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS faces_not_person_by_identity ON faces_not_person (identity_id);
        CREATE TRIGGER IF NOT EXISTS faces_not_person_with_objects AFTER DELETE ON objects
        BEGIN
            DELETE FROM faces_not_person WHERE object_id = old.id;
        END;
        CREATE TABLE IF NOT EXISTS faces_matched_samples (
            object_id TEXT PRIMARY KEY,
            identity_id TEXT NOT NULL,
            sample_id TEXT NOT NULL,
            decided_ms INTEGER NOT NULL) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS faces_matched_samples_by_identity ON faces_matched_samples (identity_id);
        CREATE TRIGGER IF NOT EXISTS faces_matched_samples_with_objects AFTER DELETE ON objects
        BEGIN
            DELETE FROM faces_matched_samples WHERE object_id = old.id;
        END;
        """,
    ];

    public static int SchemaVersion => Migrations.Count;

    /// <summary>The path of the file, for a test that looks beside it.</summary>
    public string FilePath => _path;

    /// <summary>
    /// Opens the log database at <paramref name="path"/>, making or migrating it. A file that is not a
    /// database this release can use is set aside and replaced (see the class remarks).
    /// </summary>
    /// <exception cref="IOException">The database is already open, here or in another process, or the directory cannot be written.</exception>
    public static LogDatabase Open(string path, TimeProvider time, ILogger logger) => Open(path, time, logger, Migrations);

    internal static LogDatabase Open(string path, TimeProvider time, ILogger logger, IReadOnlyList<string> migrations)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(migrations);
        string full = System.IO.Path.GetFullPath(path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        FileStream held = TakeLock(full);
        LogDatabase? database = null;
        try
        {
            database = new LogDatabase(full, held);
            string? problem = database.TryPrepare(migrations);
            if (problem is not null)
            {
                using (var pooled = new SqliteConnection(database._connectionString)) { SqliteConnection.ClearPool(pooled); }
                string setAside = SetAside(full, time);
                ControlLog.LogsSetAside(logger, full, setAside, problem);
                database.TryPrepare(migrations);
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

    /// <summary>A new open connection, for the caller to dispose.</summary>
    public SqliteConnection Connect()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();

            // Not kept in the file: every connection has to be told.
            Execute(connection, null, "PRAGMA synchronous = NORMAL;");

            // 1h Task 3: deleted content is zeroed where that costs no extra write (FAST), so a purged face vector is not left in a page.
            Execute(connection, null, "PRAGMA secure_delete = FAST;");

            // Any statement may carry a filter's query form.
            FilterSqlFunctions.Register(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Makes one change: <paramref name="change"/> runs in a transaction that commits when it returns and is undone when it throws. One at a time.</summary>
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

    public void Dispose()
    {
        using (var connection = new SqliteConnection(_connectionString))
        {
            SqliteConnection.ClearPool(connection);
        }

        _held.Dispose();
    }

    /// <summary>Null when the file is ready; otherwise why it cannot be used.</summary>
    private string? TryPrepare(IReadOnlyList<string> migrations)
    {
        try
        {
            if (!File.Exists(_path) || new FileInfo(_path).Length == 0)
            {
                OpenOwnerOnly(_path, FileMode.OpenOrCreate).Dispose();
            }

            using SqliteConnection connection = Connect();

            // Kept in the file; asking again for the mode it has changes nothing.
            if (ReadText(connection, "PRAGMA journal_mode = WAL;") is not "wal")
            {
                throw new IOException($"The database {_path} could not be put into write-ahead-log mode. Keep the data directory on a local disk.");
            }

            int found = ReadSchemaVersion(connection);
            if (found > migrations.Count)
            {
                return string.Create(CultureInfo.InvariantCulture, $"it has schema version {found} and this release knows {migrations.Count}");
            }

            if (found < migrations.Count)
            {
                Migrate(connection, found, migrations);
            }

            return null;
        }
        catch (SqliteException error) when (error.SqliteErrorCode is SqliteNotADatabase or SqliteCorrupt)
        {
            return string.Create(CultureInfo.InvariantCulture, $"it is not a database this release can read (SQLite error {error.SqliteErrorCode})");
        }
        catch (InvalidDataException error)
        {
            return error.Message;
        }
    }

    private static void Migrate(SqliteConnection connection, int found, IReadOnlyList<string> migrations)
    {
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        Execute(connection, transaction, "CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;");
        for (int version = found; version < migrations.Count; version++)
        {
            Execute(connection, transaction, migrations[version]);
        }

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
        command.Parameters.AddWithValue("$key", SchemaVersionKey);
        command.Parameters.AddWithValue("$value", migrations.Count.ToString(CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>Zero for a database that has no version yet: a new one.</summary>
    private static int ReadSchemaVersion(SqliteConnection connection)
    {
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'meta';";
            if (command.ExecuteScalar() is null)
            {
                return 0;
            }
        }

        using SqliteCommand read = connection.CreateCommand();
        read.CommandText = "SELECT value FROM meta WHERE key = $key;";
        read.Parameters.AddWithValue("$key", SchemaVersionKey);
        return read.ExecuteScalar() switch
        {
            null => 0,
            string text when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int version) => version,
            _ => throw new InvalidDataException("its schema version is not a whole number"),
        };
    }

    /// <summary>Renames the file, and the log and index files beside it, out of the way. Returns the new name of the database file.</summary>
    private static string SetAside(string full, TimeProvider time)
    {
        string setAside = string.Create(CultureInfo.InvariantCulture, $"{full}.unusable-{time.GetUtcNow().ToUnixTimeMilliseconds()}");
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            if (File.Exists(full + suffix))
            {
                File.Move(full + suffix, setAside + suffix, overwrite: true);
            }
        }

        return setAside;
    }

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

    private static FileStream OpenOwnerOnly(string path, FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerOnly;
        }

        return new FileStream(path, options);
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
