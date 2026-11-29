import { eventRecordDefault, isEventRecordPath } from './eventRecordPaths';
import type { SettingData } from './types';

/**
 * The built-in default of each setting, as the server ships them (`BuiltInDefaults` in
 * `src/Bullseye.Control.Domain/Settings/SettingsLayer.cs`). A hand copy: the settings answer
 * says where a value comes from but not what the default is, and "Reset to default (30 days)"
 * needs to say it. Seconds and bytes are written as the API writes them. `null` is "unset".
 */
export const SETTING_DEFAULTS: Readonly<Record<string, SettingData | null>> = {
  'recording.mode': 'always',
  'recording.streams': 'both',
  'recording.audio': false,
  'recording.audio_retention_days': null,
  'camera.prefer.video_codecs': [],
  'camera.prefer.audio_codecs': [],
  'audio.talk_volume': 100,
  'recording.segment_length': 60,
  'events.pre_roll': 5,
  'events.post_roll': 10,
  'events.hold_window': 600,
  'events.max_duration': 600,
  'retention.total_days': 30,
  'retention.tiered': false,
  'retention.high_quality_days': 14,
  'storage.space_limit_percent': 90,
  'storage.space_limit_bytes': null,
  'storage.write_queue_budget_bytes': null,
  'storage.slow_disk_priority': 'protect_low_quality',
  'storage.locked_share_warning_percent': 20,
  'streams.main.silence_timeout': 20,
  'streams.sub.silence_timeout': 20,
  'system.log_rules': [],
  'privacy.jurisdiction': 'none',
  'analysis.face_recognition': false,
  'analysis.unknown_face_days': 14,
  'cameras.tls_trust': 'trust_on_first_use',
  'discovery.multicast': true,
  'discovery.network_scan': false,
  'discovery.network_scan_range': '',
  'retention.strategy': 'space',
  'retention.high_quality_share': 30,
  'retention.max_days': null,
  'retention.cap_regular_hq': null,
  'retention.cap_regular_lq': null,
  'retention.cap_event_hq': null,
  'retention.cap_event_lq': null,
  'retention.event_mode': 'share',
  'retention.event_hq_days': 30,
  'retention.event_lq_days': 30,
  'retention.event_space_percent': 20,
  'retention.event_quality': 'split',
  'retention.event_quality_own': false,
  'retention.event_hq_share': 30,
  'retention.camera_sharing': 'equal_time',
  'retention.quality_split': 'time',
  'liveview.seamless_tiles': true,
  'liveview.quality': 'auto',
  'liveview.labels': 'hover',
  'liveview.dim_when_catching_up': false,
  'liveview.thumbnails_follow_playback': true,
  'liveview.fit': 'contain',
  'ptz.enabled': true,
  'ptz.return_home_after': 0,
  'ptz.swap_axes': false,
  'ptz.invert_pan': false,
  'ptz.invert_tilt': false,
  'ptz.pad': 'joystick',
  'ptz.button_speed': 0.5,
  'ptz.move_mode': 'auto',
  // Unset: the box's built-in shares (0.25 of the pan range, 0.15 of the tilt range) until a calibration measures them.
  'ptz.view_pan_share': null,
  'ptz.view_tilt_share': null,
  'cameras.timestamps': 'auto',
  'health.stream_down_after': 30,
  'health.flap_count': 3,
  'health.flap_window': 600,
  'health.lost_minutes_per_hour': 2,
  'health.group_count': 2,
  'health.group_window': 60,
  'health.merge_within': 300,
  'notifications.break_time': 60,
  'network.public_url': null,
  'logs.audit_days': 365,
  'logs.event_days': 90,
  // Sign out after 30 days without use, and after 90 days in all.
  'sessions.idle_limit': 2_592_000,
  'sessions.longest': 7_776_000,
  'clock.sync': 'box',
  'clock.ntp_server': null,
  // The server's default is the container's own zone, else UTC; the copy can only say UTC.
  'time.zone': 'UTC',
  'time.clock_format': '24h',
  'time.date_format': 'dmy',
  // Detection: off until switched on, woken by the box's own motion, every label, the registry's default model.
  'detection.enabled': false,
  'detection.wake': ['motion'],
  'detection.motion_sensitivity': 50,
  'detection.motion_event_sensitivity': 50,
  'detection.rate_fps': 5,
  'detection.labels': ['person', 'vehicle', 'animal'],
  'detection.min_score': 0.5,
  'detection.min_box_height': 3,
  'detection.motion_lookback_seconds': 1,
  'detection.ptz_away_alerts': false,
  'detection.recheck_skipped': false,
  'detection.model': 'yolo26n',
  // Licence plates: off until switched on; the reader's thresholds as the server ships them.
  'analysis.plates': false,
  'plates.min_confidence': 0.6,
  'plates.min_height': 38,
  // The formats reads are fitted to, first preferred: the formats file's enabledByDefault ones.
  'plates.formats': ['ru-car'],
  // The admin's own plate formats: none.
  'plates.own_formats': [],
  'analysis.tier2_hourly_seconds': 600,
  'analysis.overnight_from': '01:00',
  'analysis.overnight_to': '06:00',
  'analysis.overnight_seconds': 3600,
  // ("3 s for everyone"): an event opens 3 s before it starts.
  'playback.event_lead_in': 2,
  // The analysis replay: the longest span, and how far before it the replay starts.
  'analysis.replay_max_seconds': 120,
  'analysis.replay_preroll_seconds': 5,
  'analysis.replay_live_impact_percent': 10,
  // Face recognition (1h): the 1h spike's provisional threshold until calibration (Q1),
  // MobileFaceNet's at a false-match rate of 1 in 10,000 on LFW (0.284; stricter for ResNet-50);
  // the least face stays 80 px.
  'faces.match_threshold': 0.28,
  'faces.min_size': 80,
  'faces.middle_tier': 'auto',
  'analysis.face_embedding_days': 14,
  'faces.list_cooldown': 60,
  // 1h D10: a name is high 5 points above a calibrated threshold.
  'faces.high_margin': 0.05,
  // F7: weaker detections are an admin setting, off; the floor they are kept down to when on.
  'detection.keep_weak': false,
  'detection.weak_floor': 0.2,
  'detection.weak_days': 7,
  'autotrack.enabled': false,
  'autotrack.move_mode': 'auto',
  'autotrack.aim': 'head_body',
  'autotrack.dead_zone': 0.15,
  'autotrack.lost_after': 10,
  'autotrack.cooldown': 30,
  'autotrack.max_duration': 300,
  'autotrack.return_preset': null,
  'autotrack.zoom': false,
  'autotrack.prefer_people': true,
  'autotrack.follow_everything': false,
  // Smart search (1g): off; a scene every 300 s (owner, Q8); the change and confidence values are
  // starting values until the 1g spike measures them.
  'analysis.smart_search': false,
  'smart_search.scene_interval': 300,
  'smart_search.scene_event_gap': 30,
  'smart_search.scene_change': 8,
  'smart_search.min_confidence': 0.5,
  'smart_search.vector_days': 0,
  // Empty: the first embedding model installed in the library's order (2026-11-16).
  'smart_search.model': '',
  // Release plumbing: the version check is on, stable releases only, once a day.
  'updates.check': true,
  'updates.channel': 'stable',
  'updates.check_interval': 86400,
  'updates.auto': 'notify',
  'updates.window': '03:00',
  'updates.min_age_days': 3,
};

/** The default of a setting, or undefined for a setting this copy does not know. */
export function settingDefault(path: string): SettingData | null | undefined {
  // A kind of a camera's events is recorded unless a layer switches it off, except the few that start
  // off (`events.record.<source>.<kind>`, `eventRecordDefault`).
  if (isEventRecordPath(path)) return eventRecordDefault(path);
  return Object.hasOwn(SETTING_DEFAULTS, path) ? SETTING_DEFAULTS[path] : undefined;
}
