import { areaHref } from '../../areas';
import { DETECTION, modulesDrawn } from '../../../modules/detection/detection';
import { TALK_INFO } from '../../../audio/talk/talkWords';
import { kindLabel } from '../../../events/eventWords';
import { parseEventRecordPath } from '../../../api/eventRecordPaths';
import { choiceText, describeValue, LONG_DURATION_UNITS } from '../fields';
import { DIM_INFO, FIT_INFO, FOLLOW_INFO, LABELS_INFO } from '../../liveOptions';
import { EVENT_LEAD_IN_INFO, EVENT_LEAD_IN_LABEL } from '../eventLeadInText';
import { TALK_VOLUME_INFO } from '../talkText';
import { WANTED_AUDIO_INFO, WANTED_VIDEO_INFO } from '../wantedText';
import {
  AUDIO_CODEC_PATH,
  AUDIO_CODECS,
  VIDEO_CODEC_PATH,
  VIDEO_CODECS,
} from '../../../api/wantedCodecs';
import {
  AGE_LIMIT_INFO,
  AUDIO_RETENTION_INFO,
  AUDIT_LOG_DAYS_INFO,
  BALANCE_INFO,
  EVENT_HQ_DAYS_INFO,
  EVENT_HQ_SHARE_INFO,
  EVENT_LQ_DAYS_INFO,
  EVENT_MODE_INFO,
  EVENT_QUALITY_INFO,
  EVENT_SPACE_INFO,
  EVENT_SPLIT_INFO,
  EVENT_LOG_DAYS_INFO,
  SHARING_INFO,
  SPLIT_INFO,
  STRATEGY_INFO,
} from '../retentionText';
import {
  BASE_PATH_INFO,
  CERT_ADDRESSES_INFO,
  HOSTNAMES_INFO,
  HOST_NAME_INFO,
  HTTP_PORT_INFO,
  HTTPS_PORT_INFO,
  PHONE_CERTIFICATE_INFO,
  PROXY_INFO,
  PUBLIC_ADDRESS_INFO,
  TRUSTED_PROXIES_INFO,
} from '../networkText';
import {
  DETECTION_LABELS,
  DETECTOR_LABEL_CHOICES,
  LABELS_INFO as DETECTOR_LABELS_INFO,
  MODEL_LABEL,
  MODEL_PATH,
  RATE_INFO,
} from '../DetectionSettings';
import { english } from '../../../i18n/generated/english';
import type { ModuleInfo } from '../../../api/types';
import {
  moduleCardId,
  moduleSearch,
  parseModuleCardId,
  type ModuleCardId,
} from '../../../modules/search';
import type { SettingsScope } from '../useSettingsScope';
import { words } from './match';
import type { IndexedRow } from './rank';

/** What the index reads of a settings layer: the saved values only. */
export type SavedSettings = Pick<SettingsScope, 'stored'>;

/** The unit words of a session length (hours, days), as its unit choice draws them. */
const SESSION_UNIT_WORDS = LONG_DURATION_UNITS.map((unit) => unit.label);

/*
 * What the settings search finds: every row of the global settings pages, by the card it is in.
 * The labels, (i) texts and option words are the ones the pages draw. `settingsSearch.test.tsx`
 * renders every page, and every card alone, and fails when a row is drawn that is not here, is
 * here under another card, or is here with other words. What only the server knows (a setting's
 * own description, its saved value) is read from the settings when the index is built.
 */

/** The cards the search can show, in the order of the pages. */
export const CARD_IDS = [
  'general.theme',
  'general.talk',
  'general.liveview',
  'general.privacy',
  'recording.main',
  'recording.advanced',
  'storage.space',
  'storage.advanced',
  'retention.kept',
  'cameras.finding',
  'cameras.certificates',
  'cameras.ptz',
  'cameras.autotrack',
  'cameras.wanted',
  'intelligence.model',
  'intelligence.detection',
  'intelligence.budget',
  'intelligence.replay',
  'events.types',
  'time.box',
  'time.cameras',
  'network.facts',
  'network.public',
  'system.updates',
  'system.logs',
  'system.sessions',
  'notifications.device',
  'notifications.email',
  'notifications.delivery',
  'notifications.health',
  'notifications.mail',
  'notifications.pushes',
  'modes.autotrack',
] as const;

export type CardId = (typeof CARD_IDS)[number];

/** A card of the catalogue, or a card a module adds to a page (built from `GET modules`). */
export type SearchCardId = CardId | ModuleCardId;

export interface SearchCard {
  id: SearchCardId;
  /** The menu section ("Storage & Retention"), and its tab when it has tabs ("Storage"). */
  page: readonly string[];
  /** The card's own heading, when it has one ("Space"). */
  title: string | null;
  /** The page the card is on. */
  href: string;
  /** Only an administrator has the card (the page itself is for everyone). */
  adminOnly?: boolean;
}

const settings = areaHref('settings');

export const SEARCH_CARDS: Readonly<Record<CardId, SearchCard>> = {
  'general.theme': {
    id: 'general.theme',
    page: ['General'],
    title: null,
    href: `${settings}/general`,
  },
  'general.talk': {
    id: 'general.talk',
    page: ['General'],
    title: 'Talk',
    href: `${settings}/general`,
  },
  'general.liveview': {
    id: 'general.liveview',
    page: ['General'],
    title: 'Live view',
    href: `${settings}/general`,
  },
  'general.privacy': {
    id: 'general.privacy',
    page: ['General'],
    title: null,
    href: `${settings}/general`,
  },
  'recording.main': {
    id: 'recording.main',
    page: ['Recording'],
    title: null,
    href: `${settings}/recording`,
  },

  'events.types': {
    id: 'events.types',
    page: ['Events'],
    title: 'Event types',
    href: `${settings}/events`,
  },
  'recording.advanced': {
    id: 'recording.advanced',
    page: ['Recording'],
    title: 'Advanced',
    href: `${settings}/recording`,
  },
  'storage.space': {
    id: 'storage.space',
    page: ['Storage & Retention', 'Storage'],
    title: 'Space',
    href: `${settings}/storage/storage`,
  },
  'storage.advanced': {
    id: 'storage.advanced',
    page: ['Storage & Retention', 'Storage'],
    title: 'Advanced',
    href: `${settings}/storage/storage`,
  },
  'retention.kept': {
    id: 'retention.kept',
    page: ['Storage & Retention', 'Retention'],
    title: 'How long footage is kept',
    href: `${settings}/storage/retention`,
  },
  'cameras.finding': {
    id: 'cameras.finding',
    page: ['Cameras'],
    title: 'Finding cameras',
    href: `${settings}/cameras`,
  },
  'cameras.certificates': {
    id: 'cameras.certificates',
    page: ['Cameras'],
    title: 'Certificates',
    href: `${settings}/cameras`,
  },
  'cameras.ptz': {
    id: 'cameras.ptz',
    page: ['Cameras'],
    title: 'PTZ',
    href: `${settings}/cameras`,
  },
  'cameras.autotrack': {
    id: 'cameras.autotrack',
    page: ['Cameras'],
    title: english.core.autotrackSettings.title,
    href: `${settings}/cameras`,
  },
  'cameras.wanted': {
    id: 'cameras.wanted',
    page: ['Cameras'],
    title: 'Wanted camera settings',
    href: `${settings}/cameras`,
  },
  'intelligence.model': {
    id: 'intelligence.model',
    page: ['Intelligence', 'Models'],
    title: 'Models',
    href: `${settings}/intelligence/models`,
  },
  'intelligence.detection': {
    id: 'intelligence.detection',
    page: ['Intelligence', 'Detection'],
    title: 'Detection',
    href: `${settings}/intelligence/detection`,
  },
  'intelligence.budget': {
    id: 'intelligence.budget',
    page: ['Intelligence', 'Analysis budget'],
    title: english.core.tier2.budget.title,
    href: `${settings}/intelligence/budget`,
    adminOnly: true,
  },
  'intelligence.replay': {
    id: 'intelligence.replay',
    page: ['Intelligence', 'Detection'],
    title: english.core.analysisReplay.settings.title,
    href: `${settings}/intelligence/detection`,
    adminOnly: true,
  },
  'time.box': { id: 'time.box', page: ['Time'], title: 'Server time', href: `${settings}/time` },
  'time.cameras': {
    id: 'time.cameras',
    page: ['Time'],
    title: 'Cameras on time',
    href: `${settings}/time`,
  },
  'network.facts': {
    id: 'network.facts',
    page: ['Network'],
    title: null,
    href: `${settings}/network`,
  },
  'network.public': {
    id: 'network.public',
    page: ['Network'],
    title: 'Public address',
    href: `${settings}/network`,
  },
  'system.updates': {
    id: 'system.updates',
    page: ['System'],
    title: english.core.updates.title,
    href: `${settings}/system`,
  },
  'system.logs': { id: 'system.logs', page: ['System'], title: 'Logs', href: `${settings}/system` },
  'system.sessions': {
    id: 'system.sessions',
    page: ['System'],
    title: english.core.sessionLimits.title,
    href: `${settings}/system`,
  },
  'notifications.device': {
    id: 'notifications.device',
    page: ['Notifications'],
    title: 'This device',
    href: `${settings}/notifications`,
  },
  'notifications.email': {
    id: 'notifications.email',
    page: ['Notifications'],
    title: 'Your e-mail address',
    href: `${settings}/notifications`,
  },
  'notifications.delivery': {
    id: 'notifications.delivery',
    page: ['Notifications'],
    title: 'Channels for each level, quiet hours and pause all',
    href: `${settings}/notifications`,
  },
  'notifications.health': {
    id: 'notifications.health',
    page: ['Notifications'],
    title: 'Camera health',
    href: `${settings}/notifications`,
    adminOnly: true,
  },
  'notifications.mail': {
    id: 'notifications.mail',
    page: ['Notifications'],
    title: 'Mail server',
    href: `${settings}/notifications`,
    adminOnly: true,
  },
  'notifications.pushes': {
    id: 'notifications.pushes',
    page: ['Notifications'],
    title: 'Camera pushes',
    href: `${settings}/notifications`,
    adminOnly: true,
  },
  'modes.autotrack': {
    id: 'modes.autotrack',
    page: ['Modes'],
    title: english.core.modes.autotrackTitle,
    href: `${settings}/modes`,
    adminOnly: true,
  },
};

/** "Storage & Retention › Storage › Space": where a card is, as read. */
export const cardPlace = (card: SearchCard) =>
  [...card.page, ...(card.title ? [card.title] : [])].join(' › ');

/**
 * The `module` of a platform row drawn while any module of recorded footage (one that is not
 * detection) is on: the analysis budget (1f D6). It names no module.
 */
export const ANY_TIER2 = '*tier2';

export interface CatalogEntry {
  /** The row's setting path; `label:<label>` for a row that has none (it sets no server value). */
  key: string;
  card: SearchCardId;
  label: string;
  /** Labels of rows a choice in this row reveals, with the same setting ("Event days"). */
  revealed?: readonly string[];
  /** The (i) text the page gives the row; without it the row shows the server's description. */
  help?: string;
  /** The words of its choices: radios, segments, a checkbox's word. */
  options?: readonly string[];
  /** Hand-written words people may search with: synonyms, symptoms, other products' words. */
  keywords: readonly string[];
  /** Another setting the row also edits (the space limit's size). */
  alsoPaths?: readonly string[];
  /** The row that reveals this one: lit and focused too, since this row may not be drawn. */
  parent?: string;
  /** Shown only when this setting is listed by the server (a row that needs it to draw). */
  needs?: string;
  /** The row's choices come from the box (the AI host's model list), so the index cannot hold their words. */
  optionsFromBox?: true;
  /**
   * The module the row belongs to: while it is off the row is not drawn and a search
   * does not find it. A module's switch row is drawn while the box has the module, and found while it is on.
   * `ANY_TIER2`: the platform's row drawn while any module of recorded footage is on (the budget).
   */
  module?: string;
  /**
   * The key is a family's prefix and `*` (`events.record.*`): the page draws a row for each path of
   * it the server lists, labelled by its kind, and the index files each of them under this entry.
   */
  family?: true;
}

/** True when the entry is the one a drawn row of `key` belongs to: by its key, or as a path of its family. */
export const entryHolds = (entry: CatalogEntry, key: string) =>
  entry.family ? key.startsWith(entry.key.slice(0, -1)) || key === entry.key : entry.key === key;

/** The rows of the Talk card (this browser's microphone settings), by their labels. */
function talkEntries(): CatalogEntry[] {
  const talk = ['talk', 'hold to talk', 'intercom'];
  const row = (
    label: string,
    help?: string,
    keywords: string[] = [],
    options?: string[],
  ): CatalogEntry => ({
    key: `label:${label}`,
    card: 'general.talk',
    label,
    ...(help === undefined ? {} : { help }),
    ...(options === undefined ? {} : { options }),
    keywords: [...talk, ...keywords],
  });
  const revealing = (entry: CatalogEntry, labels: string[]): CatalogEntry => ({
    ...entry,
    revealed: labels,
    alsoPaths: labels.map((label) => `label:${label}`),
  });
  return [
    row('Microphone', undefined, ['input', 'headset', 'device'], ['Browser default']),
    row('Noise suppression', TALK_INFO.noiseSuppression, [
      'noise cancellation',
      'denoise',
      'background noise',
    ]),
    row('Echo cancellation', TALK_INFO.echoCancellation, ['echo', 'feedback']),
    row('Automatic gain', TALK_INFO.autoGainControl, ['agc', 'gain', 'level']),
    // AI noise removal reveals its strength.
    revealing(
      row('AI noise removal', TALK_INFO.aiNoiseRemoval, [
        'noise cancellation',
        'denoise',
        'neural',
        'gtcrn',
        'background noise',
        'strength',
        'loud',
      ]),
      ['Strength'],
    ),
    // Manual reveals the boost and the compressor (with its own rows); the gate is there in both.
    revealing(
      row(
        'Loudness',
        TALK_INFO.loudness,
        ['louder', 'quiet', 'volume', 'agc', 'level'],
        ['Automatic', 'Manual'],
      ),
      ['Boost', 'Compressor', 'Compress above', 'Ratio', 'Compressor gain'],
    ),
    // A processor's own rows show only while it is on: they are its switch's, revealed by it.
    revealing(row('Noise gate', TALK_INFO.gate, ['gate', 'noise', 'threshold']), [
      'Gate opens above',
    ]),
    row('Level', TALK_INFO.level, ['test', 'meter', 'playback']),
  ];
}

export const CATALOG: readonly CatalogEntry[] = [
  // ---------- General ----------
  {
    key: 'label:Theme',
    card: 'general.theme',
    label: 'Theme',
    help: 'Kept in this browser only. The theme button in the top bar (in More on a phone) offers the same three: System, Light and Dark.',
    options: ['System', 'Light', 'Dark'],
    keywords: ['dark mode', 'light mode', 'night mode', 'appearance', 'colours', 'colors', 'look'],
  },
  ...talkEntries(),
  {
    key: 'privacy.jurisdiction',
    card: 'general.privacy',
    label: 'Jurisdiction preset',
    help: 'A preset suggests starting values for the privacy settings where your cameras are. No preset has been checked by a qualified person yet. A preset only suggests: going beyond one asks you first and is written to the audit log.',
    // The presets are the box's list (`GET privacy/presets`).
    options: ['No preset'],
    optionsFromBox: true,
    keywords: [
      'country',
      'region',
      'law',
      'legal',
      'gdpr',
      'bipa',
      'privacy',
      'compliance',
      'unverified',
    ],
  },
  // ---------- Recording ----------
  {
    key: 'recording.mode',
    card: 'recording.main',
    label: 'Recording mode',
    help: english.core.recordingMode.info,
    options: ['Always', 'Events only', 'Never'],
    keywords: ['continuous', '24/7', 'record always', 'stop recording', 'motion only', 'off'],
  },
  {
    key: 'events.hold_window',
    card: 'recording.main',
    label: english.core.recordingMode.holdLabel,
    help: english.core.recordingMode.holdInfo,
    parent: 'recording.mode',
    keywords: [
      'buffer',
      'keep before deleting',
      'events only',
      'hold window',
      'unprotected footage',
    ],
  },
  {
    key: 'recording.streams',
    card: 'recording.main',
    label: 'Streams recorded',
    help: 'Main is the full-quality stream; sub is the small one the live grid uses.',
    options: ['Both', 'Main only', 'Sub only'],
    keywords: [
      'main stream',
      'sub stream',
      'substream',
      'resolution',
      'high quality',
      'low quality',
    ],
  },
  {
    key: 'recording.audio',
    card: 'recording.main',
    label: 'Record audio',
    help: 'Footage recorded before this was switched on has no sound.',
    keywords: ['sound', 'microphone', 'mic', 'mute', 'voice'],
  },
  {
    key: 'recording.audio_retention_days',
    card: 'recording.main',
    label: 'Audio retention',
    help: AUDIO_RETENTION_INFO,
    options: ['Remove audio sooner than the video'],
    keywords: [
      'audio retention',
      'sound retention',
      'delete audio',
      'remove sound',
      'privacy',
      'keep audio',
    ],
  },
  {
    key: 'audio.talk_volume',
    card: 'recording.main',
    label: 'Talk volume',
    help: TALK_VOLUME_INFO,
    keywords: [
      'talk',
      'two-way audio',
      'speaker',
      'volume',
      'loud',
      'distorted',
      'push to talk',
      'intercom',
    ],
  },
  {
    key: 'events.pre_roll',
    card: 'recording.main',
    label: 'Pre-roll',
    keywords: ['preroll', 'pre-roll', 'before event', 'seconds before', 'padding', 'lead in'],
  },
  {
    key: 'events.post_roll',
    card: 'recording.main',
    label: 'Post-roll',
    keywords: ['postroll', 'post-roll', 'after event', 'seconds after', 'padding', 'tail'],
  },
  {
    key: 'playback.event_lead_in',
    card: 'recording.main',
    label: EVENT_LEAD_IN_LABEL,
    help: EVENT_LEAD_IN_INFO,
    keywords: ['lead in', 'lead-in', 'play from', 'event start', 'seconds before', 'open event'],
  },
  {
    key: 'recording.segment_length',
    card: 'recording.main',
    label: 'Segment length',
    help: 'Footage is written in files of this length. Shorter files lose less in a power cut; longer ones are fewer files.',
    keywords: ['file length', 'chunk', 'fragment', 'file size', 'power loss'],
  },
  {
    key: 'events.max_duration',
    card: 'recording.main',
    label: 'Longest event',
    help: 'Some cameras never say an event has ended, or say it hours late. An event still open after this long is ended here; a new detection after that starts a new event. From 5 seconds to 2 hours.',
    keywords: [
      'max duration',
      'event length',
      'stuck event',
      'never ends',
      'ongoing',
      'time limit',
    ],
  },
  {
    key: 'streams.main.silence_timeout',
    card: 'recording.advanced',
    label: 'Main stream silence',
    help: 'How long the main stream may send nothing before its session is restarted.',
    keywords: ['timeout', 'reconnect', 'restart', 'no data', 'stalled', 'frozen', 'watchdog'],
  },
  {
    key: 'streams.sub.silence_timeout',
    card: 'recording.advanced',
    label: 'Sub stream silence',
    help: 'How long the sub stream may send nothing before its session is restarted.',
    keywords: ['timeout', 'reconnect', 'restart', 'no data', 'stalled', 'frozen', 'watchdog'],
  },
  {
    key: 'cameras.timestamps',
    card: 'recording.advanced',
    label: 'Camera clock',
    help: "Which clock the footage follows. Auto: the camera's own, and when its clock is found to run at the wrong rate (certain cameras stamp a minute as half a minute, which leaves holes in the footage and makes live view fall behind) it is corrected to keep pace with the wall clock. Camera's own: always trust the camera, whatever its clock does. Arrival: stamp the frames by when they arrive, for a camera whose clock is of no use.",
    options: ['Auto', "Camera's own", 'Arrival'],
    keywords: ['clock', 'rate', 'speed', 'slow', 'fast', 'gaps', 'catching up', 'twitchy', 'rtp'],
  },
  // ---------- Storage ----------
  {
    key: 'storage.space_limit_percent',
    card: 'storage.space',
    label: 'Space limit',
    help: 'Recordings never use more than this. The real limit is the smaller of this and what the disk has; when it fills, the oldest footage goes first. All the space is what the disk holds beside its other data and the space kept free.',
    options: ['Share', 'Fixed size', 'All the space'],
    alsoPaths: ['storage.space_limit_bytes'],
    keywords: [
      'disk space',
      'quota',
      'capacity',
      'maximum size',
      'gb',
      'tb',
      'percent',
      'disk full',
      'storage full',
      'ssd',
      'hdd',
      'hard drive',
      'drive',
      'disc',
      'size',
    ],
  },
  {
    key: 'storage.slow_disk_priority',
    card: 'storage.space',
    label: 'When the disk is too slow',
    help: 'Receiving never waits for the disk. When the write queues are full, one stream gives way first; its footage is marked “disk too slow” on the timeline.',
    options: ['Protect low quality', 'Protect high quality', 'Equal'],
    keywords: ['slow disk', 'write speed', 'drops', 'disk too slow', 'dropped frames', 'hdd'],
  },
  {
    key: 'storage.locked_share_warning_percent',
    card: 'storage.space',
    label: 'Warn about locked clips at',
    help: 'Locked clips are never deleted and count against the space limit. A warning shows when they pass this share of it.',
    keywords: ['protected clips', 'pinned', 'keep forever', 'warning', 'lock'],
  },
  {
    key: 'storage.write_queue_budget_bytes',
    card: 'storage.advanced',
    label: 'Write queue memory',
    revealed: ['Write queue memory size'],
    help: 'Memory shared by the queues that hold footage while the disk catches up. Automatic is 1/16 of the memory, at least 64 MiB.',
    options: ['Automatic', 'Fixed'],
    keywords: ['ram', 'buffer', 'cache', 'mib', 'slow disk'],
  },
  // ---------- Retention ----------
  {
    key: 'retention.strategy',
    card: 'retention.kept',
    label: 'Keep footage',
    help: STRATEGY_INFO,
    options: ['Automatic (by space)', 'Fixed days'],
    keywords: ['automatic', 'by space', 'fixed days', 'strategy', 'proportion'],
  },
  {
    key: 'retention.high_quality_share',
    card: 'retention.kept',
    label: 'History or quality',
    help: BALANCE_INFO,
    keywords: [
      'slider',
      'longer history',
      'higher quality',
      'high quality',
      'low quality',
      'main stream',
      'sub stream',
      'share',
      'balance',
      'days kept',
    ],
  },
  {
    key: 'retention.camera_sharing',
    card: 'retention.kept',
    label: 'Cameras get',
    help: SHARING_INFO,
    options: ['The same history', 'The same space'],
    keywords: ['busy cameras'],
  },
  {
    key: 'retention.quality_split',
    card: 'retention.kept',
    label: 'The quality split',
    help: SPLIT_INFO,
    options: ['By time', 'By space'],
    keywords: ['main stream', 'sub stream'],
  },
  {
    key: 'retention.max_days',
    card: 'retention.kept',
    label: 'Age limit',
    help: AGE_LIMIT_INFO,
    options: ['Never keep footage longer than'],
    keywords: [
      'maximum days',
      'privacy',
      'gdpr',
      'delete after',
      'cap',
      'oldest footage',
      'limit age',
    ],
  },
  {
    key: 'retention.total_days',
    card: 'retention.kept',
    label: 'Total days',
    help: 'How long anything recorded is kept. When the space limit fills first, the oldest footage goes first, across all cameras.',
    keywords: [
      'retention',
      'keep',
      'kept',
      'how long',
      'delete after',
      'history',
      'oldest',
      'days kept',
    ],
  },
  {
    key: 'retention.tiered',
    card: 'retention.kept',
    label: 'High quality for fewer days',
    help: 'Keeps the main stream for fewer days than the sub stream: the newest days in full quality, older ones in low quality only.',
    keywords: ['tiered', 'downgrade', 'main stream days', 'high quality days', 'save space'],
  },
  {
    key: 'retention.high_quality_days',
    card: 'retention.kept',
    label: 'High-quality days',
    parent: 'retention.tiered',
    help: 'How long the main stream is kept. At most the total days.',
    keywords: ['main stream days', 'full quality days'],
  },
  {
    key: 'retention.event_mode',
    card: 'retention.kept',
    label: 'Event footage mode',
    help: EVENT_MODE_INFO,
    options: ['Off', 'Fixed days', 'Share of space'],
    keywords: [
      'event footage',
      'event mode',
      'event footage retention',
      'event days',
      'clips',
      'alerts',
    ],
  },
  {
    key: 'retention.event_hq_days',
    card: 'retention.kept',
    label: 'High-quality event days',
    parent: 'retention.event_mode',
    help: EVENT_HQ_DAYS_INFO,
    keywords: ['event days', 'main stream', 'full quality events'],
  },
  {
    key: 'retention.event_lq_days',
    card: 'retention.kept',
    label: 'Low-quality event days',
    parent: 'retention.event_mode',
    help: EVENT_LQ_DAYS_INFO,
    keywords: ['event days', 'sub stream', 'small stream events'],
  },
  {
    key: 'retention.event_space_percent',
    card: 'retention.kept',
    label: 'Share of the space',
    parent: 'retention.event_mode',
    help: EVENT_SPACE_INFO,
    keywords: ['event footage', 'event share', 'percent', 'events space'],
  },
  {
    key: 'retention.event_quality',
    card: 'retention.kept',
    label: 'Event quality',
    parent: 'retention.event_mode',
    help: EVENT_QUALITY_INFO,
    options: ['Both', 'High only', 'Low only'],
    keywords: ['event footage quality', 'high quality events', 'low quality events'],
  },
  {
    key: 'retention.event_quality_own',
    card: 'retention.kept',
    label: 'Quality split',
    parent: 'retention.event_mode',
    help: EVENT_SPLIT_INFO,
    options: ['Same as the camera'],
    keywords: ['event split', 'same as the camera'],
  },
  {
    key: 'retention.event_hq_share',
    card: 'retention.kept',
    label: 'High-quality part',
    parent: 'retention.event_quality_own',
    help: EVENT_HQ_SHARE_INFO,
    keywords: ['event split', 'high quality share'],
  },
  // ---------- Live view ----------
  {
    key: 'liveview.seamless_tiles',
    card: 'general.liveview',
    label: 'Seamless tiles',
    help: 'The live grid has no gaps, rounded corners or padding: the pictures touch, like a video wall. Names and states still sit over each picture.',
    keywords: ['video wall', 'gaps', 'padding', 'rounded corners', 'grid', 'tiles', 'borders'],
  },
  {
    key: 'liveview.quality',
    card: 'general.liveview',
    label: 'Live quality',
    help: 'Which stream the live view plays. Auto: the sub stream in the grid and the main stream in the large view. High: the main stream everywhere, the grid included; many cameras at once may be more than the browser can decode. Low: the sub stream everywhere, the large view included; the LQ and HQ buttons still switch for the moment. Thumbnails beside the large view always play the sub stream. A camera with one stream plays what it has.',
    options: ['Auto', 'High', 'Low'],
    keywords: [
      'main',
      'sub',
      'hq',
      'lq',
      'resolution',
      'stream',
      'load main by default',
      'bandwidth',
    ],
  },
  {
    key: 'liveview.labels',
    card: 'general.liveview',
    label: 'Labels',
    help: LABELS_INFO,
    options: ['Always', 'On hover', 'Off'],
    keywords: [
      'camera name',
      'status',
      'live',
      'catching up',
      'badge',
      'hover',
      'overlay',
      'caption',
    ],
  },
  {
    key: 'liveview.dim_when_catching_up',
    card: 'general.liveview',
    label: 'Dim the picture while catching up',
    help: DIM_INFO,
    keywords: ['dim', 'brightness', 'frozen frame', 'held frame'],
  },
  {
    key: 'liveview.thumbnails_follow_playback',
    card: 'general.liveview',
    label: 'Thumbnails follow the playback time',
    help: FOLLOW_INFO,
    keywords: ['thumbnails', 'small pictures', 'playback', 'recording', 'same time', 'live'],
  },
  {
    key: 'liveview.fit',
    card: 'general.liveview',
    label: 'Picture',
    help: FIT_INFO,
    options: ['Fit (bars)', 'Fill (crop)', 'Stretch'],
    keywords: [
      'aspect ratio',
      'letterbox',
      'black bars',
      'crop',
      'cover',
      'contain',
      'stretch',
      'distort',
      'fill',
      'object fit',
    ],
  },
  // ---------- Cameras ----------
  {
    key: 'discovery.multicast',
    card: 'cameras.finding',
    label: 'Multicast discovery',
    help: "Add camera asks the network for ONVIF cameras (WS-Discovery). It does not cross subnets, or a container's bridge network.",
    keywords: ['ws-discovery', 'discovery', 'find cameras', 'auto detect', 'onvif', 'search'],
  },
  {
    key: 'discovery.network_scan',
    card: 'cameras.finding',
    label: 'Whole network scan',
    help: 'Add camera also scans every address of the network below for ONVIF cameras when it opens. Off, the scan stays a button in Add camera.',
    keywords: ['scan', 'unicast', 'find cameras', 'subnet', 'ip range', 'search'],
  },
  {
    key: 'discovery.network_scan_range',
    card: 'cameras.finding',
    label: 'Network to scan',
    help: "A local network such as 192.0.2.0/24, at most a /16; several may be separated by commas. Empty: the server's own network, or the one of its address in BULLSEYE_CERT_ADDRESSES.",
    keywords: ['cidr', 'subnet', 'ip range', 'lan', 'network range'],
  },
  {
    key: 'cameras.tls_trust',
    card: 'cameras.certificates',
    label: 'Certificate trust',
    help: 'Cameras reached over HTTPS often have a self-signed certificate. Trust on first use shows its fingerprint when the camera is added; once you trust it, only that certificate is accepted from the camera. Require a trusted certificate accepts only a certificate from an authority this server trusts.',
    options: ['Trust on first use', 'Require a trusted certificate'],
    keywords: ['https', 'tls', 'ssl', 'self-signed', 'fingerprint', 'pin', 'tofu', 'security'],
  },
  {
    key: 'ptz.return_home_after',
    card: 'cameras.ptz',
    label: 'Return home after idle',
    help: 'A PTZ camera goes back to its home position after this many seconds without anyone controlling it. 0 means never. It gives way to anyone who takes control.',
    keywords: ['ptz', 'home', 'idle', 'park', 'pan tilt zoom', 'return to home', 'timeout'],
  },
  {
    key: 'ptz.swap_axes',
    card: 'cameras.ptz',
    label: 'Swap up/down with left/right',
    help: 'For a camera whose up and down move it left and right. Pan and tilt trade places. The server applies this before it sends a move, for every screen.',
    keywords: [
      'ptz',
      'axes',
      'axis',
      'swapped',
      'crossed',
      'wrong way',
      'inverted',
      'pan tilt',
      'controls',
    ],
  },
  {
    key: 'ptz.invert_pan',
    card: 'cameras.ptz',
    label: 'Invert left and right',
    help: 'For a camera that pans the wrong way: left and right trade places. The server applies this before it sends a move.',
    keywords: [
      'ptz',
      'invert',
      'reverse',
      'mirrored',
      'wrong way',
      'pan',
      'left right',
      'controls',
    ],
  },
  {
    key: 'ptz.invert_tilt',
    card: 'cameras.ptz',
    label: 'Invert up and down',
    help: 'For a camera that tilts the wrong way: up and down trade places. The server applies this before it sends a move.',
    keywords: [
      'ptz',
      'invert',
      'reverse',
      'upside down',
      'wrong way',
      'tilt',
      'up down',
      'controls',
    ],
  },
  {
    key: 'ptz.pad',
    card: 'cameras.ptz',
    label: 'PTZ control',
    help: 'The PTZ control over the picture: a joystick you drag, or buttons for up, down, left, right, zoom and home. A button moves the camera while you hold it and stops it when you let go; a quick press still moves it for a moment. A camera that takes only steps always shows the buttons.',
    options: ['Joystick', 'Buttons'],
    keywords: ['ptz', 'joystick', 'buttons', 'arrows', 'pad', 'd-pad', 'no yoke', 'touch'],
  },
  {
    key: 'ptz.button_speed',
    card: 'cameras.ptz',
    label: 'Button speed',
    help: '0.1 to 1: how fast a held PTZ button moves the camera, 1 being the fastest. The joystick goes faster the further you drag it and does not use this.',
    keywords: ['ptz', 'speed', 'buttons', 'slow', 'fast', 'pan tilt'],
  },
  {
    key: 'autotrack.enabled',
    card: 'cameras.autotrack',
    label: english.core.autotrackSettings.enabled,
    help: english.core.autotrackSettings.enabledInfo,
    keywords: [
      'ptz',
      'autotrack',
      'auto track',
      'auto tracking',
      'follow',
      'track person',
      'track vehicle',
      'smart tracking',
    ],
  },
  {
    key: 'autotrack.lost_after',
    card: 'cameras.autotrack',
    label: english.core.autotrackSettings.lostAfter,
    help: english.core.autotrackSettings.lostAfterInfo,
    keywords: ['ptz', 'autotrack', 'follow', 'lost', 'target lost', 'timeout', 'return'],
  },
  {
    key: 'autotrack.max_duration',
    card: 'cameras.autotrack',
    label: english.core.autotrackSettings.maxDuration,
    help: english.core.autotrackSettings.maxDurationInfo,
    keywords: ['ptz', 'autotrack', 'follow', 'duration', 'limit', 'maximum', 'timeout'],
  },
  {
    key: 'autotrack.dead_zone',
    card: 'cameras.autotrack',
    label: english.core.autotrackSettings.deadZone,
    help: english.core.autotrackSettings.deadZoneInfo,
    keywords: ['ptz', 'autotrack', 'follow', 'middle', 'centre', 'center', 'jitter', 'calm'],
  },
  {
    key: 'autotrack.cooldown',
    card: 'cameras.autotrack',
    label: english.core.autotrackSettings.cooldown,
    help: english.core.autotrackSettings.cooldownInfo,
    keywords: ['ptz', 'autotrack', 'follow', 'cooldown', 'pause', 'filter', 'again'],
  },
  {
    key: 'autotrack.zoom',
    card: 'cameras.autotrack',
    label: english.core.autotrackSettings.zoom,
    help: english.core.autotrackSettings.zoomInfo,
    keywords: ['ptz', 'autotrack', 'follow', 'zoom', 'size', 'closer', 'auto zoom'],
  },
  {
    key: 'autotrack.prefer_people',
    card: 'cameras.autotrack',
    label: english.core.autotrackSettings.preferPeople,
    help: english.core.autotrackSettings.preferPeopleInfo,
    keywords: [
      'ptz',
      'autotrack',
      'follow',
      'person',
      'people',
      'vehicle',
      'car',
      'priority',
      'first',
    ],
  },
  {
    key: 'autotrack.aim',
    card: 'cameras.autotrack',
    label: english.core.autotrackSettings.aim,
    help: english.core.autotrackSettings.aimInfo,
    options: [
      english.core.autotrackSettings.aimHeadBody,
      english.core.autotrackSettings.aimCentre,
      english.core.autotrackSettings.aimEdges,
    ],
    keywords: [
      'ptz',
      'autotrack',
      'follow',
      'aim',
      'head',
      'body',
      'centre',
      'center',
      'edges',
      'frame',
    ],
  },
  {
    key: VIDEO_CODEC_PATH,
    card: 'cameras.wanted',
    label: 'Video codecs',
    help: WANTED_VIDEO_INFO,
    options: VIDEO_CODECS.map((codec) => codec.label),
    keywords: [
      'codec',
      'video codec',
      'encoding',
      'h265',
      'h.265',
      'hevc',
      'h264',
      'h.264',
      'mjpeg',
      'wanted camera settings',
      'preferred',
    ],
  },
  {
    key: AUDIO_CODEC_PATH,
    card: 'cameras.wanted',
    label: 'Audio codecs',
    help: WANTED_AUDIO_INFO,
    options: AUDIO_CODECS.map((codec) => codec.label),
    keywords: [
      'codec',
      'audio codec',
      'sound codec',
      'aac',
      'g711',
      'g.711',
      'g726',
      'g.726',
      'convert audio',
      'wanted camera settings',
      'preferred',
    ],
  },
  // ---------- Intelligence ----------
  {
    key: MODEL_PATH,
    card: 'intelligence.model',
    module: DETECTION,
    label: MODEL_LABEL,
    optionsFromBox: true,
    keywords: [
      'ai',
      'detector',
      'detector model',
      'model library',
      'neural network',
      'yolo',
      'object detection',
      'licence',
      'license',
    ],
  },
  {
    key: 'detection.enabled',
    card: 'intelligence.detection',
    module: DETECTION,
    label: DETECTION_LABELS['detection.enabled'],
    keywords: [
      'ai',
      'smart detection',
      'people',
      'person',
      'vehicle',
      'car',
      'animal',
      'analytics',
    ],
  },
  {
    key: 'detection.labels',
    card: 'intelligence.detection',
    module: DETECTION,
    label: DETECTION_LABELS['detection.labels'],
    help: DETECTOR_LABELS_INFO,
    options: DETECTOR_LABEL_CHOICES.map((choice) => choice.label),
    keywords: ['labels', 'classes', 'objects', 'people', 'cars', 'pets'],
  },
  {
    key: 'detection.wake',
    card: 'intelligence.detection',
    module: DETECTION,
    label: DETECTION_LABELS['detection.wake'],
    // The index is English (bundled), so it reads the catalog's English words directly.
    help: english.core.detectionWake.info,
    options: [
      english.core.detectionWake.always,
      english.core.detectionWake.whenWokenBy,
      english.core.detectionWake.motion,
      english.core.detectionWake.cameraEvents,
      english.core.detectionWake.sound,
    ],
    keywords: [
      'motion source',
      'trigger',
      'wake',
      'camera motion',
      'camera events',
      'sound',
      'audio',
      'always',
      'cpu',
      'cost',
      'decode',
    ],
  },
  {
    key: 'detection.motion_sensitivity',
    card: 'intelligence.detection',
    module: DETECTION,
    label: DETECTION_LABELS['detection.motion_sensitivity'],
    keywords: ['motion', 'sensitive', 'threshold', 'small changes', 'wake'],
  },
  {
    key: 'detection.rate_fps',
    card: 'intelligence.detection',
    module: DETECTION,
    label: DETECTION_LABELS['detection.rate_fps'],
    help: RATE_INFO,
    keywords: ['fps', 'frame rate', 'rate cap', 'detection rate', 'load'],
  },
  {
    key: 'detection.min_score',
    card: 'intelligence.detection',
    module: DETECTION,
    label: DETECTION_LABELS['detection.min_score'],
    keywords: ['confidence', 'threshold', 'false positives', 'sure'],
  },
  {
    key: 'detection.min_box_height',
    card: 'intelligence.detection',
    module: DETECTION,
    label: DETECTION_LABELS['detection.min_box_height'],
    keywords: ['minimum size', 'insects', 'bugs', 'spiders', 'small objects', 'box height'],
  },
  {
    key: 'detection.motion_lookback_seconds',
    card: 'intelligence.detection',
    module: DETECTION,
    label: DETECTION_LABELS['detection.motion_lookback_seconds'],
    help: english.core.detectionLookback.info,
    keywords: ['look back', 'lookback', 'fast car', 'missed', 'before motion'],
  },
  {
    key: 'detection.recheck_skipped',
    card: 'intelligence.detection',
    module: DETECTION,
    label: DETECTION_LABELS['detection.recheck_skipped'],
    help: english.core.detectionRecheck.info,
    keywords: ['skipped', 'missed', 'busy', 'found later', 'look again', 'shed frames'],
  },
  {
    key: 'detection.ptz_away_alerts',
    card: 'intelligence.detection',
    module: DETECTION,
    label: DETECTION_LABELS['detection.ptz_away_alerts'],
    keywords: ['ptz', 'away from home', 'patrol', 'zones paused'],
  },
  // F7: the box's alone, on the global Detection card.
  {
    key: 'detection.keep_weak',
    card: 'intelligence.detection',
    module: DETECTION,
    label: english.core.detectionWeak.keep,
    help: english.core.detectionWeak.keepInfo,
    keywords: ['weak', 'low confidence', 'threshold', 'filters', 'least confidence', 'database'],
  },
  {
    key: 'detection.weak_floor',
    card: 'intelligence.detection',
    module: DETECTION,
    label: english.core.detectionWeak.floor,
    help: english.core.detectionWeak.floorInfo,
    keywords: ['weak', 'floor', 'low confidence', 'threshold'],
  },
  {
    key: 'detection.weak_days',
    card: 'intelligence.detection',
    module: DETECTION,
    label: english.core.detectionWeak.days,
    help: english.core.detectionWeak.daysInfo,
    keywords: ['weak', 'keep', 'days', 'retention', 'purge'],
  },
  // The analysis budget (1f D6): drawn and found while any module of recorded footage is on.
  {
    key: 'analysis.tier2_hourly_seconds',
    card: 'intelligence.budget',
    module: ANY_TIER2,
    label: english.core.tier2.budget.hourly,
    keywords: [
      'budget',
      'analysis budget',
      'cap',
      'backlog',
      'recorded footage',
      'load',
      'per hour',
    ],
  },
  {
    key: 'analysis.overnight_from',
    card: 'intelligence.budget',
    module: ANY_TIER2,
    label: english.core.tier2.budget.nightFrom,
    keywords: ['night', 'overnight', 'catch up', 'backlog', 'budget'],
  },
  {
    key: 'analysis.overnight_to',
    card: 'intelligence.budget',
    module: ANY_TIER2,
    label: english.core.tier2.budget.nightTo,
    keywords: ['night', 'overnight', 'morning', 'backlog', 'budget'],
  },
  {
    key: 'analysis.overnight_seconds',
    card: 'intelligence.budget',
    module: ANY_TIER2,
    label: english.core.tier2.budget.night,
    keywords: ['night', 'overnight', 'catch up', 'backlog', 'budget'],
  },
  // Analysis replay (Task 6's settings): drawn and found with detection, for an administrator.
  {
    key: 'analysis.replay_max_seconds',
    card: 'intelligence.replay',
    module: DETECTION,
    label: english.core.analysisReplay.settings.maxSeconds,
    keywords: ['replay', 'analysis replay', 'debug', 'longest', 'span', 'cap'],
  },
  {
    key: 'analysis.replay_preroll_seconds',
    card: 'intelligence.replay',
    module: DETECTION,
    label: english.core.analysisReplay.settings.preroll,
    keywords: ['replay', 'analysis replay', 'warm up', 'tracker', 'before the span'],
  },
  {
    key: 'analysis.replay_live_impact_percent',
    card: 'intelligence.replay',
    module: DETECTION,
    label: english.core.analysisReplay.settings.liveImpact,
    keywords: ['replay', 'analysis replay', 'load', 'live analysis', 'slow'],
  },
  // ---------- Events ----------
  {
    key: 'detection.motion_event_sensitivity',
    card: 'events.types',
    label: DETECTION_LABELS['detection.motion_event_sensitivity'],
    keywords: ['motion', 'motion event', 'sensitive', 'threshold', 'false motion', 'event'],
  },
  {
    // One row per kind of the Event types tree (`events.record.<source>.<kind>`), labelled by its kind:
    // the tree's own box is Detect.
    key: 'events.record.*',
    card: 'events.types',
    label: 'Event types',
    family: true,
    options: ['Detect'],
    keywords: [
      'event types',
      'record events',
      'turn off motion',
      'false alarms',
      'spider web',
      'cobweb',
      'rain',
      'leaves',
      'ignore events',
      'disable events',
      'mute events',
      // The Alert and Keep footage columns are filters now (F8 item 7): the card links to them.
      'alerts',
      'camera alarms',
    ],
  },
  // ---------- Time ----------
  {
    key: 'time.zone',
    card: 'time.box',
    label: 'Time zone',
    keywords: ['timezone', 'utc', 'gmt', 'region', 'city', 'daylight saving', 'dst', 'clock'],
  },
  {
    key: 'time.clock_format',
    card: 'time.box',
    label: 'Clock',
    options: ['24-hour', '12-hour'],
    keywords: ['am pm', '12h', '24h', 'time format', 'hours'],
  },
  {
    key: 'time.date_format',
    card: 'time.box',
    label: 'Date format',
    options: ['Day, month, year', 'Month, day, year', 'Year, month, day'],
    keywords: ['dd mm yyyy', 'mm dd yyyy', 'yyyy mm dd', 'iso', 'dmy', 'mdy', 'ymd'],
  },
  {
    key: 'clock.sync',
    card: 'time.cameras',
    label: 'Keep cameras on time',
    options: ['Sync from the server', 'Use NTP server', 'Off'],
    keywords: ['camera time', 'set time', 'drift', 'ntp', 'time sync', 'clock offset'],
  },
  {
    key: 'clock.ntp_server',
    card: 'time.cameras',
    label: 'NTP server',
    parent: 'clock.sync',
    keywords: ['ntp', 'time server', 'pool', 'sntp'],
  },
  // ---------- Modes ----------
  // Automatic autotrack per mode (modes plan, Task 4): a row per mode, the mode's own autotrack.enabled.
  ...(['home', 'away'] as const).map((mode): CatalogEntry => ({
    key: `label:${english.core.modes[mode]}`,
    card: 'modes.autotrack',
    label: english.core.modes[mode],
    options: [english.core.modes.asUsual, english.core.modes.off, english.core.modes.on],
    keywords: [
      'automatic autotrack',
      'follow automatically',
      'autotrack',
      'ptz',
      'mode',
      'home',
      'away',
    ],
  })),
  // ---------- Network ----------
  {
    key: 'label:Host name',
    card: 'network.facts',
    label: 'Host name',
    help: HOST_NAME_INFO,
    keywords: ['hostname', 'machine name', 'computer name', 'this server', 'name'],
  },
  {
    key: 'label:Container',
    card: 'network.facts',
    label: 'Container',
    keywords: ['docker', 'podman', 'running in a container'],
  },
  {
    key: 'label:Gateway',
    card: 'network.facts',
    label: 'Gateway',
    keywords: ['router', 'default route', 'ip address', 'network'],
  },
  {
    key: 'label:DNS servers',
    card: 'network.facts',
    label: 'DNS servers',
    keywords: ['dns', 'name server', 'resolver', 'resolve names', 'ip address'],
  },
  {
    key: 'label:HTTPS port',
    card: 'network.facts',
    label: 'HTTPS port',
    help: HTTPS_PORT_INFO,
    keywords: ['port', 'tls', 'ssl', 'secure', 'BULLSEYE_HTTPS_PORT', 'BULLSEYE_PUBLIC_HTTPS_PORT'],
  },
  {
    key: 'label:HTTP port',
    card: 'network.facts',
    label: 'HTTP port',
    help: HTTP_PORT_INFO,
    keywords: ['port', 'plain', 'redirect', 'BULLSEYE_HTTP_PORT'],
  },
  {
    key: 'label:Proxy mode',
    card: 'network.facts',
    label: 'Proxy mode',
    help: PROXY_INFO,
    keywords: ['reverse proxy', 'nginx', 'caddy', 'traefik', 'BULLSEYE_PROXY'],
  },
  {
    key: 'label:Base path',
    card: 'network.facts',
    label: 'Base path',
    help: BASE_PATH_INFO,
    keywords: ['prefix', 'subpath', 'proxy path', 'BULLSEYE_BASE_PATH'],
  },
  {
    key: 'label:Trusted proxies',
    card: 'network.facts',
    label: 'Trusted proxies',
    help: TRUSTED_PROXIES_INFO,
    keywords: ['forwarded headers', 'x-forwarded-for', 'reverse proxy', 'BULLSEYE_TRUSTED_PROXIES'],
  },
  {
    key: 'label:Host names',
    card: 'network.facts',
    label: 'Host names',
    help: HOSTNAMES_INFO,
    keywords: ['hostname', 'domain', 'dns name', 'allowed names', 'BULLSEYE_HOSTNAMES'],
  },
  {
    key: 'label:Certificate addresses',
    card: 'network.facts',
    label: 'Certificate addresses',
    help: CERT_ADDRESSES_INFO,
    keywords: ['tls', 'https', 'self-signed', 'ip address', 'BULLSEYE_CERT_ADDRESSES'],
  },
  {
    key: 'label:Certificate for phones',
    card: 'network.facts',
    label: 'Certificate for phones',
    help: PHONE_CERTIFICATE_INFO,
    keywords: [
      'ca',
      'certificate authority',
      'iphone',
      'android',
      'trust',
      'install',
      'push',
      'fingerprint',
    ],
  },
  {
    key: 'network.public_url',
    card: 'network.public',
    label: 'Public address',
    help: PUBLIC_ADDRESS_INFO,
    keywords: [
      'public url',
      'external address',
      'share link',
      'invite link',
      'outside',
      'domain',
      'vpn',
      'reverse proxy',
    ],
  },
  // ---------- System ----------
  {
    key: 'updates.check',
    card: 'system.updates',
    label: english.core.updates.check,
    keywords: ['update', 'upgrade', 'new version', 'release', 'version check', 'github'],
  },
  {
    key: 'updates.channel',
    card: 'system.updates',
    label: english.core.updates.channel,
    options: [english.core.updates.channelStable, english.core.updates.channelBeta],
    keywords: ['update', 'release channel', 'prerelease', 'release candidate', 'rc'],
  },
  {
    key: 'updates.check_interval',
    card: 'system.updates',
    label: english.core.updates.interval,
    options: SESSION_UNIT_WORDS,
    keywords: ['update', 'how often', 'version check'],
  },
  {
    key: 'updates.auto',
    card: 'system.updates',
    label: english.core.updates.auto,
    options: [
      english.core.updates.autoOff,
      english.core.updates.autoNotify,
      english.core.updates.autoInstall,
    ],
    keywords: ['update', 'automatic', 'auto update', 'upgrade', 'nightly', 'updater', 'notify'],
  },
  {
    key: 'updates.min_age_days',
    card: 'system.updates',
    label: english.core.updates.minAge,
    parent: 'updates.auto',
    keywords: ['update', 'automatic', 'wait', 'days', 'new release', 'age'],
  },
  {
    key: 'updates.window',
    card: 'system.updates',
    label: english.core.updates.window,
    parent: 'updates.auto',
    keywords: ['update', 'automatic', 'window', 'night', 'time', 'schedule'],
  },
  {
    key: 'logs.event_days',
    card: 'system.logs',
    label: 'Keep events for',
    help: EVENT_LOG_DAYS_INFO,
    keywords: ['event log', 'event retention', 'ttl', 'delete after', 'history', 'purge'],
  },
  {
    key: 'logs.audit_days',
    card: 'system.logs',
    label: 'Keep the audit log for',
    help: AUDIT_LOG_DAYS_INFO,
    keywords: ['audit retention', 'ttl', 'delete after', 'who did what', 'purge'],
  },
  {
    key: 'sessions.idle_limit',
    card: 'system.sessions',
    label: english.core.sessionLimits.idle,
    help: english.core.sessionLimits.idleInfo,
    options: SESSION_UNIT_WORDS,
    keywords: ['session', 'sign out', 'log out', 'logout', 'timeout', 'idle', 'inactivity'],
  },
  {
    key: 'sessions.longest',
    card: 'system.sessions',
    label: english.core.sessionLimits.longest,
    help: english.core.sessionLimits.longestInfo,
    options: SESSION_UNIT_WORDS,
    keywords: ['session', 'sign out', 'log out', 'logout', 'lifetime', 'expiry', 'sign in again'],
  },
  // ---------- Notifications ----------
  {
    key: 'label:Push on this device',
    card: 'notifications.device',
    label: 'Push on this device',
    keywords: [
      'push',
      'notifications',
      'alerts',
      'phone',
      'browser',
      'web push',
      'service worker',
      'home screen',
      'certificate',
      'https',
      'bell',
      'test',
    ],
  },
  {
    key: 'label:E-mail notices go to',
    card: 'notifications.email',
    label: 'E-mail notices go to',
    keywords: ['e-mail', 'email', 'address', 'mail', 'my address', 'notifications'],
  },
  {
    key: 'label:Quiet hours',
    card: 'notifications.delivery',
    label: 'Quiet hours',
    keywords: ['quiet', 'night', 'do not disturb', 'dnd', 'silent', 'sleep', 'schedule'],
  },
  {
    key: 'label:Pause until',
    card: 'notifications.delivery',
    label: 'Pause until',
    options: ['Not paused', 'For 1 hour', 'Until tomorrow 08:00', 'For 24 hours', 'For 1 week'],
    keywords: ['pause', 'mute', 'snooze', 'do not disturb', 'vacation', 'resume'],
  },
  {
    key: 'health.stream_down_after',
    card: 'notifications.health',
    label: 'Stream counts as down after',
    help: 'How long a stream sends no video before it counts as down, 10 to 3600; a camera whose streams are all down is offline. Replaces events.offline_after.',
    keywords: [
      'down',
      'stream down',
      'offline',
      'camera offline',
      'disconnected',
      'lost',
      'not responding',
      'timeout',
      'alert',
      'notify',
    ],
  },
  {
    key: 'health.flap_count',
    card: 'notifications.health',
    label: 'Stream counts as unstable after',
    help: "How many times a stream's connection may break off within the flapping window before the stream counts as flapping, 2 to 100.",
    keywords: ['flapping', 'flap', 'reconnect', 'unstable', 'keeps dropping', 'health'],
  },
  {
    key: 'health.flap_window',
    card: 'notifications.health',
    label: 'Unstable stream window',
    help: 'The window the flapping count is taken over, 60 to 3600 seconds.',
    keywords: ['flapping', 'window', 'reconnect', 'health'],
  },
  {
    key: 'health.lost_minutes_per_hour',
    card: 'notifications.health',
    label: 'Recording gaps allowed per hour',
    help: 'How many minutes of expected recording may be missing within a rolling hour before it is a problem, 1 to 59.',
    keywords: ['gaps', 'missing', 'lost footage', 'recording', 'holes', 'health'],
  },
  {
    key: 'health.merge_within',
    card: 'notifications.health',
    label: 'Same problem if back within',
    help: 'A problem that clears and comes back within this long is the same problem, counted once more, 0 to 3600 seconds; it ends only once it has stayed clear this long.',
    keywords: ['merge', 'repeat', 'again', 'storm', 'recovery', 'back online', 'health'],
  },
  {
    key: 'health.group_count',
    card: 'notifications.health',
    label: 'Cameras down together from',
    help: 'How many cameras going down together count as one network problem, 2 to 1000; half of all cameras when that is fewer, never below 2.',
    keywords: [
      'group',
      'network',
      'several cameras',
      'switch',
      'many cameras',
      'together',
      'health',
    ],
  },
  {
    key: 'health.group_window',
    card: 'notifications.health',
    label: 'Cameras down together within',
    help: "How close together cameras must go down to count as going down together, 10 to 600 seconds. A camera's own problem is told once this has passed without a group.",
    keywords: ['group', 'network', 'together', 'window', 'health'],
  },
  {
    key: 'notifications.break_time',
    card: 'notifications.pushes',
    label: 'Break between pushes',
    help: 'After a push about a camera, the next push about the same camera waits this long, whatever set it off. The next one says how many were held; every event stays on the timeline and in search. Tamper, offline cameras and critical notices are never held. 0 turns the break off.',
    keywords: [
      'break',
      'pause',
      'cooldown',
      'quiet',
      'too many pushes',
      'too many notifications',
      'spam',
      'repeat',
      'push',
    ],
  },
  {
    key: 'label:Mail host',
    card: 'notifications.mail',
    label: 'Mail host',
    help: "The address of your mail provider's outgoing (SMTP) server.",
    keywords: ['mail server', 'smtp', 'e-mail', 'email', 'outgoing mail', 'server address'],
  },
  {
    key: 'label:Security',
    card: 'notifications.mail',
    label: 'Security',
    options: ['STARTTLS', 'TLS'],
    keywords: ['mail server', 'starttls', 'tls', 'ssl', 'e-mail', 'email', 'smtp'],
  },
  {
    key: 'label:Mail port',
    card: 'notifications.mail',
    label: 'Mail port',
    keywords: ['mail server', 'smtp', '587', '465', 'e-mail', 'email'],
  },
  {
    key: 'label:User name',
    card: 'notifications.mail',
    label: 'User name',
    keywords: ['mail server', 'smtp', 'login', 'e-mail', 'email'],
  },
  {
    key: 'label:Password',
    card: 'notifications.mail',
    label: 'Password',
    help: "Gmail and Yandex need an app password, made in the account's security settings.",
    keywords: ['mail server', 'smtp', 'app password', 'gmail', 'yandex', 'e-mail', 'email'],
  },
  {
    key: 'label:Mail from address',
    card: 'notifications.mail',
    label: 'Mail from address',
    keywords: ['mail server', 'sender', 'smtp', 'e-mail', 'email'],
  },
];

/** The path a row's catalog entry is filed under, from what the row knows of itself. */
export const rowKey = (path: string | undefined, label: string) => path ?? `label:${label}`;

/** The words a catalog entry is drawn with on its page, as `IndexedRow` fields. */
export interface IndexInputs {
  /** The theme the browser keeps: the Theme row's value. */
  themeLabel: string;
  /** Every path the server lists, for the families (`events.record.*`) whose rows are its paths. */
  paths?: readonly string[];
  /** The modules that are on; an entry of another module is not in the index. */
  modulesOn?: ReadonlySet<string>;
  /** The box's modules: their switches and the rows the ones that are on contribute. */
  modules?: readonly ModuleInfo[];
}

/** A card by its id: the catalogue's, or one a module adds (`moduleSearch`). */
export function searchCardOf(id: SearchCardId, modules: readonly ModuleInfo[]): SearchCard {
  if (id in SEARCH_CARDS) return SEARCH_CARDS[id as CardId];
  // A module's tab card is `module:<id>`; the id it had before (`module:<id>:module`) finds it too.
  const parsed = parseModuleCardId(id);
  const wanted = parsed ? moduleCardId(parsed.module, parsed.target) : id;
  const added = moduleSearch(modules).cards.find((card) => card.id === wanted);
  return added
    ? { id: added.id, page: added.page, title: added.title, href: added.href, adminOnly: true }
    : { id, page: [], title: null, href: `${settings}/modules`, adminOnly: true };
}

/** The entries of the modules, as catalogue entries: found while the box has them, as the catalogue's. */
export function moduleEntries(modules: readonly ModuleInfo[]): CatalogEntry[] {
  return moduleSearch(modules).entries.map((entry) => ({
    key: entry.key,
    card: entry.card as SearchCardId,
    label: entry.label,
    keywords: entry.keywords,
  }));
}

/** The words of some texts; a hyphenated word is also there joined up: "pre-roll" → "preroll". */
const join = (texts: readonly (string | undefined | null)[]) =>
  texts.flatMap((text) => {
    if (!text) return [];
    const joined = (text.match(/[\p{L}\p{N}]+(?:-[\p{L}\p{N}]+)+/gu) ?? []).map((compound) =>
      words(compound).join(''),
    );
    return [...words(text), ...joined];
  });

/**
 * The saved value of a row, as read: "30 days", "Protect low quality". Not the unsaved edit, so a
 * card stays in the results while its value is being typed.
 */
function valueText(entry: CatalogEntry, scope: SavedSettings, inputs: IndexInputs): string {
  if (entry.key === 'label:Theme') return inputs.themeLabel;
  if (entry.key.startsWith('label:')) return '';
  const stored = scope.stored(entry.key);
  if (!stored) return '';
  const value = stored.value;
  const word = describeValue(value, stored.unit);
  const choice = choiceText(value);
  const option = entry.options?.find((label) => words(label).join(' ') === words(choice).join(' '));
  return option ?? word;
}

/**
 * The search index of the global settings: one row per catalog entry the server lists, with the
 * words of its label, options, current value, card and page, help and keywords.
 */
export function buildIndex(scope: SavedSettings, inputs: IndexInputs): IndexedRow<SearchCardId>[] {
  const modules = inputs.modules ?? [];
  // Detection (1f Task 4) is found until the box says it is off everywhere, as its rows are drawn.
  const shown = modulesDrawn(inputs.modulesOn ?? new Set(), modules);
  // The analysis budget is found while any module of recorded footage is on, as it is drawn.
  const drawn = [...shown].some((id) => id !== DETECTION) ? new Set([...shown, ANY_TIER2]) : shown;
  return [...CATALOG, ...moduleEntries(modules)].flatMap((entry): IndexedRow<SearchCardId>[] => {
    if (entry.module !== undefined && !drawn.has(entry.module)) return [];
    if (entry.family) {
      // A row per listed path of the family, found by its kind's words and the family's own.
      const card = searchCardOf(entry.card, modules);
      return (inputs.paths ?? [])
        .filter((path) => entryHolds(entry, path))
        .map((path) => {
          const stored = scope.stored(path);
          const pair = parseEventRecordPath(path);
          return {
            key: path,
            card: entry.card,
            fields: {
              label: join([pair ? kindLabel(pair.kind) : null]),
              option: join(entry.options ?? []),
              value: join([stored ? describeValue(stored.value, stored.unit) : null]),
              title: join([card.title]),
              place: join(card.page),
              help: join([entry.help, stored?.description]),
              keyword: join([entry.label, ...entry.keywords]),
            },
          };
        });
    }
    const path = entry.key.startsWith('label:') ? null : entry.key;
    if (path !== null && !scope.stored(path)) return [];
    if (entry.needs && !scope.stored(entry.needs)) return [];
    const card = searchCardOf(entry.card, modules);
    const stored = path === null ? undefined : scope.stored(path);
    return [
      {
        key: entry.key,
        card: entry.card,
        fields: {
          label: join([entry.label]),
          // A row revealed by a choice is not always drawn: its label weighs as an option.
          option: join([...(entry.options ?? []), ...(entry.revealed ?? [])]),
          value: join([valueText(entry, scope, inputs)]),
          title: join([card.title]),
          place: join(card.page),
          help: join([entry.help, stored?.description]),
          keyword: join(entry.keywords),
        },
      },
    ];
  });
}

/** The rows a highlight of `key` lights up: its own and those of the other paths it edits. */
export function highlightKeys(keys: readonly string[]): Set<string> {
  const lit = new Set(keys);
  for (const entry of CATALOG) {
    if (!keys.includes(entry.key)) continue;
    for (const path of entry.alsoPaths ?? []) lit.add(path);
    if (entry.parent) lit.add(entry.parent);
  }
  return lit;
}

/**
 * The rows a jump to `key` may land on, best first: the row itself, a row that shows the same
 * setting another way (the space limit as a size), the row that reveals it. Which of them is
 * drawn depends on the values.
 */
export function jumpCandidates(key: string): string[] {
  const entry = CATALOG.find((candidate) => candidate.key === key);
  return [key, ...(entry?.alsoPaths ?? []), ...(entry?.parent ? [entry.parent] : [])];
}
