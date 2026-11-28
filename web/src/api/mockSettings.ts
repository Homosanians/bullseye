/*
 * The mock's settings: the server's catalog (`SettingCatalog` in the control domain) with its
 * levels, built-in defaults and checks, a global layer and one layer per camera, each with its
 * own revision. It answers as `GET/PATCH settings` and `GET/PATCH devices/{id}/settings` do
 * (Task 27): each scope lists only the settings that may be set there; a refusal never repeats
 * a submitted value; the order of the checks is stale revision, unreadable layer, validation.
 */
import {
  SERVER_ANALYTICS,
  SERVER_MOTION_PATH,
  eventRecordDefault,
  eventRecordPath,
  parseEventRecordPath,
} from './eventRecordPaths';
import { mockClassOf } from './mockPhase1b';
import { PRESET_LABELS, presetRank, presetWords } from '../screens/settings/jurisdiction';
import { SETTING_DEFAULTS } from './settingDefaults';
import {
  LIMITS as OWN_LIMITS,
  SCRIPTS,
  ownFormatsOf,
  problemsOf,
} from '../modules/plates/formatRules';
import {
  AUDIO_CODEC_PATH,
  AUDIO_CODECS,
  codecListProblem,
  VIDEO_CODEC_PATH,
  VIDEO_CODECS,
} from './wantedCodecs';
import type {
  FieldError,
  PrivacyPreset,
  SettingData,
  Settings,
  UpdateSettingsRequest,
} from './types';

type Level = 'global' | 'camera';

interface MockSetting {
  path: string;
  levels: readonly Level[];
  fallback: SettingData | null;
  /** True for a setting that may be unset (null) as a value of its own. */
  optional?: boolean;
  unit: string;
  description: string;
  /** What is wrong with a value. The text never repeats the value. */
  check: (value: SettingData) => string | null;
  /** Refused whatever the value (the log rules, set at start only). */
  refuse?: string;
}

const BOTH = ['global', 'camera'] as const;
const GLOBAL = ['global'] as const;
const CAMERA = ['camera'] as const;

const MAX_DAYS = 100_000;
/** The most days `retention.max_days` takes (`RetentionLimits.MaxCapDays`). */
const MAX_CAP_DAYS = 3650;
const MIB = 1024 * 1024;

const isInteger = (value: SettingData): value is number =>
  typeof value === 'number' && Number.isInteger(value);

const days = (value: SettingData) =>
  isInteger(value) && value >= 1 && value <= MAX_DAYS
    ? null
    : `Must be between 1 and ${MAX_DAYS} days.`;

/** A retention cap in whole hours, 1 to 3650 days (`retention.cap_*`). */
const capHours = (value: SettingData) =>
  isInteger(value) && value >= 1 && value <= MAX_CAP_DAYS * 24
    ? null
    : `Must be between 1 and ${MAX_CAP_DAYS * 24} hours.`;

const seconds = (min: number, max: number) => (value: SettingData) =>
  typeof value === 'number' && Number.isFinite(value) && value >= min && value <= max
    ? null
    : `Must be between ${min} and ${max} seconds.`;

const percent = (value: SettingData) =>
  typeof value === 'number' && value >= 1 && value <= 100
    ? null
    : 'Must be a number between 1 and 100 percent.';

/** A share of a PTZ range, 0.01 to 1 (`ptz.view_pan_share`, `ptz.view_tilt_share`). */
const share = (value: SettingData) =>
  typeof value === 'number' && Number.isFinite(value) && value >= 0.01 && value <= 1
    ? null
    : 'Must be a number between 0.01 and 1.';

const oneOf = (allowed: readonly string[]) => (value: SettingData) =>
  typeof value === 'string' && allowed.includes(value) ? null : 'Not one of the allowed values.';

const onOff = (value: SettingData) => (typeof value === 'boolean' ? null : 'Must be on or off.');

/** A time of day, `HH:MM` on the 24-hour clock (`analysis.overnight_from`, `_to`). */
const clockTime = (value: SettingData) =>
  typeof value === 'string' && /^([01]\d|2[0-3]):[0-5]\d$/.test(value)
    ? null
    : 'Must be a time of day as HH:MM.';

/** A number from `min` to `max`, whole when `whole` (the detection settings' limits, `SettingLimits`). */
const between =
  (min: number, max: number, whole: boolean, unit = '') =>
  (value: SettingData) =>
    typeof value === 'number' &&
    Number.isFinite(value) &&
    (!whole || Number.isInteger(value)) &&
    value >= min &&
    value <= max
      ? null
      : `Must be ${whole ? 'a whole number' : 'a number'} from ${min} to ${max}${unit}.`;

const DETECTOR_LABELS = ['person', 'vehicle', 'animal'];

const detectorLabels = (value: SettingData) =>
  Array.isArray(value) &&
  value.every((label) => typeof label === 'string' && DETECTOR_LABELS.includes(label)) &&
  new Set(value).size === value.length
    ? null
    : 'Must be a list of person, vehicle and animal.';

/** A plate format's id (the server's `SettingsValidator.FormatIds`): two lower-case letters, then hyphenated parts. */
const FORMAT_ID = /^([a-z]{2}|own)(-[a-z0-9]+)+$/;

/**
 * `plates.formats`: at most 64 format ids (every one the formats file may hold and every own one), each once and at most 32 long;
 * empty is allowed (every read is of unknown format).
 */
const plateFormats = (value: SettingData) => {
  if (!Array.isArray(value)) return 'Must be a list of format ids.';
  if (value.length > OWN_LIMITS.ranked) return `At most ${OWN_LIMITS.ranked} formats.`;
  if (!value.every((id) => typeof id === 'string' && id.length <= 32 && FORMAT_ID.test(id))) {
    return 'Must be a format id, such as ru-car.';
  }
  return new Set(value).size === value.length ? null : 'Each format may be listed once.';
};

/**
 * `plates.own_formats` (the server's `SettingsValidator.OwnPlateFormats`): at most 16, each an own
 * id and a name once, a script, sets and masks in the one syntax. The first thing wrong is said.
 */
const ownPlateFormats = (value: SettingData) => {
  if (!Array.isArray(value)) return 'Must be a list of plate formats.';
  if (value.length > OWN_LIMITS.formats)
    return `At most ${OWN_LIMITS.formats} formats of your own.`;
  const formats = ownFormatsOf(value);
  if (formats.length !== value.length)
    return 'Each format needs an id, a name, a script, a mask and sets.';
  const ids = new Set<string>();
  for (const format of formats) {
    if (!/^own(-[a-z0-9]+)+$/.test(format.id) || format.id.length > 32)
      return 'Must be an own format id: own-, then lower-case letters and digits.';
    if (ids.has(format.id)) return 'Each format may be listed once.';
    ids.add(format.id);
    if (!(SCRIPTS as readonly string[]).includes(format.script))
      return `Must be one of ${SCRIPTS.join(', ')}.`;
    const problems = problemsOf(format, formats);
    if (problems.name === 'taken') return 'Another format of your own has this name.';
    if (Object.keys(problems).length > 0)
      return `${format.name}: not a plate format the reader can use.`;
  }
  return null;
};

const WAKE_VALUES = ['always', 'motion', 'camera_events', 'sound'];

/** `detection.wake`: always alone, or a set of motion, camera_events and sound, each once, with at least one (the server's rule). */
const detectorWake = (value: SettingData) => {
  if (
    !Array.isArray(value) ||
    !value.every((one) => typeof one === 'string' && WAKE_VALUES.includes(one)) ||
    new Set(value).size !== value.length
  ) {
    return 'Must be a list of always, motion, camera_events or sound, each once.';
  }
  if (value.length === 0)
    return 'Must have at least one of always, motion, camera_events and sound.';
  if (value.includes('always') && value.length > 1) {
    return 'Always wakes the detector by itself: it cannot be listed with motion, camera_events or sound.';
  }
  return null;
};

const modelName = (value: SettingData) =>
  typeof value === 'string' && /^[A-Za-z0-9._-]{1,64}$/.test(value)
    ? null
    : 'Must be the name of a model: 1 to 64 letters, digits, dots, dashes or underscores.';

const bytesAtLeast = (min: number, unit: string) => (value: SettingData) =>
  isInteger(value) && value >= min ? null : `Must be at least ${min} ${unit}.`;

/** The catalog, in the server's order. */
export const MOCK_SETTINGS: readonly MockSetting[] = [
  {
    path: 'detection.enabled',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['detection.enabled'] ?? null,
    unit: 'on/off',
    description:
      "Look for people, vehicles and animals in the camera's sub stream; off unless switched on.",
    check: onOff,
  },
  {
    path: 'detection.wake',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['detection.wake'] ?? null,
    unit: 'wake',
    description:
      "What wakes the detector: always (it runs at the frame-rate cap all the time, the full cost), or any of motion (Bullseye looks for motion in the sub stream), camera_events (the camera's own motion and object events) and sound (the camera's audio alarm), at least one.",
    check: detectorWake,
  },
  {
    path: 'detection.motion_sensitivity',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['detection.motion_sensitivity'] ?? null,
    unit: 'sensitivity',
    description:
      'How little change in the picture counts as motion for Bullseye, 1 to 100; higher finds smaller changes.',
    check: between(1, 100, true),
  },
  {
    path: 'detection.motion_event_sensitivity',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['detection.motion_event_sensitivity'] ?? null,
    unit: 'sensitivity',
    description:
      'How little change in the picture Bullseye keeps as a motion event of its own, 1 to 100; higher finds smaller changes. Motion sensitivity decides what wakes the detector; this decides what is kept as a motion event.',
    check: between(1, 100, true),
  },
  {
    path: 'detection.rate_fps',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['detection.rate_fps'] ?? null,
    unit: 'frames per second',
    description: 'The most frames a second the detector looks at on this camera, 1 to 10.',
    check: between(1, 10, true),
  },
  {
    path: 'detection.labels',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['detection.labels'] ?? null,
    unit: 'labels',
    description:
      'What the detector reports: any of person, vehicle and animal. An empty list reports nothing, so only motion is recorded.',
    check: detectorLabels,
  },
  {
    path: 'detection.min_score',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['detection.min_score'] ?? null,
    unit: 'score',
    description: 'How sure the detector must be before it reports an object, 0.3 to 0.85.',
    check: between(0.3, 0.85, false),
  },
  {
    path: 'detection.min_box_height',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['detection.min_box_height'] ?? null,
    unit: 'percent',
    description:
      "Objects shorter than this share of the picture's height are ignored, 0 to 30 percent; insects at the infrared lights at night are the usual reason to raise it.",
    check: between(0, 30, false, " percent of the picture's height"),
  },
  {
    path: 'detection.motion_lookback_seconds',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['detection.motion_lookback_seconds'] ?? null,
    unit: 'seconds',
    description:
      'When motion the server finds itself wakes the detector, it also looks at the frames of this many seconds before, so a fast object half across the picture before motion built up is still found. 0 to 3; 0 is off.',
    check: between(0, 3, false, ' seconds'),
  },
  {
    path: 'detection.recheck_skipped',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['detection.recheck_skipped'] ?? null,
    unit: 'on/off',
    description:
      'When the detector is too busy for some frames, look at those moments again later from the recording, alongside the live cameras and slowing down whenever live frames would be skipped for it. What this finds is marked as found later: it never notifies, fires a rule or keeps footage. Costs about 14 seconds of detector time per skipped minute on a fast PC, more on a small server.',
    check: onOff,
  },
  {
    path: 'detection.ptz_away_alerts',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['detection.ptz_away_alerts'] ?? null,
    unit: 'on/off',
    description:
      'While a PTZ camera is away from its home position its zones pause; when on, an alert label anywhere in the picture alerts instead.',
    check: onOff,
  },
  {
    path: 'detection.model',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['detection.model'] ?? null,
    unit: 'model name',
    description:
      'The detector model, by its name in the model registry. A change ends the objects being followed and loads the new model; stored objects keep theirs.',
    check: modelName,
  },
  {
    path: 'recording.mode',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['recording.mode'] ?? null,
    unit: 'mode',
    description: 'Always, Events only or Never.',
    check: oneOf(['always', 'events_only', 'never']),
  },
  {
    path: 'recording.streams',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['recording.streams'] ?? null,
    unit: 'streams',
    description: 'Record main, sub or both.',
    check: oneOf(['main', 'sub', 'both']),
  },
  {
    path: 'recording.audio',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['recording.audio'] ?? null,
    unit: 'on/off',
    description: 'Record audio.',
    check: onOff,
  },
  {
    path: 'recording.audio_retention_days',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['recording.audio_retention_days'] ?? null,
    optional: true,
    unit: 'days',
    description:
      "Removes the sound from older footage and keeps its picture: past this many days a segment's audio is overwritten in place. At most the video's retention; unset means the video's retention.",
    check: days,
  },
  {
    path: VIDEO_CODEC_PATH,
    levels: BOTH,
    fallback: SETTING_DEFAULTS[VIDEO_CODEC_PATH] ?? null,
    unit: 'codecs',
    description:
      'The video codecs wanted of the camera, most wanted first: any of H265, H264 and MJPEG. At adoption and at each refresh of its audio, each stream is set to the first one it offers. Empty leaves the camera as it is.',
    check: (value) => codecListProblem(value, VIDEO_CODECS),
  },
  {
    path: AUDIO_CODEC_PATH,
    levels: BOTH,
    fallback: SETTING_DEFAULTS[AUDIO_CODEC_PATH] ?? null,
    unit: 'codecs',
    description:
      'The audio codecs wanted of the camera, most wanted first: any of AAC, G711 and G726. At adoption and at each refresh of its audio, each stream whose audio is on is set to the first one it offers; audio is never turned on. Empty leaves the camera as it is.',
    check: (value) => codecListProblem(value, AUDIO_CODECS),
  },
  {
    path: 'audio.talk_volume',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['audio.talk_volume'] ?? null,
    unit: 'percent',
    description:
      "How loud your voice reaches the camera's speaker, 1 to 100 percent of what the browser captured. Lower it for a speaker that is too loud.",
    check: percent,
  },
  {
    path: 'recording.segment_length',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['recording.segment_length'] ?? null,
    unit: 'seconds',
    description: 'Seconds per segment file.',
    check: seconds(2, 600),
  },
  {
    path: 'events.pre_roll',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['events.pre_roll'] ?? null,
    unit: 'seconds',
    description: 'Kept before an event starts.',
    check: seconds(0, 600),
  },
  {
    path: 'events.post_roll',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['events.post_roll'] ?? null,
    unit: 'seconds',
    description: 'Kept after an event ends.',
    check: seconds(0, 600),
  },
  {
    path: 'events.hold_window',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['events.hold_window'] ?? null,
    unit: 'seconds',
    description: 'How long footage outside events is kept in Events only, 2 minutes to 24 hours.',
    check: seconds(120, 86_400),
  },
  {
    path: 'events.max_duration',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['events.max_duration'] ?? null,
    unit: 'seconds',
    description:
      "The longest a camera event stays open; the camera's own end time is used when it comes earlier.",
    check: seconds(5, 7200),
  },
  {
    path: 'retention.total_days',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.total_days'] ?? null,
    unit: 'days',
    description: 'How long anything recorded is kept.',
    check: days,
  },
  {
    path: 'retention.tiered',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.tiered'] ?? null,
    unit: 'on/off',
    description: 'Keep high quality for fewer days than low quality.',
    check: onOff,
  },
  {
    path: 'retention.high_quality_days',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.high_quality_days'] ?? null,
    unit: 'days',
    description: 'How long the main stream is kept when tiered; at most the total days.',
    check: days,
  },
  {
    path: 'storage.space_limit_percent',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['storage.space_limit_percent'] ?? null,
    unit: 'percent',
    description: 'Space limit as a share of the recordings volume; 1 to 100.',
    check: percent,
  },
  {
    path: 'storage.space_limit_bytes',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['storage.space_limit_bytes'] ?? null,
    optional: true,
    unit: 'bytes',
    description: 'Space limit in bytes; when set, replaces the percent.',
    check: bytesAtLeast(1, 'bytes'),
  },
  {
    path: 'storage.write_queue_budget_bytes',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['storage.write_queue_budget_bytes'] ?? null,
    optional: true,
    unit: 'bytes',
    description:
      'Memory shared by all write queues, at least 64 MiB when set; unset means 1/16 of RAM, at least 64 MiB.',
    check: bytesAtLeast(64 * MIB, 'bytes'),
  },
  {
    path: 'storage.slow_disk_priority',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['storage.slow_disk_priority'] ?? null,
    unit: 'priority',
    description: 'Which stream keeps its queue when the disk is too slow.',
    check: oneOf(['protect_low_quality', 'protect_high_quality', 'equal']),
  },
  {
    path: 'storage.locked_share_warning_percent',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['storage.locked_share_warning_percent'] ?? null,
    unit: 'percent',
    description: 'Warn when locked clips pass this share of the space limit; 1 to 100.',
    check: percent,
  },
  {
    path: 'streams.main.silence_timeout',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['streams.main.silence_timeout'] ?? null,
    unit: 'seconds',
    description: 'Silence on the main stream before its session is restarted.',
    check: seconds(1, 3600),
  },
  {
    path: 'streams.sub.silence_timeout',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['streams.sub.silence_timeout'] ?? null,
    unit: 'seconds',
    description: 'Silence on the sub stream before its session is restarted.',
    check: seconds(1, 3600),
  },
  {
    path: 'system.log_rules',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['system.log_rules'] ?? null,
    unit: 'rules',
    description: 'Minimum log level by component or by attribute.',
    check: () => null,
    refuse:
      'Log rules are not available yet; the log level is set when Bullseye starts (BULLSEYE_LOG_LEVEL).',
  },
  {
    path: 'privacy.jurisdiction',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['privacy.jurisdiction'] ?? null,
    unit: 'preset',
    description: 'Jurisdiction preset that suggests starting values; "none" for no preset.',
    check: (value) =>
      typeof value === 'string' && value.trim() === value && value !== '' && value.length <= 64
        ? null
        : 'Must be a preset\'s name of at most 64 characters, without surrounding whitespace; "none" for no preset.',
  },
  {
    path: 'analysis.face_recognition',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['analysis.face_recognition'] ?? null,
    unit: 'on/off',
    description: 'Recognize faces; off unless switched on.',
    check: onOff,
  },
  {
    path: 'analysis.unknown_face_days',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['analysis.unknown_face_days'] ?? null,
    unit: 'days',
    description: 'How long faces of unknown people are kept: 0 discards at once, or indefinitely.',
    check: (value) =>
      value === 'indefinite' || (isInteger(value) && value >= 0)
        ? null
        : 'Must be 0 or more days, or indefinite.',
  },
  {
    path: 'cameras.tls_trust',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['cameras.tls_trust'] ?? null,
    unit: 'trust',
    description:
      "How a camera's HTTPS certificate is trusted: on first use, after you check its fingerprint, or only when the server trusts it already.",
    check: oneOf(['trust_on_first_use', 'require_trusted']),
  },
  {
    path: 'discovery.multicast',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['discovery.multicast'] ?? null,
    unit: 'on/off',
    description: 'Look for cameras with WS-Discovery multicast when Add camera opens.',
    check: onOff,
  },
  {
    path: 'discovery.network_scan',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['discovery.network_scan'] ?? null,
    unit: 'on/off',
    description: 'Also scan the network for cameras when Add camera opens.',
    check: onOff,
  },
  {
    path: 'discovery.network_scan_range',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['discovery.network_scan_range'] ?? null,
    unit: 'network',
    description:
      "The private network the scan covers, at most a /16, or several separated by commas; empty means the server's own network.",
    check: (value) =>
      value === '' || (typeof value === 'string' && isScanRange(value))
        ? null
        : NETWORK_SCAN_RANGE_RULE,
  },
  {
    path: 'retention.strategy',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['retention.strategy'] ?? null,
    unit: 'strategy',
    description:
      "How footage ages out: automatically by space (the server shares the disk by each camera's bitrate), or after a fixed number of days.",
    check: oneOf(['space', 'days']),
  },
  {
    path: 'retention.high_quality_share',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.high_quality_share'] ?? null,
    unit: 'percent',
    description:
      "Automatic retention: the share of a camera's space kept for the main stream, 10 to 90; the rest keeps the sub stream longer.",
    check: (value) =>
      isInteger(value) && value >= 10 && value <= 90 ? null : 'Must be between 10 and 90 percent.',
  },
  {
    path: 'retention.max_days',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.max_days'] ?? null,
    optional: true,
    unit: 'days',
    description:
      'Automatic retention: never keep footage longer than this, whatever the space; 1 to 3650, unset means no cap.',
    check: (value) =>
      isInteger(value) && value >= 1 && value <= MAX_CAP_DAYS
        ? null
        : `Must be between 1 and ${MAX_CAP_DAYS} days.`,
  },
  {
    path: 'retention.cap_regular_hq',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.cap_regular_hq'] ?? null,
    optional: true,
    unit: 'hours',
    description:
      "Regular footage of the main stream is removed once it is older than this, even while there is room. Regular footage is every main stream segment the event footage mode does not keep apart: with the mode off, or keeping only the sub stream's events, that includes footage a kept event overlaps. Read under either strategy: it only shortens what the age limit or the main stream's days keep. It can shorten event footage the mode keeps, but never below that footage's own rule: its event days in days mode, its stream's days without this cap in share mode, or the age limit under automatic retention, each shortened only by the event cap. 1 to 87600 hours (3650 days); unset means no cap.",
    check: capHours,
  },
  {
    path: 'retention.cap_regular_lq',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.cap_regular_lq'] ?? null,
    optional: true,
    unit: 'hours',
    description:
      "Regular footage of the sub stream is removed once it is older than this, even while there is room. Regular footage is every sub stream segment the event footage mode does not keep apart: with the mode off, or keeping only the main stream's events, that includes footage a kept event overlaps. Read under either strategy: it only shortens what the age limit or the total days keep. It can shorten event footage the mode keeps, but never below that footage's own rule: its event days in days mode, its stream's days without this cap in share mode, or the age limit under automatic retention, each shortened only by the event cap. 1 to 87600 hours (3650 days); unset means no cap.",
    check: capHours,
  },
  {
    path: 'retention.cap_event_hq',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.cap_event_hq'] ?? null,
    optional: true,
    unit: 'hours',
    description:
      "Event footage of the main stream is removed once it is older than this, even while there is room. Read under either strategy, and only while the event footage mode keeps the main stream's events. Event footage always lives at least as long as the main stream's regular footage, so this shortens only how much longer events are kept. 1 to 87600 hours (3650 days); unset means no cap.",
    check: capHours,
  },
  {
    path: 'retention.cap_event_lq',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.cap_event_lq'] ?? null,
    optional: true,
    unit: 'hours',
    description:
      "Event footage of the sub stream is removed once it is older than this, even while there is room. Read under either strategy, and only while the event footage mode keeps the sub stream's events. Event footage always lives at least as long as the sub stream's regular footage, so this shortens only how much longer events are kept. 1 to 87600 hours (3650 days); unset means no cap.",
    check: capHours,
  },
  {
    path: 'retention.event_mode',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.event_mode'] ?? null,
    unit: 'mode',
    description:
      'How event footage is kept, under either strategy: off (it ages like any other footage), days (each stream for its own number of days) or share (at most a share of the space for recordings).',
    check: oneOf(['off', 'days', 'share']),
  },
  ...(['retention.event_hq_days', 'retention.event_lq_days'] as const).map((path) => ({
    path,
    levels: BOTH,
    fallback: SETTING_DEFAULTS[path] ?? null,
    unit: 'days',
    description:
      'Event footage in days mode: how long the stream keeps its event footage, 1 to 3650.',
    check: (value: SettingData) =>
      isInteger(value) && value >= 1 && value <= MAX_CAP_DAYS
        ? null
        : `Must be between 1 and ${MAX_CAP_DAYS} days.`,
  })),
  {
    path: 'retention.event_space_percent',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.event_space_percent'] ?? null,
    unit: 'percent',
    description:
      'Event footage in share mode: the most of the space for recordings event footage may take, 1 to 90.',
    check: (value) =>
      isInteger(value) && value >= 1 && value <= 90 ? null : 'Must be between 1 and 90 percent.',
  },
  {
    path: 'retention.event_quality',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.event_quality'] ?? null,
    unit: 'quality',
    description: 'Which event footage the mode keeps: split (both streams), hq or lq.',
    check: oneOf(['split', 'hq', 'lq']),
  },
  {
    path: 'retention.event_quality_own',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.event_quality_own'] ?? null,
    unit: 'on/off',
    description:
      'Event footage in share mode, both streams: on splits the share by the event high quality share.',
    check: onOff,
  },
  {
    path: 'retention.event_hq_share',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.event_hq_share'] ?? null,
    unit: 'percent',
    description:
      'Event footage in share mode with its own split: the part of the share for the main stream, 10 to 90.',
    check: (value) =>
      isInteger(value) && value >= 10 && value <= 90 ? null : 'Must be between 10 and 90 percent.',
  },
  {
    path: 'retention.camera_sharing',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['retention.camera_sharing'] ?? null,
    unit: 'sharing',
    description:
      'Automatic retention: how the disk is shared between cameras. equal_time gives every camera the same number of days (busy cameras get more disk); equal_space gives every camera the same space.',
    check: oneOf(['equal_time', 'equal_space']),
  },
  {
    path: 'retention.quality_split',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['retention.quality_split'] ?? null,
    unit: 'split',
    description:
      "Automatic retention: what the high quality share divides. time keeps high quality for that part of the history; space gives that part of the camera's space to high quality.",
    check: oneOf(['time', 'space']),
  },
  {
    path: 'liveview.seamless_tiles',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['liveview.seamless_tiles'] ?? null,
    unit: 'on/off',
    description:
      'Live view tiles touch, with no gaps, rounded corners or padding, like a video wall.',
    check: onOff,
  },
  {
    path: 'liveview.quality',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['liveview.quality'] ?? null,
    unit: 'quality',
    description:
      'Which stream the live view plays: auto (sub in the grid, main in the large view), high (main everywhere) or low (sub everywhere).',
    check: oneOf(['auto', 'high', 'low']),
  },
  {
    path: 'liveview.labels',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['liveview.labels'] ?? null,
    unit: 'labels',
    description:
      'When a live picture shows the camera name and status: always, on hover (any status besides live always shows) or off (a problem still shows as a badge).',
    check: oneOf(['always', 'hover', 'off']),
  },
  {
    path: 'liveview.dim_when_catching_up',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['liveview.dim_when_catching_up'] ?? null,
    unit: 'on/off',
    description:
      'Dim the picture while a live picture is catching up or holding a frame; when off only the status label says so.',
    check: onOff,
  },
  {
    path: 'liveview.thumbnails_follow_playback',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['liveview.thumbnails_follow_playback'] ?? null,
    unit: 'on/off',
    description:
      'While the large view plays a recording, the small pictures beside it play the same moment of their own cameras; when off they stay live.',
    check: onOff,
  },
  {
    path: 'liveview.fit',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['liveview.fit'] ?? null,
    unit: 'fit',
    description:
      'How a picture fills its frame: contain (the whole picture, with bars), cover (fills the frame, cropped) or stretch (fills the frame, distorted).',
    check: oneOf(['contain', 'cover', 'stretch']),
  },
  {
    path: 'ptz.enabled',
    levels: CAMERA,
    fallback: SETTING_DEFAULTS['ptz.enabled'] ?? null,
    unit: 'on/off',
    description:
      'Set per camera only. Off makes a camera that reports PTZ count as fixed everywhere: no PTZ controls in Live, no autotrack, follow rules or move home, and its zones never pause as away. For a fixed camera that says it has PTZ. On unless switched off; a camera that reports no PTZ is fixed either way.',
    check: onOff,
  },
  {
    path: 'ptz.return_home_after',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['ptz.return_home_after'] ?? null,
    unit: 'seconds',
    description:
      'Seconds without control after which a PTZ camera goes home, 0 to 3600; 0 means never.',
    check: seconds(0, 3600),
  },
  {
    path: 'ptz.swap_axes',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['ptz.swap_axes'] ?? null,
    unit: 'on/off',
    description:
      'For a PTZ camera whose up and down move it left and right. Pan and tilt trade places. The server applies it before a move is sent.',
    check: onOff,
  },
  {
    path: 'ptz.invert_pan',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['ptz.invert_pan'] ?? null,
    unit: 'on/off',
    description:
      'For a PTZ camera that pans the wrong way: left and right trade places. The server applies it before a move is sent.',
    check: onOff,
  },
  {
    path: 'ptz.invert_tilt',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['ptz.invert_tilt'] ?? null,
    unit: 'on/off',
    description:
      'For a PTZ camera that tilts the wrong way: up and down trade places. The server applies it before a move is sent.',
    check: onOff,
  },
  {
    path: 'ptz.pad',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['ptz.pad'] ?? null,
    unit: 'pad',
    description:
      'The PTZ control: a joystick (drag to move) or buttons (up, down, left, right, zoom and home; a button moves the camera while it is held and stops it when let go).',
    check: oneOf(['joystick', 'buttons']),
  },
  {
    path: 'ptz.button_speed',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['ptz.button_speed'] ?? null,
    unit: 'speed',
    description:
      'How fast a held PTZ button moves the camera, 0.1 to 1; the joystick does not use it.',
    check: (value) =>
      typeof value === 'number' && Number.isFinite(value) && value >= 0.1 && value <= 1
        ? null
        : 'Must be a number between 0.1 and 1.',
  },
  {
    path: 'ptz.move_mode',
    levels: CAMERA,
    fallback: SETTING_DEFAULTS['ptz.move_mode'] ?? null,
    unit: 'mode',
    description:
      'Set per camera only, since it depends on the camera. How a click on the picture moves the camera: auto (the best the camera has; absolute once both view shares are measured by the calibration), fov (a move by a share of the view) or absolute (to a computed position). A camera with only continuous moves has no click to move; its pad still works. The buttons do not use it: they move the camera from the press to the release. The foundation of autotracking.',
    check: oneOf(['auto', 'fov', 'absolute']),
  },
  {
    path: 'ptz.view_pan_share',
    levels: CAMERA,
    fallback: SETTING_DEFAULTS['ptz.view_pan_share'] ?? null,
    unit: 'share',
    description:
      'Set per camera only, by the click-to-move calibration. The share of the absolute pan range the widest picture spans, 0.01 to 1; unset is the built-in 0.25. The absolute move mode uses it, and auto uses the absolute move once both shares are measured.',
    optional: true,
    check: share,
  },
  {
    path: 'ptz.view_tilt_share',
    levels: CAMERA,
    fallback: SETTING_DEFAULTS['ptz.view_tilt_share'] ?? null,
    unit: 'share',
    description:
      'Set per camera only, by the click-to-move calibration. The share of the absolute tilt range the widest picture spans, 0.01 to 1; unset is the built-in 0.15. The absolute move mode uses it, and auto uses the absolute move once both shares are measured.',
    optional: true,
    check: share,
  },
  {
    path: 'cameras.timestamps',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['cameras.timestamps'] ?? null,
    unit: 'clock',
    description:
      "Which clock a camera's footage follows: auto (the camera's own, corrected when it is found to run at the wrong rate), camera (always the camera's) or arrival (when the frames arrive).",
    check: oneOf(['auto', 'camera', 'arrival']),
  },
  {
    path: 'health.stream_down_after',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['health.stream_down_after'] ?? null,
    unit: 'seconds',
    description:
      'How long a stream sends no video before it counts as down, 10 to 3600; a camera whose streams are all down is offline. Replaces events.offline_after.',
    check: seconds(10, 3600),
  },
  {
    path: 'health.flap_count',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['health.flap_count'] ?? null,
    unit: 'count',
    description:
      "How many times a stream's connection may break off within the flapping window before the stream counts as flapping, 2 to 100.",
    check: between(2, 100, true),
  },
  {
    path: 'health.flap_window',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['health.flap_window'] ?? null,
    unit: 'seconds',
    description: 'The window the flapping count is taken over, 60 to 3600 seconds.',
    check: seconds(60, 3600),
  },
  {
    path: 'health.lost_minutes_per_hour',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['health.lost_minutes_per_hour'] ?? null,
    unit: 'minutes',
    description:
      'How many minutes of expected recording may be missing within a rolling hour before it is a problem, 1 to 59.',
    check: between(1, 59, true, ' minutes'),
  },
  {
    path: 'health.group_count',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['health.group_count'] ?? null,
    unit: 'count',
    description:
      'How many cameras going down together count as one network problem, 2 to 1000; half of all cameras when that is fewer, never below 2.',
    check: between(2, 1000, true),
  },
  {
    path: 'health.group_window',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['health.group_window'] ?? null,
    unit: 'seconds',
    description:
      "How close together cameras must go down to count as going down together, 10 to 600 seconds. A camera's own problem is told once this has passed without a group.",
    check: seconds(10, 600),
  },
  {
    path: 'health.merge_within',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['health.merge_within'] ?? null,
    unit: 'seconds',
    description:
      'A problem that clears and comes back within this long is the same problem, counted once more, 0 to 3600 seconds; it ends only once it has stayed clear this long.',
    check: seconds(0, 3600),
  },
  {
    path: 'notifications.break_time',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['notifications.break_time'] ?? null,
    unit: 'seconds',
    description:
      "After a push about a camera, the next push about it waits this long; what comes in between is counted into it. Tamper, Bullseye's own notices and critical notices are never held. 0 to 3600; 0 is off.",
    check: seconds(0, 3600),
  },
  {
    path: 'network.public_url',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['network.public_url'] ?? null,
    unit: 'address',
    description:
      'The address people outside your network open Bullseye by; share and invite links are built from it.',
    check: (value) => (isPublicUrl(value) ? null : PUBLIC_URL_RULE),
  },
  {
    path: 'logs.audit_days',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['logs.audit_days'] ?? null,
    unit: 'days',
    description: 'How long the audit log keeps who did what.',
    check: logDays(30),
  },
  {
    path: 'logs.event_days',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['logs.event_days'] ?? null,
    unit: 'days',
    description: 'How long the event log keeps events.',
    check: logDays(7),
  },
  {
    path: 'sessions.idle_limit',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['sessions.idle_limit'] ?? null,
    unit: 'seconds',
    description:
      'Sign out after inactivity: a session not used for this long ends; every use starts it again. 1 hour to 365 days, at most the longest session.',
    check: seconds(3600, 31_536_000),
  },
  {
    path: 'sessions.longest',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['sessions.longest'] ?? null,
    unit: 'seconds',
    description:
      'Longest session: a session ends this long after the sign-in, however much it is used. 1 hour to 365 days, at least the time of inactivity.',
    check: seconds(3600, 31_536_000),
  },
  {
    path: 'clock.sync',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['clock.sync'] ?? null,
    unit: 'choice',
    description:
      "How the server keeps a camera's clock right: set it from the server, point it at an NTP server, or leave it alone.",
    check: oneOf(['box', 'ntp', 'off']),
  },
  {
    path: 'clock.ntp_server',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['clock.ntp_server'] ?? null,
    unit: 'host name or address',
    description:
      'The NTP server cameras are pointed at, and the one Bullseye checks its own time against. Unset means Bullseye uses a public pool for its check and points no camera at it.',
    check: (value) => (isHostOrAddress(value) ? null : NTP_SERVER_RULE),
  },
  {
    path: 'time.zone',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['time.zone'] ?? null,
    unit: 'IANA name',
    description: 'The time zone the server shows times in and sets cameras to.',
    check: (value) => (isTimeZone(value) ? null : TIME_ZONE_RULE),
  },
  {
    path: 'time.clock_format',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['time.clock_format'] ?? null,
    unit: 'choice',
    description: 'Whether times show on a 24-hour or a 12-hour clock.',
    check: oneOf(['24h', '12h']),
  },
  {
    path: 'time.date_format',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['time.date_format'] ?? null,
    unit: 'choice',
    description: 'The order of day, month and year in dates.',
    check: oneOf(['dmy', 'mdy', 'ymd']),
  },
  // Licence plates (1f Task 2): the module's switch and the reader's two thresholds.
  {
    path: 'analysis.plates',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['analysis.plates'] ?? null,
    unit: 'on/off',
    description:
      "Read the licence plates of vehicles from the camera's recorded main stream; off unless switched on. It reads once its models are installed on Settings › Intelligence.",
    check: onOff,
  },
  {
    path: 'plates.min_confidence',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['plates.min_confidence'] ?? null,
    unit: 'score',
    description:
      'How sure the plate reader must be of a read before it can alert, 0.5 to 0.99. A read below it is kept as a low-confidence read and never alerts.',
    check: between(0.5, 0.99, false),
  },
  {
    path: 'plates.min_height',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['plates.min_height'] ?? null,
    unit: 'pixels',
    description:
      "Plates shorter than this many pixels on the main stream's picture are not read, 8 to 200.",
    check: between(8, 200, true),
  },
  // The analysis budget (1f D6), as `SettingCatalog` describes it.
  {
    path: 'analysis.tier2_hourly_seconds',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['analysis.tier2_hourly_seconds'] ?? null,
    unit: 'seconds',
    description:
      "How many seconds of recorded-footage analysis (plates, faces) may run in any hour, 0 to 3600: globally Bullseye's total, on a camera that camera's share. Alerts are never held by it, only counted; other work waits for the next hour or the night.",
    check: between(0, 3600, true, ' seconds'),
  },
  {
    path: 'analysis.overnight_from',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['analysis.overnight_from'] ?? null,
    unit: 'HH:MM',
    description: "When the night's catch-up budget starts, in the server's time zone.",
    check: clockTime,
  },
  {
    path: 'analysis.overnight_to',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['analysis.overnight_to'] ?? null,
    unit: 'HH:MM',
    description:
      "When the night's catch-up budget ends, in the server's time zone; before the start means the next morning.",
    check: clockTime,
  },
  {
    path: 'analysis.overnight_seconds',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['analysis.overnight_seconds'] ?? null,
    unit: 'seconds',
    description:
      'How many seconds of held analysis work may run over the night, on top of the hourly cap, 0 to 86400.',
    check: between(0, 86_400, true, ' seconds'),
  },
  // Analysis replay (Task 6), as `SettingCatalog` describes it: global only.
  {
    path: 'analysis.replay_max_seconds',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['analysis.replay_max_seconds'] ?? null,
    unit: 'seconds',
    description:
      'The longest span of recording an analysis replay runs through detection again, 10 to 600 seconds. A longer span is refused.',
    check: between(10, 600, true, ' seconds'),
  },
  {
    path: 'analysis.replay_preroll_seconds',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['analysis.replay_preroll_seconds'] ?? null,
    unit: 'seconds',
    description:
      "How many seconds before the chosen span an analysis replay starts, so objects already in the picture are followed from the span's first frame, 0 to 30. Never shown and not counted against the longest span.",
    check: between(0, 30, true, ' seconds'),
  },
  {
    path: 'analysis.replay_live_impact_percent',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['analysis.replay_live_impact_percent'] ?? null,
    unit: 'percent',
    description:
      'The most an analysis replay may slow live analysis, 1 to 100 percent of its pace. Enforced from a later release.',
    check: between(1, 100, true, ' percent'),
  },
  {
    path: 'plates.formats',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['plates.formats'] ?? null,
    unit: 'plate formats',
    description:
      'The plate formats reads are fitted to, first preferred: each read takes the one it fits best, and the order settles only near-ties, so a foreign plate is never forced into the first. A read that fits none is kept as unknown format and never alerts. Empty fits none.',
    check: plateFormats,
  },
  {
    path: 'plates.own_formats',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['plates.own_formats'] ?? null,
    unit: 'own plate formats',
    description:
      "Plate formats of your own, for plates no listed country has: each a name, its letters in its script and a mask (a set's letter for one of its letters, 9 for a digit, ? after either when it may be left out, spaces and dashes as on the plate). Each joins the plate formats list, where it is switched on and ranked.",
    check: ownPlateFormats,
  },
  {
    path: 'playback.event_lead_in',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['playback.event_lead_in'] ?? null,
    unit: 'seconds',
    description:
      "Opening an event plays from this many seconds before it starts, for everyone: a mark, a detection, a picture, an alert or a search result. A clip or an export keeps the camera's pre-roll. 0 to 30.",
    check: seconds(0, 30),
  },
  // Face recognition (1h Task 2): the matcher's thresholds, the middle tier and the retention of
  // face vectors of people who are not enrolled.
  {
    path: 'faces.match_threshold',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['faces.match_threshold'] ?? null,
    unit: 'score',
    description:
      'How close a face must be to an enrolled person to name them, 0.2 to 0.99. Below it the face stays unknown. The starting value is provisional until an administrator accepts one calibrated from reviewed matches.',
    check: between(0.2, 0.99, false),
  },
  {
    path: 'faces.min_size',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['faces.min_size'] ?? null,
    unit: 'pixels',
    description:
      "Faces shorter than this many pixels on the main stream's picture never name or suggest anyone, 16 to 400. The middle tier may still use them to link a person's track.",
    check: between(16, 400, true),
  },
  {
    path: 'faces.middle_tier',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['faces.middle_tier'] ?? null,
    unit: 'mode',
    description:
      'Check the face crops of one track by body re-identification within that track. Small faces only link the track; they never name anyone. Needs the body re-ID model: auto (on for cameras whose main stream is 4 MP or less, when the model is installed), on or off.',
    check: oneOf(['auto', 'on', 'off']),
  },
  {
    path: 'analysis.face_embedding_days',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['analysis.face_embedding_days'] ?? null,
    unit: 'days',
    description:
      'How long face vectors of people who are not enrolled are kept, 0 to 3650 days: 0 keeps them as long as their objects.',
    check: between(0, 3650, true, ' days'),
  },
  {
    path: 'faces.list_cooldown',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['faces.list_cooldown'] ?? null,
    unit: 'seconds',
    description:
      'After a push about a person on a face list, the next push about that person on the same camera waits this long; what comes in between is counted into it. For a list without a break of its own, 0 to a day; 0 is off.',
    check: seconds(0, 86_400),
  },
  // 1h Task 9: a calibrated name is high this far above the threshold.
  {
    path: 'faces.high_margin',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['faces.high_margin'] ?? null,
    unit: 'score',
    description:
      'How far above the match threshold a face must score to be called a high-confidence match, 0.01 to 0.3. Below it a name is a likely match. Until the threshold is calibrated from reviewed matches, no match is called high.',
    check: between(0.01, 0.3, false),
  },
  // F7: weaker detections, an admin setting, off (owner: by default only what is most likely really there).
  {
    path: 'detection.keep_weak',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['detection.keep_weak'] ?? null,
    unit: 'on/off',
    description:
      "Also keep detections below a camera's least score (detection.min_score), down to the weak floor, marked weak. Every screen still shows only detections at or above the least score; only a filter whose label condition asks for a lower confidence finds weak ones. The camera's own detections are the same whether this is on or off.",
    check: onOff,
  },
  {
    path: 'detection.weak_floor',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['detection.weak_floor'] ?? null,
    unit: 'score',
    description:
      'With weaker detections kept, the least confidence a detection below the least score is kept at, 0.1 to 0.3.',
    check: between(0.1, 0.3, false),
  },
  {
    path: 'detection.weak_days',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['detection.weak_days'] ?? null,
    unit: 'days',
    description:
      "How long weak detections are kept, from 1 day to the event log's days (logs.event_days); they never count toward the event log's limit.",
    check: logDays(1),
  },
  {
    path: 'autotrack.enabled',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['autotrack.enabled'] ?? null,
    unit: 'on/off',
    description:
      'Lets a PTZ camera follow a person or a vehicle by itself, from a click on its live picture or from a filter. It also needs detection on for the camera, and a PTZ that moves by steps or continuously. Off unless switched on.',
    check: onOff,
  },
  {
    path: 'autotrack.move_mode',
    levels: CAMERA,
    fallback: SETTING_DEFAULTS['autotrack.move_mode'] ?? null,
    unit: 'mode',
    description:
      "Set per camera only, since it depends on the camera. How autotrack moves the camera: auto (continuous where the camera's response measurement found continuous moves with a table of speeds, else steps), steps (moves by an amount through the camera's move mode) or continuous (velocity moves; refused until the measurement found them).",
    check: oneOf(['auto', 'steps', 'continuous']),
  },
  {
    path: 'autotrack.aim',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['autotrack.aim'] ?? null,
    unit: 'aim',
    description:
      "Which part of the followed target the camera keeps in the picture: head_body (a person's head and body, the middle of anything else), centre (the middle of the box) or edges (the camera moves only when an edge of the box nears the edge of the picture, just enough to bring it back; a box too big to fit keeps a person's head, else the middle).",
    check: oneOf(['head_body', 'centre', 'edges']),
  },
  {
    path: 'autotrack.dead_zone',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['autotrack.dead_zone'] ?? null,
    unit: 'share',
    description:
      'How far from the middle of the picture, as a share of it, a followed target may be before the camera moves, 0.05 to 0.4.',
    check: (value) =>
      typeof value === 'number' && Number.isFinite(value) && value >= 0.05 && value <= 0.4
        ? null
        : 'Must be a number from 0.05 to 0.4 of the picture.',
  },
  {
    path: 'autotrack.lost_after',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['autotrack.lost_after'] ?? null,
    unit: 'seconds',
    description:
      'Seconds a followed target may be out of sight before the follow ends and the camera goes back to its return point, 1 to 60.',
    check: seconds(1, 60),
  },
  {
    path: 'autotrack.cooldown',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['autotrack.cooldown'] ?? null,
    unit: 'seconds',
    description:
      'After a follow ends, seconds before a filter may start the next one on the camera, counted once it is back at its return point, 0 to 600. A click to follow never waits for it.',
    check: seconds(0, 600),
  },
  {
    path: 'autotrack.max_duration',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['autotrack.max_duration'] ?? null,
    unit: 'seconds',
    description:
      'The longest a follow lasts before the camera goes back to its return point, 0 to 3600 seconds; 0 means no limit.',
    check: seconds(0, 3600),
  },
  {
    path: 'autotrack.return_preset',
    levels: CAMERA,
    fallback: SETTING_DEFAULTS['autotrack.return_preset'] ?? null,
    optional: true,
    unit: 'preset',
    description:
      "Set per camera only. The preset the camera goes back to when a followed target is lost, a follow reaches its longest or detection stops; unset is the camera's home. After Stop or when a person takes the camera, it stays where it is.",
    check: (value) =>
      typeof value === 'string' && /^(slot:.+|pos:.+)$/.test(value) && value.length <= 96
        ? null
        : "Must be the key of one of the camera's presets.",
  },
  {
    path: 'autotrack.zoom',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['autotrack.zoom'] ?? null,
    unit: 'on/off',
    description:
      "While following, zoom to keep the target's size in the picture. Off unless switched on.",
    check: onOff,
  },
  {
    path: 'autotrack.prefer_people',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['autotrack.prefer_people'] ?? null,
    unit: 'on/off',
    description:
      'When a filter starts follows and several objects match, follow a person first: a follow starts on a person before a vehicle, and a follow of a vehicle moves to a person who comes into view. On unless switched off. A click where boxes overlap picks the person either way.',
    check: onOff,
  },
  {
    path: 'autotrack.follow_everything',
    levels: CAMERA,
    fallback: SETTING_DEFAULTS['autotrack.follow_everything'] ?? null,
    unit: 'on/off',
    description:
      "Set per camera only. Follow automatically everything the camera detects, with no filter: any object starts a follow, a person first (autotrack.prefer_people), wherever it is in the picture. Chosen in the camera's Follow automatically, where it takes the place of a filter's rule. Off unless chosen.",
    check: onOff,
  },
  // Smart search (1g Task 2): the switch, the scenes' timing and change, the attribute confidence
  // and how long its vectors are kept.
  {
    path: 'analysis.smart_search',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['analysis.smart_search'] ?? null,
    unit: 'on/off',
    description:
      'Describe people, vehicles and scenes so they can be found by their colours or by a sentence; off unless switched on.',
    check: onOff,
  },
  {
    path: 'smart_search.scene_interval',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['smart_search.scene_interval'] ?? null,
    unit: 'seconds',
    description:
      'How long a picture may go undescribed: a whole picture is described this long after the last one, whatever made it, 60 to 3600 seconds; 0 turns this timer off (detections, motion and picture changes still describe it).',
    check: (value) => (value === 0 ? null : seconds(60, 3600)(value)),
  },
  {
    path: 'smart_search.scene_event_gap',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['smart_search.scene_event_gap'] ?? null,
    unit: 'seconds',
    description:
      'The least time between two pictures described for a detection, motion or a change of the picture, 0 to 600 seconds.',
    check: seconds(0, 600),
  },
  {
    path: 'smart_search.scene_change',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['smart_search.scene_change'] ?? null,
    unit: 'difference',
    description:
      'How much the picture must change, with no detection, to be described again: checked every 10 seconds against the last picture described, 1 to 255 of mean grey difference on a small copy of it, after both copies are brought to one brightness and contrast, so a change of light alone does not count; 0 is off.',
    check: between(0, 255, true),
  },
  {
    path: 'smart_search.min_confidence',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['smart_search.min_confidence'] ?? null,
    unit: 'score',
    description:
      'How sure a description must be to pass a filter, 0.2 to 0.99. A weaker one is kept but finds nothing. A starting value until it is measured.',
    check: between(0.2, 0.99, false),
  },
  {
    path: 'smart_search.vector_days',
    levels: BOTH,
    fallback: SETTING_DEFAULTS['smart_search.vector_days'] ?? null,
    unit: 'days',
    description:
      'How long descriptions are kept, 0 to 3650 days: 0 keeps them as long as their objects or footage.',
    check: between(0, 3650, true, ' days'),
  },
  {
    path: 'smart_search.model',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['smart_search.model'] ?? null,
    unit: 'model name',
    description:
      "The embedding model descriptions are made and searched with, by its name in the model library (its image and text models go together). Empty uses the first one installed in the library's order. Descriptions made with another model are found again only after a re-index.",
    check: (value) => (value === '' ? null : modelName(value)),
  },
  {
    path: 'updates.check',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['updates.check'] ?? null,
    unit: 'on/off',
    description:
      "Ask GitHub now and then whether a newer release is out. It reads the list of releases and the newest one's release.json, and sends nothing about this server but its version. Off: no request leaves the server for this.",
    check: onOff,
  },
  {
    path: 'updates.channel',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['updates.channel'] ?? null,
    unit: 'channel',
    description: 'Which releases are offered: stable (releases only) or beta (prereleases too).',
    check: oneOf(['stable', 'beta']),
  },
  {
    path: 'updates.check_interval',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['updates.check_interval'] ?? null,
    unit: 'seconds',
    description: 'How often the version check asks, 1 hour to 7 days.',
    check: between(3600, 604800, true, ' seconds'),
  },
  {
    path: 'updates.auto',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['updates.auto'] ?? null,
    unit: 'off, notify or install',
    description:
      'What Bullseye does about a new release. Notify (the default): admins are told it is out. Install: also installs it by itself, in the window, through the updater, once it has been out updates.min_age_days: only one Update now could install (same compose file, not breaking), on the chosen channel, never a version rolled back on this server. Off: admins are not told; an update runs only when an admin asks.',
    check: oneOf(['off', 'notify', 'install']),
  },
  {
    path: 'updates.window',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['updates.window'] ?? null,
    unit: 'HH:MM',
    description:
      "When automatic updates may start, in the server's time zone; the window lasts one hour, and one update is asked for at most in each.",
    check: clockTime,
  },
  {
    path: 'updates.min_age_days',
    levels: GLOBAL,
    fallback: SETTING_DEFAULTS['updates.min_age_days'] ?? null,
    unit: 'days',
    description:
      'How many days a release must have been out before automatic updates install it, 0 to 30. Update now never waits.',
    check: between(0, 30, true, ' days'),
  },
];

/** The server's words for a public address it would refuse (`SettingsValidator`), never repeating the value. */
const PUBLIC_URL_RULE =
  'Must be a full https:// address such as https://nvr.example, without a login, a query or a fragment; a path such as /bullseye is fine.';
const NTP_SERVER_RULE =
  'Must be a host name or an IP address, without a scheme, a port or a login.';
const TIME_ZONE_RULE =
  'Must be an IANA time zone name the system knows, such as Europe/Berlin or UTC.';

function logDays(min: number) {
  return (value: SettingData) =>
    isInteger(value) && value >= min && value <= 3650
      ? null
      : `Must be between ${min} and 3650 days.`;
}

function isPublicUrl(value: SettingData): boolean {
  if (typeof value !== 'string' || value.length === 0 || value.length > 2048) return false;
  if (/[\s?#]/.test(value) || value !== value.trim()) return false;
  try {
    const url = new URL(value);
    return (
      url.protocol === 'https:' && url.username === '' && url.password === '' && url.hostname !== ''
    );
  } catch {
    return false;
  }
}

function isHostOrAddress(value: SettingData): boolean {
  if (typeof value !== 'string' || value.length === 0 || value.length > 253) return false;
  if (value.includes(':')) return /^[0-9a-fA-F:]+$/.test(value);
  if (/^[\d.]+$/.test(value)) {
    const parts = value.split('.');
    return (
      parts.length === 4 && parts.every((part) => /^\d{1,3}$/.test(part) && Number(part) <= 255)
    );
  }
  return /^[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*$/.test(
    value,
  );
}

function isTimeZone(value: SettingData): boolean {
  if (typeof value !== 'string' || value.length === 0 || value.length > 64) return false;
  try {
    new Intl.DateTimeFormat('en', { timeZone: value });
    return true;
  } catch {
    return false;
  }
}

/** The server's words for a scan range it would not scan (`SettingsValidator.NetworkScanRangeRule`). */
export const NETWORK_SCAN_RANGE_RULE =
  "Give a local IPv4 network such as 192.0.2.0/24 (at most a /16), or several separated by commas, together at most 65536 addresses; or leave it empty for the server's own network.";

/** The most addresses a list of ranges covers, and the most ranges in it. */
export const SCAN_MAX_ADDRESSES = 65536;
export const SCAN_MAX_RANGES = 16;

/** The addresses of a private (or documentation) IPv4 network of /16 to /32 (an address alone is its /24), or null. */
function rangeSize(text: string): number | null {
  const match = /^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?:\/(\d{1,2}))?$/.exec(text);
  if (!match) return null;
  const parts = match.slice(1, 5).map(Number);
  const prefix = match[5] === undefined ? 24 : Number(match[5]);
  if (parts.some((part) => part > 255) || prefix < 16 || prefix > 32) return null;
  const size = 2 ** (32 - prefix);
  const first = parts.reduce((sum, part) => sum * 256 + part, 0);
  const base = first - (first % size);
  const local = (n: number) => {
    const [a, b, c] = [n >>> 24, (n >>> 16) & 255, (n >>> 8) & 255];
    return (
      a === 10 ||
      (a === 172 && b >= 16 && b <= 31) ||
      (a === 192 && (b === 168 || (b === 0 && c === 2))) ||
      (a === 198 && b === 51 && c === 100) ||
      (a === 203 && b === 0 && c === 113)
    );
  };
  // Judged at its first and last address, as the server does.
  return local(base) && local(base + size - 1) ? size : null;
}

/** A private IPv4 network, or a comma-separated list of them, as the scan takes it. */
export function isScanRange(text: string): boolean {
  const parts = text.split(',').map((part) => part.trim());
  if (parts.length > SCAN_MAX_RANGES || text.length > 256) return false;
  let total = 0;
  for (const part of new Set(parts)) {
    const size = rangeSize(part);
    if (size === null) return false;
    total += size;
  }
  return total <= SCAN_MAX_ADDRESSES;
}

const known = (path: string) =>
  MOCK_SETTINGS.find((setting) => setting.path === path) ?? eventRecordSetting(path);

/** The description every path of the event-recording family shares (`SettingCatalog.EventRecord`). */
export const EVENT_RECORD_DESCRIPTION =
  'Record events of this type. Off makes no event, no timeline mark and no notification; video recording goes on.';

/**
 * A path the server takes as a setting of the family: a camera source and an alarm type, or one of
 * Bullseye's own kinds. A camera's status reports are always recorded, so the server never lists
 * them and refuses to switch one off.
 */
function isSwitchablePath(path: string): boolean {
  const pair = parseEventRecordPath(path);
  return pair !== null && mockClassOf(pair.source, pair.kind) === 'alarm';
}

/**
 * A path of the event-recording family as a setting of the catalog, global and per camera: on
 * unless switched off, except the few types that start off (`eventRecordDefault`).
 */
function eventRecordSetting(path: string): MockSetting | undefined {
  return isSwitchablePath(path)
    ? {
        path,
        levels: BOTH,
        fallback: eventRecordDefault(path),
        unit: 'on/off',
        description: EVENT_RECORD_DESCRIPTION,
        check: onOff,
      }
    : undefined;
}

type Layer = Map<string, SettingData | null>;

interface Scope {
  layer: Layer;
  revision: number;
  unreadable: boolean;
}

export interface MockSettingsAnswer {
  status: 200 | 404 | 409 | 422;
  body?: Settings;
  problem?: 'changed' | 'unreadable' | 'not-found' | 'beyond-preset';
  errors?: FieldError[];
}

/** The privacy settings a jurisdiction preset suggests (`JurisdictionPresets.Paths`). */
const PRESET_PATHS = Object.keys(PRESET_LABELS);

/** One installation's settings. `hasCamera` says whether a device id exists. */
export function createMockSettings(
  hasCamera: (id: string) => boolean,
  /** Built-in defaults that differ from the server's, for a test that starts from another state. */
  defaults: Readonly<Record<string, SettingData | null>> = {},
  /** The kinds the event log holds of one camera, or of every camera when none is named (`EventStore.Kinds`). */
  kindsOf: (cameraId?: string) => readonly { source: string; kind: string }[] = () => [],
  /** A refusal the rest of the box makes of a value (a module's switch while it is not available yet), or null. */
  refuseValue: (path: string, value: SettingData) => string | null = () => null,
  /** The jurisdiction presets (`GET privacy/presets`), taken as the box takes them (1h D12). */
  presets: readonly PrivacyPreset[] = [],
) {
  const global: Scope = { layer: new Map(), revision: 1, unreadable: false };
  const cameras = new Map<string, Scope>();
  const cameraScope = (id: string): Scope => {
    let scope = cameras.get(id);
    if (!scope) {
      scope = { layer: new Map(), revision: 1, unreadable: false };
      cameras.set(id, scope);
    }
    return scope;
  };

  /** A value as it resolves for one camera (or for the global layer), and where it comes from. */
  function resolve(
    path: string,
    globalLayer: Layer,
    cameraLayer?: Layer,
  ): { value: SettingData | null; source: 'camera' | 'global' | 'default' } {
    if (cameraLayer?.has(path)) {
      return { value: cameraLayer.get(path) ?? null, source: 'camera' as const };
    }
    if (globalLayer.has(path)) {
      return { value: globalLayer.get(path) ?? null, source: 'global' as const };
    }
    // Bullseye's motion starts off (`EventRecordPaths.DefaultOf`).
    if (path === SERVER_MOTION_PATH) {
      return { value: eventRecordDefault(path), source: 'default' as const };
    }
    return {
      value: Object.hasOwn(defaults, path)
        ? (defaults[path] ?? null)
        : (known(path)?.fallback ?? null),
      source: 'default' as const,
    };
  }

  function answer(level: Level, cameraId?: string): Settings {
    const scope = cameraId ? cameraScope(cameraId) : global;
    // The event-recording family: each kind the camera (any camera, globally) has sent, each kind a layer here
    // switches, and Bullseye's own kinds: its motion and each label the scope's detector looks for.
    const labels = resolve(
      'detection.labels',
      global.layer,
      cameraId ? scope.layer : undefined,
    ).value;
    const recorded = [
      ...new Set([
        ...kindsOf(cameraId).map(({ source, kind }) => `events.record.${source}.${kind}`),
        ...global.layer.keys(),
        ...(cameraId ? scope.layer.keys() : []),
        SERVER_MOTION_PATH,
        ...(Array.isArray(labels) ? labels : []).flatMap((label) =>
          typeof label === 'string' ? [eventRecordPath(SERVER_ANALYTICS, label)] : [],
        ),
      ]),
    ]
      .filter(isSwitchablePath)
      .sort();
    return {
      values: [
        ...MOCK_SETTINGS.filter((setting) => setting.levels.includes(level)),
        ...recorded.flatMap((path) => eventRecordSetting(path) ?? []),
      ].map(({ path, unit, description }) => ({
        path,
        ...resolve(path, global.layer, cameraId ? scope.layer : undefined),
        unit,
        description,
      })),
      revision: scope.revision,
      unreadable: scope.unreadable,
    };
  }

  /** High-quality days above the total days, for the layers as they would be. */
  function tierProblem(globalLayer: Layer, cameraLayer?: Layer): boolean {
    const value = (path: string) => resolve(path, globalLayer, cameraLayer).value;
    return value('retention.tiered') === true &&
      typeof value('retention.high_quality_days') === 'number' &&
      typeof value('retention.total_days') === 'number'
      ? Number(value('retention.high_quality_days')) > Number(value('retention.total_days'))
      : false;
  }
  const TIER: FieldError = {
    path: 'retention.high_quality_days',
    message: 'The high-quality days must not be more than the total days.',
  };
  const ownsTier = (layer: Layer) =>
    ['retention.tiered', 'retention.high_quality_days', 'retention.total_days'].some((path) =>
      layer.has(path),
    );

  function update(
    level: Level,
    request: UpdateSettingsRequest,
    cameraId?: string,
  ): MockSettingsAnswer {
    if (cameraId !== undefined && !hasCamera(cameraId)) {
      return { status: 404, problem: 'not-found' };
    }
    const scope = cameraId ? cameraScope(cameraId) : global;
    const values = Object.entries(request.values ?? {});
    const inherit = request.inherit ?? [];
    if (request.revision !== undefined && request.revision !== scope.revision) {
      return { status: 409, problem: 'changed' };
    }
    if (scope.unreadable && request.discardUnreadable !== true) {
      return { status: 409, problem: 'unreadable' };
    }

    const where = level === 'camera' ? 'a camera' : 'the global level';
    const errors: FieldError[] = [
      ...values.flatMap(([path, value]): FieldError[] => {
        const setting = known(path);
        if (!setting) return [{ path, message: 'Not a setting.' }];
        if (!setting.levels.includes(level)) {
          return [{ path, message: `This setting cannot be set on ${where}.` }];
        }
        if (inherit.includes(path)) {
          return [{ path, message: 'A setting cannot be set and inherited at once.' }];
        }
        if (value === null) {
          return setting.optional
            ? []
            : [{ path, message: 'This setting always has a value; inherit it instead.' }];
        }
        if (setting.refuse) return [{ path, message: setting.refuse }];
        const message = setting.check(value) ?? refuseValue(path, value);
        return message ? [{ path, message }] : [];
      }),
      ...inherit
        .filter((path) => !known(path))
        .map((path) => ({ path, message: 'Not a setting.' })),
    ];
    if (errors.length > 0) return { status: 422, errors };

    // The layer as it would be, then the rules between settings over the whole installation.
    const next: Layer = new Map(scope.layer);
    for (const [path, value] of values) {
      // The server stores a public address without its trailing slash.
      next.set(
        path,
        path === 'network.public_url' && typeof value === 'string'
          ? value.replace(/\/+$/, '')
          : value,
      );
    }
    for (const path of inherit) next.delete(path);
    const between: FieldError[] = [];
    if (level === 'camera') {
      if (tierProblem(global.layer, next)) between.push({ ...TIER, cameraId: null });
    } else {
      const globalAlone = tierProblem(next);
      if (globalAlone) between.push({ ...TIER, cameraId: null });
      for (const [id, camera] of cameras) {
        // A camera that only inherits the global contradiction is not reported again.
        if (globalAlone && !ownsTier(camera.layer)) continue;
        if (tierProblem(next, camera.layer) && !tierProblem(global.layer, camera.layer)) {
          between.push({ ...TIER, cameraId: id });
        }
      }
    }
    if (between.length > 0) return { status: 422, errors: between };

    // The jurisdiction preset (1h D12): choosing one sets each privacy value still at its starting
    // value (the previous preset's, or the built-in one), unless the request sets it; a value taken
    // beyond the preset in force is refused until confirmed. What was beyond already holds nothing up.
    const presetOf = (id: SettingData | null) => presets.find((preset) => preset.id === id);
    const presetValue = (preset: PrivacyPreset, path: string) =>
      preset.values.find((one) => one.path === path)?.value ?? null;
    if (level === 'global' && next.has('privacy.jurisdiction')) {
      const from = presetOf(resolve('privacy.jurisdiction', global.layer).value);
      const to = presetOf(next.get('privacy.jurisdiction') ?? null);
      for (const path of to ? PRESET_PATHS : []) {
        if (!to || inherit.includes(path) || values.some(([sent]) => sent === path)) continue;
        const starting = from
          ? presetValue(from, path)
          : Object.hasOwn(defaults, path)
            ? (defaults[path] ?? null)
            : (known(path)?.fallback ?? null);
        const now = resolve(path, global.layer).value;
        const wanted = presetValue(to, path);
        if (
          presetRank(path, now) === presetRank(path, starting) &&
          presetRank(path, now) !== presetRank(path, wanted)
        ) {
          next.set(path, wanted);
        }
      }
    }
    const inForce = presetOf(
      resolve('privacy.jurisdiction', level === 'global' ? next : global.layer).value,
    );
    if (inForce && request.confirmBeyondPreset !== true) {
      const was = (path: string) =>
        level === 'global'
          ? resolve(path, global.layer).value
          : resolve(path, global.layer, scope.layer).value;
      const will = (path: string) =>
        level === 'global' ? resolve(path, next).value : resolve(path, global.layer, next).value;
      const beyond = PRESET_PATHS.filter(
        (path) =>
          presetRank(path, will(path)) !== presetRank(path, was(path)) &&
          presetRank(path, will(path)) > presetRank(path, presetValue(inForce, path)),
      );
      if (beyond.length > 0) {
        return {
          status: 409,
          problem: 'beyond-preset',
          errors: beyond.map((path) => ({
            path,
            message: `Beyond the ${inForce.name} preset, which suggests ${presetWords(path, presetValue(inForce, path))}.`,
          })),
        };
      }
    }

    const before = JSON.stringify([...scope.layer]);
    scope.layer = next;
    if (scope.unreadable || JSON.stringify([...next]) !== before) scope.revision += 1;
    scope.unreadable = false;
    return { status: 200, body: answer(level, cameraId) };
  }

  return {
    getGlobal: () => answer('global'),
    updateGlobal: (request: UpdateSettingsRequest) => update('global', request),
    getCamera: (id: string): MockSettingsAnswer =>
      hasCamera(id)
        ? { status: 200, body: answer('camera', id) }
        : { status: 404, problem: 'not-found' },
    updateCamera: (id: string, request: UpdateSettingsRequest) => update('camera', request, id),
    /** A global value as it resolves (for health). */
    globalValue: (path: string) => resolve(path, global.layer).value,
    /** A value as it resolves for one camera: its own, else the global one, else the default. */
    cameraValue: (id: string, path: string) =>
      resolve(path, global.layer, cameras.get(id)?.layer).value,
    /** Marks a layer as holding unreadable parts until a save discards them. */
    corrupt: (cameraId?: string) => {
      (cameraId ? cameraScope(cameraId) : global).unreadable = true;
    },
    forget: (cameraId: string) => {
      cameras.delete(cameraId);
    },
  };
}
