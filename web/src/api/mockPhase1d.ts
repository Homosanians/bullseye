/*
 * The mock's Phase 1d routes: zones, the review feed and intelligence. The best frames and the
 * snapshots are JPEGs and the mock serves none: `bestFrameUrl` and `snapshotUrl` give the address,
 * and the image loader shows its empty state, as it does for 1c's stills. Kept apart from mock.ts as
 * mockPhase1b.ts and mockPhase1c.ts are. All data is made up, from a fixed seed (no `Math.random`),
 * and the 200 review items hang off the mock's clock, so a test with a fixed clock sees the same feed.
 *
 * Refusals: an item the user may not see is a 404; a missing right on an item they see, or on a
 * camera that exists, is a 403; an unknown camera is a 404.
 *
 * What the mock gives, for tests and the gallery:
 * - `gate` has an alert zone "Gate" (person, evenings) and an exclude zone "Street"; every other
 *   camera has no zones;
 * - the review feed holds 200 items over 7 days, about a fifth of them alerts. An item holds 1 to 3
 *   objects, some from `server_analytics` and some from `onvif_profile_m`; the two sources are never
 *   pooled: an item's labels count each source and label apart, and a pair of objects of the two
 *   sources at one moment is linked;
 * - what a user may see is the 1b mock's own rule (passed in as `maySeeCamera`), so the live-only
 *   user (`?as=live`, `ben`) sees `gate` items only;
 * - reviewed marks and wrong-detection marks are kept per user; `ann` has marked three items wrong;
 * - intelligence is for administrators (`ManageSystem`): the host runs on `openvino-gpu`, `gantry`
 *   sheds 120 frames an hour, `yard` is a PTZ camera that is looking away, and `shed` is off.
 */
import { feedFilterQuery } from './client';
import {
  DETECTOR_LABELS,
  FEED_DEFAULT_LIMIT,
  FEED_MARK_MAX,
  FEED_MAX_LIMIT,
  FEED_SHOWS,
  FEED_UNREVIEWED_CAP,
  FEED_VIEW_NAME_MAX,
  FEED_VIEWS_MAX,
  type FeedRow,
  type FeedView,
  type FeedViewDraft,
  PHASE_1D_ROUTES,
  ZONES_MAX,
  ZONE_KINDS,
  ZONE_POINTS_MAX,
  ALERT_RULES_MAX,
  PROBLEM_BUILTIN_RULE,
  RULE_MUTE_MAX_MINUTES,
  RULE_NAME_MAX,
  RULE_STAYS_MAX_SECONDS,
  RULE_STAYS_MIN_SECONDS,
  type AlertRule,
  type BoxEventModel,
  type AlertRuleDraft,
  type ApiRoutes,
  type DetectorLabel,
  type FieldError,
  type IntelligenceStatus,
  type ObjectModel,
  type ReviewItemModel,
  type Zone,
} from './types';
import type { MockEventFacts } from './mockFilters';
import { mockOverlapsTimeOfDay, mockTimeOfDayOf } from './mockTimeOfDay';
import { catalogueModel, createMockModels } from './mockModels';
import {
  MOCK_ALERT_RULES,
  forbidden,
  invalid,
  mockIsCameraStatus,
  noContent,
  notFound,
  ok,
  problem,
  type Answer,
} from './mockPhase1b';
import { SEARCH_CAMERAS, generator } from './mockPhase1c';

export type Phase1dHandlers = {
  [Key in (typeof PHASE_1D_ROUTES)[number]]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

export interface Phase1dEnv {
  /** The mock's clock, in Unix milliseconds. */
  now: number;
  /** The 1b mock's own rule for what the signed-in user sees of a camera (`GET events`). */
  maySeeCamera(cameraId: string): boolean;
  /** Whether the signed-in user may play back this camera's footage (`ViewRecordings`). */
  mayPlayBack(cameraId: string): boolean;
  /** Whether the signed-in user may edit this camera's settings (`EditDeviceSettings`). */
  mayEditDevice(cameraId: string): boolean;
  /** Whether the signed-in user holds `ManageSystem`. */
  mayManageSystem(): boolean;
  /** The signed-in user's id: the marks are kept under it. */
  userId(): string;
  /** Whether the box has this camera. */
  hasCamera(cameraId: string): boolean;
  /** The demo's camera events: the feed lists them as events, detections and built-in alerts. */
  cameraEvents?: () => readonly BoxEventModel[];
  /** The box's zone, the wall clock of `timeOfDayFrom` and `timeOfDayTo`; UTC when not given. */
  zone?: () => string;
  /** The model `detection.model` names now (the model library's In use); the default's when not given. */
  detectionModel?: () => string;
  /** Whether the camera's events of this type are ticked Alert (the built-in rule's condition). */
  countsEvent?: (cameraId: string, source: string, kind: string) => boolean;
  /** `feed?filter=`: whether a row passes a saved filter; null when the user may not use it. */
  savedFilter?: (filterId: string, event: MockEventFacts) => boolean | null;
  /** Whether a saved filter's events are critical (its urgency rule on at critical): its feed comes critical first. */
  savedCritical?: (filterId: string) => boolean;
}

const DAY_MS = 86_400_000;
const ITEM_COUNT = 200;
const HISTORY_DAYS = 7;
const ALERT_SHARE = 0.2;
const SEED = 20_261_025;
const SERVER = 'server_analytics';
const CAMERA = 'onvif_profile_m';
const MODEL = 'yolo11n';
const MODEL_VERSION = '1';
/** What one stored wrong-detection mark weighs on disk, in the mock. */
const WRONG_MARK_BYTES = 61_440;
const NAME_MAX = 40;
const MIN_BOX_HEIGHT_MAX = 30;
const SCHEDULE_DAY = /^[01]{24}$/;
const CAMERA_IDS = Object.keys(SEARCH_CAMERAS);
/** The camera the mock calls a PTZ one in the intelligence figures (the 1b mock's own). */
const PTZ_CAMERA = 'yard';

const GATE_ZONES: readonly Zone[] = [
  {
    id: 'zone-gate',
    name: 'Gate',
    kind: 'alert',
    points: [
      { x: 0.12, y: 0.35 },
      { x: 0.62, y: 0.3 },
      { x: 0.7, y: 0.9 },
      { x: 0.1, y: 0.92 },
    ],
    labels: ['person'],
    // Evenings: 18:00 to 22:59 on every day.
    schedule: Array.from({ length: 7 }, () => `${'0'.repeat(18)}${'1'.repeat(5)}0`),
    minBoxHeight: null,
    color: 'status-warning',
  },
  {
    id: 'zone-street',
    name: 'Street',
    kind: 'exclude',
    points: [
      { x: 0.7, y: 0.0 },
      { x: 1.0, y: 0.0 },
      { x: 1.0, y: 0.5 },
      { x: 0.7, y: 0.45 },
    ],
    labels: [],
    schedule: null,
    minBoxHeight: 5,
    color: 'status-neutral',
  },
];

interface StoredItem {
  item: Omit<ReviewItemModel, 'reviewed' | 'wrong'>;
  objects: ObjectModel[];
}

const iso = (ms: number) => new Date(ms).toISOString();

/** The 200 items, newest first. The same on every call. */
function makeItems(now: number): StoredItem[] {
  const random = generator(SEED);
  const pick = <Value>(values: readonly Value[]): Value => {
    const found = values[Math.floor(random() * values.length)];
    if (found === undefined) throw new Error('Nothing to pick');
    return found;
  };
  const starts = Array.from({ length: ITEM_COUNT }, () =>
    Math.floor(now - random() * HISTORY_DAYS * DAY_MS),
  ).sort((a, b) => b - a);

  return starts.map((startMs, index): StoredItem => {
    const id = `rev-${String(index + 1).padStart(4, '0')}`;
    const camera = pick(CAMERA_IDS);
    const alert = random() < ALERT_SHARE;
    const endMs = startMs + 5000 + Math.floor(random() * 55_000);
    const objects: ObjectModel[] = Array.from(
      { length: 1 + Math.floor(random() * 3) },
      (_, at): ObjectModel => {
        const server = random() < 0.6;
        const label = server
          ? pick<DetectorLabel>(DETECTOR_LABELS)
          : pick<DetectorLabel>(['person', 'vehicle']);
        const objectStartMs = startMs + Math.floor(random() * 2000);
        const objectEndMs = endMs - Math.floor(random() * 2000);
        const span = Math.max(objectEndMs - objectStartMs, 1000);
        const left = 0.1 + random() * 0.5;
        const top = 0.2 + random() * 0.4;
        const path = Array.from({ length: 6 }, (_unused, step) => ({
          t: Math.round((span * step) / 5),
          x1: Math.round((left + step * 0.04) * 1000) / 1000,
          y1: Math.round((top + step * 0.02) * 1000) / 1000,
          x2: Math.round((left + 0.12 + step * 0.04) * 1000) / 1000,
          y2: Math.round((top + 0.3 + step * 0.02) * 1000) / 1000,
        }));
        return {
          id: `obj-${String(index + 1).padStart(4, '0')}-${String(at + 1)}`,
          camera,
          source: server ? SERVER : CAMERA,
          label,
          subLabel: null,
          start: iso(objectStartMs),
          end: iso(objectEndMs),
          maxScore: Math.round((0.5 + random() * 0.49) * 100) / 100,
          zones:
            alert && camera === 'gate'
              ? [{ zone: 'zone-gate', in: iso(objectStartMs), out: iso(objectEndMs) }]
              : [],
          path,
          bestFrame: server ? iso(objectStartMs + Math.floor(span * 0.4)) : null,
          model: server ? MODEL : null,
          modelVersion: server ? MODEL_VERSION : null,
          ptzAway: server && camera === PTZ_CAMERA && random() < 0.15,
          links: [],
        };
      },
    );

    // The first pair of two sources is the same moment seen twice: one link, held by both ends.
    const fromServer = objects.find((object) => object.source === SERVER);
    const fromCamera = objects.find((object) => object.source === CAMERA);
    if (fromServer && fromCamera) {
      const score = Math.round((0.6 + random() * 0.35) * 100) / 100;
      fromServer.links.push({ objectId: fromCamera.id, reason: 'same_moment', score });
      fromCamera.links.push({ objectId: fromServer.id, reason: 'same_moment', score });
    }

    // Source and label are kept apart: one entry for each pair, never pooled.
    const counted = new Map<string, { source: string; label: string; count: number }>();
    for (const object of objects) {
      const key = `${object.source}|${object.label}`;
      const found = counted.get(key);
      if (found) found.count += 1;
      else counted.set(key, { source: object.source, label: object.label, count: 1 });
    }
    const best = objects
      .filter((object) => object.bestFrame !== null)
      .sort((a, b) => (b.maxScore ?? 0) - (a.maxScore ?? 0))[0];

    return {
      item: {
        id,
        camera,
        start: iso(startMs),
        end: iso(endMs),
        severity: alert ? 'alert' : 'detection',
        labels: [...counted.values()],
        bestFrame: best?.bestFrame ? { objectId: best.id, at: best.bestFrame } : null,
      },
      objects,
    };
  });
}

/** What is wrong with a zone list; each failure is one field error with a plain message. */
function zoneErrors(zones: Zone[]): FieldError[] {
  const errors: FieldError[] = [];
  if (zones.length > ZONES_MAX) {
    errors.push({ path: 'zones', message: `At most ${String(ZONES_MAX)} zones.` });
  }
  const names = new Set<string>();
  const ids = new Set<string>();
  zones.forEach((zone, at) => {
    const path = (field: string) => `zones[${String(at)}].${field}`;
    const name = typeof zone.name === 'string' ? zone.name.trim() : '';
    if (name.length < 1 || name.length > NAME_MAX) {
      errors.push({
        path: path('name'),
        message: `A name is 1 to ${String(NAME_MAX)} characters.`,
      });
    } else if (names.has(name)) {
      errors.push({ path: path('name'), message: 'Another zone has this name.' });
    }
    names.add(name);
    if (zone.id !== '' && ids.has(zone.id)) {
      errors.push({ path: path('id'), message: 'Another zone has this id.' });
    }
    ids.add(zone.id);
    if (!ZONE_KINDS.includes(zone.kind)) {
      errors.push({ path: path('kind'), message: 'Choose alert, exclude or motion mask.' });
    }
    const points = Array.isArray(zone.points) ? zone.points : [];
    if (
      points.length < 3 ||
      points.length > ZONE_POINTS_MAX ||
      points.some((point) => !(point.x >= 0 && point.x <= 1) || !(point.y >= 0 && point.y <= 1))
    ) {
      errors.push({
        path: path('points'),
        message: `A zone has 3 to ${String(ZONE_POINTS_MAX)} points, each from 0 to 1.`,
      });
    }
    const labels = Array.isArray(zone.labels) ? zone.labels : [];
    if (labels.some((label) => !DETECTOR_LABELS.includes(label))) {
      errors.push({ path: path('labels'), message: 'Choose person, vehicle or animal.' });
    } else if (zone.kind !== 'alert' && labels.length > 0) {
      errors.push({ path: path('labels'), message: 'Only an alert zone has labels.' });
    }
    if (
      zone.schedule !== null &&
      !(
        Array.isArray(zone.schedule) &&
        zone.schedule.length === 7 &&
        zone.schedule.every((day) => SCHEDULE_DAY.test(day))
      )
    ) {
      errors.push({
        path: path('schedule'),
        message: 'A schedule is 7 days of 24 hours, each 0 or 1.',
      });
    }
    if (
      zone.minBoxHeight !== null &&
      !(zone.minBoxHeight >= 0 && zone.minBoxHeight <= MIN_BOX_HEIGHT_MAX)
    ) {
      errors.push({
        path: path('minBoxHeight'),
        message: `The smallest box is empty or 0 to ${String(MIN_BOX_HEIGHT_MAX)} percent.`,
      });
    }
    if (typeof zone.color !== 'string' || zone.color === '') {
      errors.push({ path: path('color'), message: 'Choose a colour.' });
    }
  });
  return errors;
}

const anyPick = (): { include: string[]; leaveOut: string[] } => ({ include: [], leaveOut: [] });

/**
 * The demo's rules as day one made them (the matrix's `MOCK_ALERT_RULES`), and "Camera alarms": the
 * built-in camera events rule as the camera alarms conversion left it (F8 item 7), an ordinary rule
 * whose filter names the kinds the Alert column ticked (the camera's analytics and its tamper).
 */
function makeRules(): AlertRule[] {
  const base = (id: string, name: string, position: number): AlertRule => ({
    id,
    name,
    enabled: true,
    builtin: null,
    conditions: {
      cameras: anyPick(),
      zones: { include: [], leaveOut: [] },
      labels: anyPick(),
      sources: anyPick(),
      kinds: anyPick(),
    },
    trigger: { kind: 'enters', staysSeconds: null },
    schedule: null,
    minScore: null,
    urgency: 'normal',
    push: true,
    cooldownSeconds: null,
    ptzAwayWholeFrame: false,
    position,
    summary: 'Any object seen anywhere, on every camera',
    hiddenCameras: 0,
    mutedUntil: null,
  });
  const rules = MOCK_ALERT_RULES.map((rule, at) => base(rule.id, rule.name, at));
  const gate = rules.find((rule) => rule.id === 'rule-gate');
  if (gate) {
    // Made from the Gate's alert zone on day one: its labels and hours.
    gate.conditions.cameras.include = ['gate'];
    gate.conditions.zones.include = [{ name: null, id: GATE_ZONES[0]?.id ?? 'zone-gate' }];
    gate.conditions.labels.include = [...(GATE_ZONES[0]?.labels ?? [])];
    gate.schedule = GATE_ZONES[0]?.schedule ? [...GATE_ZONES[0].schedule] : null;
    gate.summary = 'Person enters Gate, on 1 camera';
  }
  const alarms = base('rule-camera-events', 'Camera alarms', rules.length);
  alarms.conditions.sources = { include: ['onvif_profile_m', 'onvif_profile_t'], leaveOut: [] };
  alarms.conditions.kinds = {
    include: ['face', 'intrusion', 'line_cross', 'person', 'plate', 'tamper', 'vehicle'],
    leaveOut: [],
  };
  alarms.push = false;
  alarms.summary = "The camera's analytics and tamper, on every camera";
  return [...rules, alarms];
}

const SCHEDULE_MESSAGE = 'Must be seven days of 24 hours, each 0 or 1, Monday first.';
const isWeek = (days: string[]) => days.length === 7 && days.every((day) => SCHEDULE_DAY.test(day));

/** The field errors of a drafted rule, as the server words them. */
function ruleErrors(draft: AlertRuleDraft, others: AlertRule[]): FieldError[] {
  const errors: FieldError[] = [];
  const name = typeof draft.name === 'string' ? draft.name : '';
  if (name.trim().length === 0 || name.length > RULE_NAME_MAX) {
    errors.push({ path: 'name', message: `Must be 1 to ${String(RULE_NAME_MAX)} characters.` });
  } else if (others.some((rule) => rule.name.toLowerCase() === name.toLowerCase())) {
    errors.push({ path: 'name', message: 'Another rule has this name.' });
  }
  const stays = draft.trigger.staysSeconds;
  if (
    draft.trigger.kind === 'stays' &&
    (stays === null || stays < RULE_STAYS_MIN_SECONDS || stays > RULE_STAYS_MAX_SECONDS)
  ) {
    errors.push({
      path: 'trigger.staysSeconds',
      message: `Must be ${String(RULE_STAYS_MIN_SECONDS)} to ${String(RULE_STAYS_MAX_SECONDS)} seconds.`,
    });
  }
  if (draft.schedule !== null && !isWeek(draft.schedule)) {
    errors.push({ path: 'schedule', message: SCHEDULE_MESSAGE });
  }
  if (draft.minScore !== null && (draft.minScore < 0 || draft.minScore > 1)) {
    errors.push({ path: 'minScore', message: 'Must be 0 to 1.' });
  }
  return errors;
}

export function createMockPhase1d(env: Phase1dEnv): {
  handlers: Phase1dHandlers;
  /** The rules and every user's views as the old routes leave them, for the filters mock (F5a). */
  alertRules: () => readonly AlertRule[];
  feedViews: () => ReadonlyMap<string, readonly FeedView[]>;
  /** The feed's row of an event (its object's event), for "Why is this here?". */
  feedEvent: (eventId: string) => FeedRow | undefined;
  /** A zone's name by its id, on any camera; the id when there is none. */
  zoneName: (zoneId: string) => string;
  /** Whether the model library has a model present for every task (1f Q7). */
  modelsPresent: (tasks: readonly string[]) => boolean;
  /** Whether the model catalogue has a model of every task, present or not. */
  modelsCatalogued: (tasks: readonly string[]) => boolean;
} {
  const rules = makeRules();
  const mutes = new Map<string, Map<string, number>>();
  const muteOf = (ruleId: string) => {
    const until = mutes.get(env.userId())?.get(ruleId);
    return until !== undefined && until > env.now ? new Date(until).toISOString() : null;
  };
  const ruleModel = (rule: AlertRule): AlertRule => ({
    ...structuredClone(rule),
    mutedUntil: muteOf(rule.id),
  });
  const missingRule = () => notFound('The alert rule was not found');
  let nextRule = 1;
  const stored = makeItems(env.now);
  const zones = new Map<string, Zone[]>([
    ['gate', GATE_ZONES.map((zone) => structuredClone(zone))],
  ]);
  let nextZone = 1;
  // The alert zones' rules: the rule made from each, while it still names that zone alone.
  const fromZone = new Map<string, string>([[GATE_ZONES[0]?.id ?? 'zone-gate', 'rule-gate']]);
  const ruleOfZone = (cameraId: string, zoneId: string): AlertRule | null => {
    const rule = rules.find((one) => one.id === fromZone.get(zoneId));
    if (!rule) return null;
    const { cameras, zones: picked } = rule.conditions;
    const alone =
      cameras.include.length === 1 &&
      cameras.include[0] === cameraId &&
      cameras.leaveOut.length === 0 &&
      picked.include.length === 1 &&
      picked.include[0]?.id === zoneId &&
      picked.leaveOut.length === 0;
    return alone ? rule : null;
  };
  const zoneModel = (cameraId: string, zone: Zone): Zone => {
    const rule = zone.kind === 'alert' ? ruleOfZone(cameraId, zone.id) : null;
    if (rule === null) return structuredClone(zone);
    return {
      ...structuredClone(zone),
      labels: [...rule.conditions.labels.include] as Zone['labels'],
      schedule: rule.schedule === null ? null : [...rule.schedule],
      ruleId: rule.id,
    };
  };
  const zoneRule = (cameraId: string, zone: Zone): AlertRule => {
    const taken = (name: string) =>
      rules.some((rule) => rule.name.toLowerCase() === name.toLowerCase());
    let name = zone.name;
    for (let n = 2; taken(name); n++) name = `${zone.name} ${String(n)}`;
    return {
      position: rules.length,
      id: `rule-${String(nextRule++)}`,
      name,
      enabled: true,
      builtin: null,
      conditions: {
        cameras: { include: [cameraId], leaveOut: [] },
        zones: { include: [{ name: null, id: zone.id }], leaveOut: [] },
        labels: { include: [...zone.labels], leaveOut: [] },
        sources: { include: [], leaveOut: [] },
        kinds: { include: [], leaveOut: [] },
      },
      trigger: { kind: 'enters', staysSeconds: null },
      schedule: zone.schedule === null ? null : [...zone.schedule],
      minScore: null,
      urgency: 'normal',
      push: true,
      cooldownSeconds: null,
      ptzAwayWholeFrame: false,
      summary: `Any object enters ${zone.name}, on 1 camera`,
      hiddenCameras: 0,
      mutedUntil: null,
    };
  };

  /** Wrong-detection ids (review item ids), each under the user who marked them. */
  const wrong = new Map<string, Set<string>>([
    ['ann', new Set(['rev-0010', 'rev-0030', 'rev-0050'])],
  ]);
  const marksOf = (marks: Map<string, Set<string>>) => {
    const own = marks.get(env.userId()) ?? new Set<string>();
    marks.set(env.userId(), own);
    return own;
  };

  const wrongCount = () => [...wrong.values()].reduce((sum, ids) => sum + ids.size, 0);

  const intelligence = (): IntelligenceStatus => {
    const count = wrongCount();
    // The model loaded is the one detection.model names, its facts the library's catalogue entry.
    const inUse = env.detectionModel?.() ?? MODEL;
    const entry = catalogueModel(inUse);
    return {
      running: true,
      siteId: 'site-mock-0001',
      device: 'openvino-gpu',
      model: inUse,
      modelVersion: entry?.version ?? MODEL_VERSION,
      modelLoaded: true,
      models: [
        {
          name: inUse,
          version: entry?.version ?? MODEL_VERSION,
          family: entry?.family ?? 'yolo',
          licence: entry?.licence ?? 'Apache-2.0',
          trainingData: entry?.trainingData ?? 'COCO 2017',
          refused: null,
        },
        {
          name: 'mock-large',
          version: '0.9',
          family: 'yolo',
          licence: 'Apache-2.0',
          trainingData: 'COCO',
          refused: 'The file does not match its pinned SHA-256.',
        },
      ],
      gpuBusy: 0.35,
      gpuMemoryBytes: 1_288_490_188,
      capacityEstimate: 6,
      wrongDetections: { count, bytes: count * WRONG_MARK_BYTES },
      cameras: [
        {
          camera: 'gate',
          enabled: true,
          wake: ['motion', 'camera_events'],
          decodeMsPerFrame: 4.2,
          inferenceMs: 11.5,
          decodedFps: 5,
          rateInForce: 5,
          shedFramesHour: 0,
          feed: 'open',
          ptzAway: false,
          lowerSubFpsAdvised: false,
          note: null,
        },
        {
          camera: PTZ_CAMERA,
          enabled: true,
          wake: ['motion'],
          decodeMsPerFrame: 3.1,
          inferenceMs: 10.9,
          decodedFps: 5,
          rateInForce: 5,
          shedFramesHour: 0,
          feed: 'open',
          ptzAway: true,
          lowerSubFpsAdvised: false,
          note: null,
        },
        {
          camera: 'gantry',
          enabled: true,
          wake: ['camera_events'],
          decodeMsPerFrame: 7.8,
          inferenceMs: 12.4,
          decodedFps: 3,
          rateInForce: 2,
          shedFramesHour: 120,
          feed: 'open',
          ptzAway: false,
          lowerSubFpsAdvised: true,
          note: null,
        },
        {
          camera: 'shed',
          enabled: false,
          wake: ['camera_events'],
          decodeMsPerFrame: null,
          inferenceMs: null,
          decodedFps: null,
          rateInForce: null,
          shedFramesHour: null,
          feed: null,
          ptzAway: false,
          lowerSubFpsAdvised: false,
          note: 'Detection is off for this camera.',
        },
      ],
    };
  };

  // The Alerts feed: an alert row per object of each alert item, under the rules in
  // turn (the built-in rule apart); a detection row per object; every event the same rows.
  const ruled = rules.filter((rule) => rule.builtin === null);
  const feedRows: FeedRow[] = stored.flatMap((entry, at) =>
    entry.objects.map((object, n): FeedRow => {
      const rule = ruled[(at + n) % ruled.length] as AlertRule;
      return {
        id: `feed-${object.id}`,
        show: 'alert',
        cameraId: object.camera,
        start: object.start,
        end: object.end,
        eventId: `event-${object.id}`,
        objectId: object.id,
        reviewItemId: entry.item.id,
        source: object.source,
        kind: object.label,
        label: object.label,
        score: object.maxScore,
        zones: object.zones.map((zone) => zone.zone),
        ruleId: rule.id,
        ruleName: rule.name,
        urgency: rule.urgency,
        trigger: 'enters',
        pushed: rule.push,
        bestFrame: object.bestFrame === null ? undefined : `objects/${object.id}/best-frame`,
      };
    }),
  );
  const alertIds = new Set(
    stored.filter((entry) => entry.item.severity === 'alert').map((entry) => entry.item.id),
  );
  const alerts = feedRows.filter(
    (row) => row.reviewItemId !== null && alertIds.has(row.reviewItemId),
  );
  const alertById = new Map(alerts.map((row) => [row.id, row]));
  const feedReviewed = new Map<string, Set<string>>();
  const views = new Map<string, FeedView[]>();
  let nextView = 1;
  const viewsOf = () => {
    const own = views.get(env.userId()) ?? [];
    views.set(env.userId(), own);
    return own;
  };
  const seenAlert = (id: string): FeedRow | undefined => {
    const row = alertById.get(id);
    return row?.cameraId && env.maySeeCamera(row.cameraId) ? row : undefined;
  };
  const passes = (row: FeedRow, query: URLSearchParams) => {
    const pick = (name: string, value: string | null | undefined) => {
      const include = query.getAll(name);
      const leaveOut = query.getAll(`not${name.charAt(0).toUpperCase()}${name.slice(1)}`);
      return (
        (include.length === 0 || (value != null && include.includes(value))) &&
        (value == null || !leaveOut.includes(value))
      );
    };
    const names = (zone: string) => [zone, `name:${zoneName(zone)}`];
    const zoneIn = query.getAll('zone');
    const zoneOut = query.getAll('notZone');
    const zones = row.zones.flatMap(names).map((zone) => zone.toLowerCase());
    const urgency = query.get('urgency');
    const from = query.get('from');
    const to = query.get('to');
    const timeOfDay = mockTimeOfDayOf(query);
    return (
      (timeOfDay === null ||
        (timeOfDay !== 'invalid' &&
          mockOverlapsTimeOfDay(
            Date.parse(row.start),
            row.end === null ? env.now : Date.parse(row.end),
            timeOfDay,
            env.zone?.() ?? 'UTC',
          ))) &&
      (from === null || Date.parse(row.start) >= Date.parse(from)) &&
      (to === null || Date.parse(row.start) < Date.parse(to)) &&
      pick('camera', row.cameraId) &&
      pick('label', row.label) &&
      pick('source', row.source) &&
      pick('kind', row.kind) &&
      pick('rule', row.ruleId) &&
      savedPasses(row, query.get('filter')) &&
      (zoneIn.length === 0 || zoneIn.some((zone) => zones.includes(zone.toLowerCase()))) &&
      !zoneOut.some((zone) => zones.includes(zone.toLowerCase())) &&
      (urgency === null || row.urgency === urgency)
    );
  };
  const zoneName = (id: string) =>
    [...zones.values()].flat().find((zone) => zone.id === id)?.name ?? id;
  const savedPasses = (row: FeedRow, filterId: string | null) =>
    filterId === null ||
    env.savedFilter?.(filterId, {
      cameraId: row.cameraId,
      source: row.source,
      kind: row.kind ?? row.label ?? '',
      label: row.label,
      score: row.score,
      start: row.start,
      zones: row.zones.flatMap((zone) => [zone, zoneName(zone)]),
    }) === true;
  const viewErrors = (draft: FeedViewDraft, others: FeedView[]): FieldError[] => {
    const name = typeof draft.name === 'string' ? draft.name : '';
    if (name.trim().length === 0 || name.length > FEED_VIEW_NAME_MAX || name.trim() !== name) {
      return [{ path: 'name', message: `Must be 1 to ${String(FEED_VIEW_NAME_MAX)} characters.` }];
    }
    if (others.some((view) => view.name.toLowerCase() === name.toLowerCase())) {
      return [{ path: 'name', message: 'Another of your views has this name.' }];
    }
    const urgency: unknown = draft.filter?.urgency;
    if (urgency != null && urgency !== 'normal' && urgency !== 'critical') {
      return [{ path: 'filter.urgency', message: 'Choose normal or critical.' }];
    }
    return [];
  };

  const models = createMockModels({
    mayManageSystem: () => env.mayManageSystem(),
    detectionModel: () => env.detectionModel?.() ?? 'yolo26n',
  });

  const handlers: Phase1dHandlers = {
    ...models.handlers,

    'GET devices/{id}/zones': (_request, id) => {
      if (!env.hasCamera(id)) return notFound('No such camera');
      if (!env.maySeeCamera(id)) return forbidden();
      return ok(
        200,
        (zones.get(id) ?? []).map((zone) => zoneModel(id, zone)),
      );
    },

    'PUT devices/{id}/zones': (request, id) => {
      if (!env.hasCamera(id)) return notFound('No such camera');
      if (!env.mayEditDevice(id)) return forbidden();
      if (!Array.isArray(request)) {
        return invalid('The zones cannot be used', [{ path: 'zones', message: 'Send a list.' }]);
      }
      const errors = zoneErrors(request);
      if (errors.length > 0) return invalid('The zones cannot be used', errors);
      // A saved alert zone's labels and hours are its rule's (15f): others are refused at the field.
      const before = zones.get(id) ?? [];
      const wasAlert = (zoneId: string) =>
        before.some((zone) => zone.id === zoneId && zone.kind === 'alert');
      const owned: FieldError[] = [];
      request.forEach((zone, at) => {
        const rule = zone.kind === 'alert' && wasAlert(zone.id) ? ruleOfZone(id, zone.id) : null;
        if (rule === null) return;
        // The rule's values, or the zone's stored ones (a tab read before the rule was edited), change nothing.
        const stored = before.find((one) => one.id === zone.id);
        const words = `Edit it in the alert rule ${rule.name}.`;
        const sorted = (labels: readonly string[]) => JSON.stringify([...labels].sort());
        const sent = sorted(zone.labels);
        if (
          sent !== sorted(rule.conditions.labels.include) &&
          sent !== sorted(stored?.labels ?? [])
        ) {
          owned.push({ path: `zones[${String(at)}].labels`, message: words });
        }
        const hours = JSON.stringify(zone.schedule);
        if (
          hours !== JSON.stringify(rule.schedule) &&
          hours !== JSON.stringify(stored?.schedule ?? null)
        ) {
          owned.push({ path: `zones[${String(at)}].schedule`, message: words });
        }
      });
      if (owned.length > 0) return invalid('The zones cannot be used', owned);
      const kept = request.map((zone) => {
        const wire: Zone = structuredClone(zone);
        delete wire.ruleId;
        return {
          ...wire,
          name: zone.name.trim(),
          id: zone.id === '' ? `zone-new-${String(nextZone++)}` : zone.id,
        };
      });
      // A removed alert zone takes its rule; a new one makes its own, push on.
      for (const zone of before) {
        if (zone.kind !== 'alert' || kept.some((one) => one.id === zone.id && one.kind === 'alert'))
          continue;
        const rule = ruleOfZone(id, zone.id);
        if (rule) rules.splice(rules.indexOf(rule), 1);
        fromZone.delete(zone.id);
      }
      for (const zone of kept) {
        if (zone.kind !== 'alert' || wasAlert(zone.id) || fromZone.has(zone.id)) continue;
        if (rules.length >= ALERT_RULES_MAX) break;
        const rule = zoneRule(id, zone);
        rules.splice(rules.length - 1, 0, rule);
        rules.forEach((one, position) => {
          one.position = position;
        });
        fromZone.set(zone.id, rule.id);
      }
      zones.set(id, kept);
      return ok(
        200,
        kept.map((zone) => zoneModel(id, zone)),
      );
    },

    'DELETE intelligence/wrong-detections': () => {
      if (!env.mayManageSystem()) return forbidden();
      wrong.clear();
      return noContent;
    },

    'GET intelligence': () => (env.mayManageSystem() ? ok(200, intelligence()) : forbidden()),

    'GET alert-rules': () => ok(200, rules.map(ruleModel)),
    'POST alert-rules': (request) => {
      if (!env.mayManageSystem()) return forbidden();
      const errors = ruleErrors(request, rules);
      if (rules.length >= ALERT_RULES_MAX) {
        errors.push({ path: '', message: `At most ${String(ALERT_RULES_MAX)} alert rules.` });
      }
      if (errors.length > 0) return invalid('The alert rule cannot be used', errors);
      const rule: AlertRule = {
        ...structuredClone(request),
        id: `rule-${String(nextRule++)}`,
        builtin: null,
        position: rules.length,
        summary: request.name,
        hiddenCameras: 0,
        mutedUntil: null,
      };
      rules.push(rule);
      return ok(201, ruleModel(rule));
    },
    'PUT alert-rules/{id}': (request, id) => {
      if (!env.mayManageSystem()) return forbidden();
      const at = rules.findIndex((rule) => rule.id === id);
      const existing = rules[at];
      if (!existing) return missingRule();
      const errors = ruleErrors(
        request,
        rules.filter((rule) => rule.id !== id),
      );
      if (errors.length > 0) return invalid('The alert rule cannot be used', errors);
      const rule: AlertRule = {
        ...existing,
        ...structuredClone(request),
        id,
        builtin: existing.builtin,
        position: existing.position,
      };
      rules[at] = rule;
      return ok(200, ruleModel(rule));
    },
    'DELETE alert-rules/{id}': (_request, id) => {
      if (!env.mayManageSystem()) return forbidden();
      const at = rules.findIndex((rule) => rule.id === id);
      const existing = rules[at];
      if (!existing) return missingRule();
      if (existing.builtin !== null) {
        return problem(409, 'A built-in rule cannot be deleted', {
          type: PROBLEM_BUILTIN_RULE,
          detail: 'Switch it off instead.',
        });
      }
      rules.splice(at, 1);
      return noContent;
    },
    'PUT alert-rules/order': (request) => {
      if (!env.mayManageSystem()) return forbidden();
      const ids = request.ids;
      const whole =
        ids.length === rules.length &&
        new Set(ids).size === ids.length &&
        rules.every((rule) => ids.includes(rule.id));
      if (!whole) {
        return invalid('The order cannot be used', [
          { path: 'ids', message: "Send every rule's id once." },
        ]);
      }
      rules.sort((a, b) => ids.indexOf(a.id) - ids.indexOf(b.id));
      rules.forEach((rule, position) => {
        rule.position = position;
      });
      return ok(200, rules.map(ruleModel));
    },
    'POST alert-rules/preview': (request) => {
      if (!env.mayManageSystem()) return forbidden();
      const errors = ruleErrors({ ...request, name: request.name || 'Draft' }, []);
      if (errors.length > 0) return invalid('The alert rule cannot be used', errors);
      // The stored detections of the last 24 h that the drafted conditions pass, newest first.
      const since = env.now - 86_400_000;
      const passesPick = (pick: { include: string[]; leaveOut: string[] }, value: string | null) =>
        (pick.include.length === 0 || (value !== null && pick.include.includes(value))) &&
        (value === null || !pick.leaveOut.includes(value));
      const inZone = (pick: { name: string | null; id: string | null }, ids: string[]) =>
        ids.some((id) =>
          pick.id !== null
            ? pick.id === id
            : zoneName(id).toLowerCase() === (pick.name ?? '').toLowerCase(),
        );
      const { cameras, zones: picked, labels } = request.conditions;
      const matched =
        request.builtin != null
          ? []
          : feedRows
              .filter(
                (row) =>
                  Date.parse(row.start) >= since &&
                  row.cameraId !== null &&
                  env.maySeeCamera(row.cameraId) &&
                  passesPick(cameras, row.cameraId) &&
                  passesPick(labels, row.label) &&
                  (picked.include.length === 0 ||
                    picked.include.some((pick) => inZone(pick, row.zones))) &&
                  !picked.leaveOut.some((pick) => inZone(pick, row.zones)),
              )
              .sort((a, b) => Date.parse(b.start) - Date.parse(a.start));
      return ok(200, {
        count: matched.length,
        estimated: false,
        rows: matched.slice(0, 50).map((row) => ({
          cameraId: row.cameraId ?? '',
          at: row.start,
          trigger: picked.include.length > 0 ? request.trigger.kind : 'no_zone',
          label: row.label ?? '',
          zones: [...row.zones],
          objectId: row.objectId,
          eventId: row.eventId ?? row.id,
        })),
        staysApproximate: request.trigger.kind === 'stays',
      });
    },
    'GET alert-rules/{id}/summary': (_request, id) =>
      rules.some((rule) => rule.id === id)
        ? ok(200, { matchesToday: 0, lastMatch: null })
        : missingRule(),
    'PUT alert-rules/{id}/mute': (request, id) => {
      if (!rules.some((rule) => rule.id === id)) return missingRule();
      const minutes = request.minutes;
      if (!Number.isInteger(minutes) || minutes < 1 || minutes > RULE_MUTE_MAX_MINUTES) {
        return invalid('The mute cannot be used', [
          { path: 'minutes', message: `Must be 1 to ${String(RULE_MUTE_MAX_MINUTES)} minutes.` },
        ]);
      }
      const until = env.now + minutes * 60_000;
      const own = mutes.get(env.userId()) ?? new Map<string, number>();
      own.set(id, until);
      mutes.set(env.userId(), own);
      return ok(200, { mutedUntil: new Date(until).toISOString() });
    },
    'DELETE alert-rules/{id}/mute': (_request, id) => {
      if (!rules.some((rule) => rule.id === id)) return missingRule();
      mutes.get(env.userId())?.delete(id);
      return noContent;
    },
    'GET feed': (_request, _id, query) => {
      const show = query.get('show') ?? 'alerts';
      const reviewedState = query.get('reviewed') ?? 'all';
      const limit = Number(query.get('limit') ?? FEED_DEFAULT_LIMIT);
      const errors: FieldError[] = [];
      if (!(FEED_SHOWS as readonly string[]).includes(show)) {
        errors.push({ path: 'show', message: 'Choose alerts, detections or all.' });
      }
      if (reviewedState !== 'all' && reviewedState !== 'unreviewed') {
        errors.push({ path: 'reviewed', message: 'Choose unreviewed or all.' });
      }
      if (!Number.isInteger(limit) || limit < 1 || limit > FEED_MAX_LIMIT) {
        errors.push({
          path: 'limit',
          message: `Must be a whole number from 1 to ${String(FEED_MAX_LIMIT)}.`,
        });
      }
      if (errors.length > 0) return invalid('The query cannot be used', errors);
      const savedId = query.get('filter');
      if (savedId !== null && env.savedFilter !== undefined) {
        const probe = { cameraId: null, source: '', kind: '', label: null, score: null, start: '' };
        if (env.savedFilter(savedId, probe) === null) return notFound('The filter was not found');
      }
      const mine = feedReviewed.get(env.userId()) ?? new Set<string>();
      const visibleRows = (show === 'alerts' ? alerts : feedRows)
        .filter((row) => row.cameraId !== null && env.maySeeCamera(row.cameraId))
        .map((row): FeedRow => {
          if (show === 'alerts')
            return { ...row, zones: [...row.zones], reviewed: mine.has(row.id) };
          // A detection or an event names no rule.
          const rest: FeedRow = { ...row };
          delete rest.ruleId;
          delete rest.ruleName;
          delete rest.urgency;
          delete rest.trigger;
          delete rest.pushed;
          return {
            ...rest,
            id: rest.objectId ?? rest.id,
            show: show === 'all' ? 'event' : 'detection',
            zones: [...rest.zones],
          };
        });
      // The demo's camera events too: every one but a status report under All events, the camera's analytics of a
      // detector label under Detections, and the types ticked Alert as the built-in rule's alerts.
      const builtin = rules.find((rule) => rule.builtin !== null);
      const eventRows = (env.cameraEvents?.() ?? []).flatMap((event): FeedRow[] => {
        const cameraId = event.cameraId;
        if (cameraId === null || !env.maySeeCamera(cameraId)) return [];
        // A camera's status reports (its processor load) are in Logs only, never in the feed.
        if (mockIsCameraStatus(event.source, event.kind)) return [];
        const kept =
          show === 'all' ||
          (show === 'detections'
            ? event.source === 'onvif_profile_m' &&
              (DETECTOR_LABELS as readonly string[]).includes(event.kind)
            : builtin !== undefined &&
              env.countsEvent?.(cameraId, event.source, event.kind) === true);
        if (!kept) return [];
        const base: FeedRow = {
          id: `event-row-${event.id}`,
          show: show === 'alerts' ? 'alert' : show === 'all' ? 'event' : 'detection',
          cameraId,
          start: event.start,
          end: event.end,
          eventId: event.id,
          objectId: null,
          reviewItemId: null,
          source: event.source,
          kind: event.kind,
          label: null,
          score: null,
          zones: [],
        };
        return show === 'alerts' && builtin !== undefined
          ? [
              {
                ...base,
                ruleId: builtin.id,
                ruleName: builtin.name,
                urgency: builtin.urgency,
                trigger: 'enters',
                pushed: builtin.push,
                reviewed: mine.has(base.id),
              },
            ]
          : [base];
      });
      // A saved filter's events keep the critical lane (E2 review): critical when its urgency rule says so.
      const lane =
        savedId !== null && show === 'all'
          ? (row: FeedRow): FeedRow => ({
              ...row,
              urgency: env.savedCritical?.(savedId) === true ? 'critical' : 'normal',
            })
          : (row: FeedRow) => row;
      // Critical first, then newest; the cursor is a place in that order, found before the filter.
      const ordered = [...visibleRows, ...eventRows]
        .map(lane)
        .sort(
          (a, b) =>
            Number(b.urgency === 'critical') - Number(a.urgency === 'critical') ||
            b.start.localeCompare(a.start),
        );
      const before = query.get('before');
      const at = before === null ? -1 : ordered.findIndex((row) => row.id === before);
      const kept = ordered.filter((row) => passes(row, query));
      const rest = (at < 0 ? ordered : ordered.slice(at + 1)).filter(
        (row) => passes(row, query) && (reviewedState === 'all' || row.reviewed !== true),
      );
      // The camera's rolls, as the search gives them: the box's defaults (`events.pre_roll` 5 s,
      // `events.post_roll` 10 s), the mock keeping no override of them.
      const items = rest
        .slice(0, limit)
        .map((row) =>
          row.cameraId === null ? row : { ...row, preRollMs: 5_000, postRollMs: 10_000 },
        );
      const groups =
        show === 'alerts' && before === null
          ? [...new Set(kept.map((row) => row.ruleId ?? ''))].map((ruleId) => {
              const of = kept.filter((row) => row.ruleId === ruleId);
              return {
                ruleId,
                name: rules.find((rule) => rule.id === ruleId)?.name ?? of[0]?.ruleName ?? '',
                count: of.length,
                unreviewed: of.filter((row) => row.reviewed !== true).length,
              };
            })
          : undefined;
      return ok(200, {
        items,
        ...(rest.length > limit ? { next: items[items.length - 1]?.id } : {}),
        ...(groups ? { groups } : {}),
      });
    },
    'GET feed/unreviewed-count': () => {
      const mine = feedReviewed.get(env.userId()) ?? new Set<string>();
      const count = alerts.filter(
        (row) => row.cameraId !== null && env.maySeeCamera(row.cameraId) && !mine.has(row.id),
      ).length;
      return ok(200, {
        count: Math.min(count, FEED_UNREVIEWED_CAP),
        more: count > FEED_UNREVIEWED_CAP,
      });
    },
    'POST feed/reviewed': (request) => {
      const mine = feedReviewed.get(env.userId()) ?? new Set<string>();
      feedReviewed.set(env.userId(), mine);
      const ids = request.ids;
      if ((ids === undefined) === (request.before === undefined)) {
        return invalid('The request cannot be used', [
          { path: 'ids', message: 'Give the ids, or a time before which every row is marked.' },
        ]);
      }
      if (ids !== undefined && ids.length > FEED_MARK_MAX) {
        return invalid('The ids cannot be used', [
          { path: 'ids', message: `At most ${String(FEED_MARK_MAX)} ids.` },
        ]);
      }
      const query = request.filter ? feedFilterQuery(request.filter) : new URLSearchParams();
      const chosen =
        ids !== undefined
          ? ids.filter((id) => seenAlert(id) !== undefined)
          : alerts
              .filter(
                (row) =>
                  row.cameraId !== null &&
                  env.maySeeCamera(row.cameraId) &&
                  row.start < (request.before ?? '') &&
                  passes(row, query),
              )
              .map((row) => row.id);
      const fresh = [...new Set(chosen)].filter((id) => !mine.has(id));
      fresh.forEach((id) => mine.add(id));
      return ok(200, { marked: fresh.length });
    },
    'PUT feed/{alertId}/reviewed': (_request, id) => {
      if (!seenAlert(id)) return notFound('The alert was not found');
      const mine = feedReviewed.get(env.userId()) ?? new Set<string>();
      mine.add(id);
      feedReviewed.set(env.userId(), mine);
      return noContent;
    },
    'DELETE feed/{alertId}/reviewed': (_request, id) => {
      if (!seenAlert(id)) return notFound('The alert was not found');
      feedReviewed.get(env.userId())?.delete(id);
      return noContent;
    },
    'POST feed/{alertId}/false-alarm': (_request, id) => {
      const row = seenAlert(id);
      if (!row?.cameraId) return notFound('The alert was not found');
      if (!env.mayPlayBack(row.cameraId)) return forbidden();
      const mine = feedReviewed.get(env.userId()) ?? new Set<string>();
      mine.add(id);
      feedReviewed.set(env.userId(), mine);
      const recorded = row.reviewItemId !== null && row.source === 'server_analytics';
      if (recorded && row.reviewItemId !== null) marksOf(wrong).add(row.reviewItemId);
      return ok(200, { reviewed: true, recorded });
    },
    'DELETE feed/{alertId}/false-alarm': (_request, id) => {
      const row = seenAlert(id);
      if (!row?.cameraId) return notFound('The alert was not found');
      if (!env.mayPlayBack(row.cameraId)) return forbidden();
      feedReviewed.get(env.userId())?.delete(id);
      if (row.reviewItemId !== null) marksOf(wrong).delete(row.reviewItemId);
      return noContent;
    },
    'GET feed/{alertId}/why': (_request, id) => {
      const row = seenAlert(id);
      if (!row) return notFound('The alert was not found');
      const rule = rules.find((one) => one.id === row.ruleId);
      return ok(200, {
        alertId: row.id,
        ruleId: row.ruleId ?? '',
        ruleName: rule?.name ?? row.ruleName ?? '',
        ruleExists: rule !== undefined,
        ...(rule ? { conditions: rule.summary } : {}),
        urgency: row.urgency ?? 'normal',
        matched: {
          zones: row.zones.map((zone) => ({ id: zone, name: zoneName(zone) })),
          label: row.label,
          score: row.score,
          trigger: row.trigger ?? 'enters',
          scheduled: rule?.schedule != null,
        },
        push: rule?.push
          ? { state: 'pushed', reasons: [] }
          : { state: 'not-sent', reasons: [rule ? 'push-off' : 'rule-deleted'] },
      });
    },
    'GET feed-views': () => ok(200, structuredClone(viewsOf())),
    'POST feed-views': (request) => {
      const own = viewsOf();
      if (own.length >= FEED_VIEWS_MAX) {
        return invalid('The view cannot be used', [
          { path: 'name', message: `At most ${String(FEED_VIEWS_MAX)} views.` },
        ]);
      }
      const errors = viewErrors(request, own);
      if (errors.length > 0) return invalid('The view cannot be used', errors);
      const view: FeedView = {
        id: `view-${String(nextView++)}`,
        name: request.name,
        filter: structuredClone(request.filter ?? {}),
        position: own.length,
      };
      own.push(view);
      return ok(201, structuredClone(view));
    },
    'PUT feed-views/{id}': (request, id) => {
      const own = viewsOf();
      const view = own.find((one) => one.id === id);
      if (!view) return notFound('The view was not found');
      const errors = viewErrors(
        request,
        own.filter((one) => one.id !== id),
      );
      if (errors.length > 0) return invalid('The view cannot be used', errors);
      view.name = request.name;
      view.filter = structuredClone(request.filter ?? {});
      return ok(200, structuredClone(view));
    },
    'DELETE feed-views/{id}': (_request, id) => {
      const own = viewsOf();
      const at = own.findIndex((one) => one.id === id);
      if (at < 0) return notFound('The view was not found');
      own.splice(at, 1);
      return noContent;
    },
    'PUT feed-views/order': (request) => {
      const own = viewsOf();
      const ids = request.ids;
      if (
        !Array.isArray(ids) ||
        ids.length !== own.length ||
        new Set(ids).size !== ids.length ||
        !own.every((view) => ids.includes(view.id))
      ) {
        return invalid('The order cannot be used', [
          { path: 'ids', message: 'Name each of your views once.' },
        ]);
      }
      const ordered = ids.map((viewId, position) => {
        const view = own.find((one) => one.id === viewId) as FeedView;
        view.position = position;
        return view;
      });
      views.set(env.userId(), ordered);
      return ok(200, structuredClone(ordered));
    },
  };

  const feedEvent = (eventId: string) => feedRows.find((row) => row.eventId === eventId);
  return {
    handlers,
    alertRules: () => rules,
    feedViews: () => views,
    feedEvent,
    zoneName,
    modelsPresent: models.present,
    modelsCatalogued: models.catalogued,
  };
}
