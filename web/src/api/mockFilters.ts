/*
 * The filters routes in the mock: its own in-memory filters. The built-ins, the mock's
 * alert rules as public filters and each user's feed views as their private filters are read as the old
 * routes leave them (the server's sync); filters made here are kept here. Subscriptions, rules and places
 * are the mock's own. The notice log lists, for each subscription, the newest matches of its filter as if
 * they had been sent (the mock sends nothing).
 *
 * The mock applies the conditions it can (`mockPasses`): camera, source, kind, object with its least
 * score, zone and time of day and week, and OR groups of them. The stateful ones (dwell, moving, first step,
 * count, line) and `counted` read facts the mock does not keep: they pass.
 */
import {
  FILTER_ALL_EVENTS_ID,
  FILTER_CONDITIONS_MAX,
  FILTER_DETECTIONS_ID,
  FILTER_NAME_MAX,
  FILTER_SUMMARY_COUNT_CAP,
  FILTER_SUMMARY_MAX,
  FILTER_SYSTEM_PREFIX,
  FILTERS_PRIVATE_MAX,
  FILTERS_ROUTES,
  NOTICE_LEVELS,
  PROBLEM_AUDIENCE_PUBLIC_ONLY,
  PROBLEM_BUILTIN_RULE,
  PROBLEM_MODULE_FILTER,
  PROBLEM_FILTER_IN_USE,
  PROBLEM_RULES_PUBLIC_ONLY,
  PROBLEM_RULE_EXISTS,
  PROBLEM_TOO_MANY_TESTS,
  SUBSCRIPTION_BREAK_MAX_S,
  SUBSCRIPTION_CHANNELS,
  type AlertRule,
  type ApiRoutes,
  type CameraFollowRule,
  type BoxEventModel,
  type FeedView,
  type FieldError,
  type FilterCondition,
  type FilterListGroup,
  type FilterConditions,
  type FilterPlace,
  type FilterRule,
  type FilterAudience,
  type FilterSubscription,
  type NoticeLevel,
  type FilterZonePick,
  type ZoneUser,
  type RulePick,
  type RuleZonePick,
  type SavedFilter,
} from './types';
import { forbidden, invalid, noContent, notFound, ok, problem, type Answer } from './mockPhase1b';

const CHOSEN: FilterAudience = { audience: 'chosen', channels: null, level: null };

export type FiltersHandlers = {
  [Key in (typeof FILTERS_ROUTES)[number]]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

export interface FiltersEnv {
  /** The mock's clock, in Unix milliseconds. */
  now: number;
  /** Starts with public filters that have a Mode condition, which Settings › Modes lists. */
  modeFilters?: boolean;
  /** The signed-in user's id. */
  userId(): string;
  /** The groups of the modules that are on: a module that is off has none, and its filters are not listed. */
  moduleGroups?: () => readonly FilterListGroup[];
  /** Whether the signed-in user is an admin (public filters, rules, others' subscriptions). */
  isAdmin(): boolean;
  /** What the signed-in user sees of a camera. */
  maySeeCamera(cameraId: string): boolean;
  /** The mock's alert rules, as the old routes leave them. */
  alertRules(): readonly AlertRule[];
  /** Every user's feed views, as the old routes leave them. */
  feedViews(): ReadonlyMap<string, readonly FeedView[]>;
  /** The demo's camera events, for the preview. */
  cameraEvents?: () => readonly BoxEventModel[];
  /** One event as a filter reads it, for "Why is this here?"; null when there is none. */
  eventFacts?: (eventId: string) => MockEventFacts | null;
  /** The signed-in user's name, for the notices of "Why is this here?". */
  userName?: () => string;
  /** Every user's id: who a filter's audience "everyone" reaches. */
  userIds?: () => readonly string[];
  /** A zone's name by its id, for the zones an event entered ("Why is this here?"). */
  zoneName?: (zoneId: string) => string | undefined;
  /** A camera's name, or undefined for no such camera (a follow rule names a camera). */
  cameraName?: (cameraId: string) => string | undefined;
  /** Whether a camera's follow rule waits for the camera to come back after a follow. */
  waitingForReturn?: (cameraId: string) => boolean;
  /** Why a camera may not follow, in the box's words; null when it may (a follow rule's camera). */
  followRefusal?: (cameraId: string) => string | null;
  /** Whether a camera follows everything, with no filter (`autotrack.follow_everything`). */
  followsEverything?: (cameraId: string) => boolean;
  /** Switches a camera's Everything on, or off where its own layer holds it. */
  setFollowsEverything?: (cameraId: string, on: boolean) => void;
  /**
   * A module's refusals of one of its own conditions (a sentence the worker could not
   * read), each at a path inside the condition (`text`); none for a kind no module checks.
   */
  conditionErrors?: (condition: FilterCondition) => FieldError[];
}

const DAY_MS = 86_400_000;

/**
 * The mock's stand-in for the box's `CameraNoticeReach` (`GET filters/notifying`), kept to its
 * cases: a system filter by its trigger (camera offline, back online and a camera event's own
 * row are about a camera), any other by its camera conditions, an OR group's when any group lets
 * the camera through. Screens never match: they read the route.
 */
function mockNotifiesAbout(filter: SavedFilter, cameraId: string): boolean {
  if (filter.builtIn?.startsWith(FILTER_SYSTEM_PREFIX) === true) {
    const trigger = filter.builtIn.slice(FILTER_SYSTEM_PREFIX.length);
    return (
      trigger === 'camera_offline' ||
      trigger === 'camera_online' ||
      /^(camera_stream_|recording_)/.test(trigger) ||
      trigger.includes('.')
    );
  }
  return mockCovers(filter, cameraId);
}

/** As the box's `FilterConditions.Covers`: every camera condition lets the camera through, some OR group does. */
function mockCovers(filter: SavedFilter, cameraId: string): boolean {
  const passes = (group: readonly FilterCondition[]): boolean =>
    group.every((condition) =>
      condition.kind === 'camera'
        ? (condition.include.length === 0 || condition.include.includes(cameraId)) &&
          !condition.leaveOut.includes(cameraId)
        : condition.kind === 'any_of'
          ? condition.groups.some(passes)
          : true,
    );
  return filter.conditions !== null && passes(filter.conditions.all);
}
/** The stateful kinds: the server counts them at the time and never re-checks them. */
const isFactKind = (kind: FilterCondition['kind']) =>
  ['dwell', 'moving', 'first_step', 'count', 'line'].includes(kind);
const CREATED = '2026-10-01T08:00:00.000Z';

/** What the mock knows of an event to test a filter on it. */
export interface MockEventFacts {
  cameraId: string | null;
  source: string;
  kind: string;
  /** The object's label (a detection's), or null. */
  label: string | null;
  /** The object's score, 0 to 1, or null. */
  score: number | null;
  start: string;
  /** The zones it was in, by id or name. */
  zones?: readonly string[];
  /** A weak detection: below the camera's least score, found only by a filter that asks for it. */
  weak?: boolean;
}

/**
 * Whether a group lets a weak detection through, as the server decides: it asks for a least
 * confidence of its own, or it holds OR groups, which each decide for themselves.
 */
const admitsWeak = (group: readonly FilterCondition[]) =>
  group.some(
    (condition) =>
      (condition.kind === 'label' && condition.minConfidence !== undefined) ||
      condition.kind === 'any_of',
  );

/**
 * The demo's weak detections, a few below the least score in the last hours on the first camera
 * that has events; no screen shows them, only a filter's preview that asks for them.
 */
export function mockWeakEvents(now: number, cameraId: string | null): MockWeakEvent[] {
  if (cameraId === null) return [];
  const at = (hours: number) => new Date(now - hours * 3_600_000).toISOString();
  return [
    { id: 'weak-1', cameraId, label: 'person', score: 0.25, start: at(1) },
    { id: 'weak-2', cameraId, label: 'person', score: 0.35, start: at(3) },
    { id: 'weak-3', cameraId, label: 'car', score: 0.18, start: at(5) },
  ];
}

export interface MockWeakEvent {
  id: string;
  cameraId: string;
  label: string;
  score: number;
  start: string;
}

const pickPasses = (
  include: readonly string[],
  leaveOut: readonly string[],
  value: string | null,
) =>
  (include.length === 0 || (value !== null && include.includes(value))) &&
  (value === null || !leaveOut.includes(value));

/** Whether an event passes the conditions, as far as the mock can tell (see the file's note). */
export function mockPasses(conditions: FilterConditions | null, event: MockEventFacts): boolean {
  if (conditions === null) return false;
  const one = (condition: FilterCondition): boolean => {
    switch (condition.kind) {
      case 'camera':
        return pickPasses(condition.include, condition.leaveOut, event.cameraId);
      case 'source':
        return pickPasses(condition.include, condition.leaveOut, event.source);
      case 'kind':
        return (
          pickPasses(condition.include, condition.leaveOut, event.kind) ||
          (event.label !== null && pickPasses(condition.include, condition.leaveOut, event.label))
        );
      case 'label':
        // With no label named, any detected object: what Detections is.
        return (
          (event.label !== null || isDetectorKind(event)) &&
          pickPasses(condition.include, condition.leaveOut, event.label ?? event.kind) &&
          (condition.minConfidence === undefined ||
            event.score === null ||
            event.score >= condition.minConfidence)
        );
      case 'zone': {
        const zones = event.zones ?? [];
        const named = (pick: FilterZonePick) => zones.includes(pick.id ?? pick.name ?? '');
        return (
          (condition.include.length === 0 || condition.include.some(named)) &&
          !condition.leaveOut.some(named)
        );
      }
      case 'time': {
        const at = new Date(event.start);
        const day = (at.getUTCDay() + 6) % 7;
        return condition.days[day]?.[at.getUTCHours()] === '1';
      }
      case 'any_of':
        return condition.groups.some(passesGroup);
      // The mock's events are from before modes existed: no mode, so no Mode condition passes.
      case 'mode':
        return false;
      // The mock's events carry no appearance read, and it keeps no sentence's vector:
      // these pass nothing, as the box's do without one.
      case 'attribute':
      case 'describes':
        return false;
      default:
        return true;
    }
  };
  // A weak detection passes only a group that asks for it.
  const passesGroup = (group: readonly FilterCondition[]): boolean =>
    (event.weak !== true || admitsWeak(group)) && group.every(one);
  return passesGroup(conditions.all);
}

/** A camera event of a detector's label (the demo's analytics): an object, with its kind as the label. */
const isDetectorKind = (event: MockEventFacts) =>
  ['person', 'car', 'animal', 'bicycle', 'motorcycle', 'truck', 'face', 'license_plate'].includes(
    event.kind,
  );

const zonePicks = (picks: readonly RuleZonePick[]): FilterZonePick[] =>
  picks.map((pick) => (pick.id !== null ? { id: pick.id } : { name: pick.name ?? '' }));

function pickCondition(
  kind: 'camera' | 'source' | 'kind' | 'label',
  pick: RulePick | undefined,
): FilterCondition[] {
  if (!pick || (pick.include.length === 0 && pick.leaveOut.length === 0)) return [];
  return [{ kind, include: [...pick.include], leaveOut: [...pick.leaveOut] }];
}

function zoneCondition(pick: RulePick<RuleZonePick> | undefined): FilterCondition[] {
  if (!pick || (pick.include.length === 0 && pick.leaveOut.length === 0)) return [];
  return [{ kind: 'zone', include: zonePicks(pick.include), leaveOut: zonePicks(pick.leaveOut) }];
}

function countConditions(all: readonly FilterCondition[]): number {
  return all.reduce(
    (sum, condition) =>
      sum +
      (condition.kind === 'any_of'
        ? condition.groups.reduce((inner, group) => inner + countConditions(group), 0)
        : 1),
    0,
  );
}

export interface MockFilters {
  handlers: FiltersHandlers;
  /** A module's own filter, as the server makes one with a list; renamed and dropped with the list only. */
  ofModule: {
    make: (module: string, name: string, conditions: FilterConditions) => string;
    rename: (id: string, name: string) => void;
    drop: (id: string) => void;
  };
  /**
   * Whether an event passes a saved filter I may use (its stored conditions, never the reader's
   * cut: a camera list emptied by hiding is not "any"); null when there is no such filter for me.
   */
  passes: (filterId: string, event: MockEventFacts) => boolean | null;
  /** Whether a saved filter is one I may use (`feed?filter=` answers 404 otherwise). */
  usable: (filterId: string) => boolean;
  /** Whether a filter's urgency rule is on at critical: its events are critical (the server's verdicts, simply). */
  critical: (filterId: string) => boolean;
  /** The filters I may use that refer to a zone of a camera, as the box's `ZoneUses`. */
  zoneUsers: (cameraId: string, zone: { id: string; name: string }) => ZoneUser[];
  /** The name of the filter whose rule a camera follows by, or null (the settings refuse Everything beside it). */
  followFilterName: (cameraId: string) => string | null;
}

/** Whether conditions can pass an event of the camera: each camera condition takes it, each OR group in one branch. */
function coversCamera(conditions: readonly FilterCondition[], cameraId: string): boolean {
  return conditions.every((condition) => {
    if (condition.kind === 'camera') {
      return (
        (condition.include.length === 0 || condition.include.includes(cameraId)) &&
        !condition.leaveOut.includes(cameraId)
      );
    }
    if (condition.kind === 'any_of') {
      return condition.groups.some((group) => coversCamera(group, cameraId));
    }
    return true;
  });
}

/** Every zone a filter's conditions pick, to include or to leave out, inside OR groups too. */
function zonePicksOf(conditions: readonly FilterCondition[]): FilterZonePick[] {
  return conditions.flatMap((condition): FilterZonePick[] => {
    switch (condition.kind) {
      case 'zone':
        return [...condition.include, ...condition.leaveOut];
      case 'dwell':
      case 'moving':
        return [...condition.zones, ...(condition.leaveOut ?? [])];
      case 'first_step':
        return condition.leaveOut ?? [];
      case 'count':
        return condition.zones;
      case 'any_of':
        return condition.groups.flatMap(zonePicksOf);
      default:
        return [];
    }
  });
}

export function createMockFilters(env: FiltersEnv): MockFilters {
  const builtIn = (id: string, name: string, key: string, all: FilterCondition[]): SavedFilter => ({
    id,
    name,
    visibility: 'public',
    builtIn: key,
    ownerUserId: null,
    createdBy: null,
    conditions: { version: 1, all },
    revision: 1,
    created: CREATED,
    updated: CREATED,
    hiddenCameras: 0,
  });
  const builtIns = [
    builtIn(FILTER_ALL_EVENTS_ID, 'All events', 'all_events', []),
    builtIn(FILTER_DETECTIONS_ID, 'Detections', 'detections', [
      { kind: 'label', include: [], leaveOut: [] },
    ]),
    // The system filters: a notice's own, listed last, never placed.
    ...(
      [
        ['camera_offline', 'Camera offline'],
        ['camera_online', 'Camera back online'],
        ['recorder_unreachable', 'Recorder unreachable'],
        ['storage_problem', 'Storage problem'],
        ['bullseye_offline', 'Bullseye offline'],
      ] as const
    ).map(([trigger, name], at) =>
      builtIn(
        `0000000000000000000000000000001${String(at)}`,
        name,
        `${FILTER_SYSTEM_PREFIX}${trigger}`,
        [
          { kind: 'source', include: ['system'], leaveOut: [] },
          { kind: 'kind', include: [trigger], leaveOut: [] },
        ],
      ),
    ),
    // Camera and recording health: each problem and its recovery (the end of the same kind).
    ...(
      [
        ['camera_stream_down', 'Camera stream down'],
        ['camera_stream_down_ended', 'Camera stream back'],
        ['camera_stream_flapping', 'Camera stream keeps dropping'],
        ['camera_stream_flapping_ended', 'Camera stream steady again'],
        ['recording_degraded', 'Recording low quality only'],
        ['recording_degraded_ended', 'Recording full quality again'],
        ['recording_gaps', 'Recording has gaps'],
        ['recording_gaps_ended', 'Recording without gaps again'],
        ['cameras_down_together', 'Cameras down together'],
        ['cameras_down_together_ended', 'Cameras back together'],
        ['mode_changed', 'Mode changed'],
        ['update_ended', 'Automatic update ended'],
        ['access_token_expiring', 'Access token expiring'],
      ] as const
    ).map(([trigger, name], at) =>
      builtIn(
        `0000000000000000000000000000002${String(at)}`,
        name,
        `${FILTER_SYSTEM_PREFIX}${trigger}`,
        [
          { kind: 'source', include: ['system'], leaveOut: [] },
          { kind: 'kind', include: [trigger.replace(/_ended$/, '')], leaveOut: [] },
        ],
      ),
    ),
  ];
  /** Filters made or changed through these routes, by id; a rule's or view's is kept here once changed. */
  const own = new Map<string, SavedFilter>();
  const deleted = new Set<string>();
  const places = new Map<string, FilterPlace[]>();
  const subscriptions = new Map<string, FilterSubscription>();
  const rules = new Map<string, FilterRule>();
  /** Filters whose audience is everyone, and who left one ("filter user"): never given it again. */
  const audiences = new Map<string, FilterAudience>();
  const left = new Set<string>();
  let lastTest: number | null = null;
  let next = 1;
  const newId = (prefix: string) => `${prefix}-${String(next++)}`;
  const at = () => new Date(env.now).toISOString();
  /** A level as sent: an older app's urgent is critical. */
  const levelOf = (sent: unknown): NoticeLevel =>
    sent === 'urgent' ? 'critical' : sent === 'important' || sent === 'critical' ? sent : 'normal';
  /** The filter's urgency: its urgency rule's level, normal with none (the rules' off switch does not move it). */
  const urgencyOf = (filterId: string): NoticeLevel => {
    const rule = [...rules.values()].find(
      (one) => one.filterId === filterId && one.kind === 'urgency',
    );
    return rule === undefined ? 'normal' : levelOf(rule.params?.level);
  };
  /** A subscription as the box sends it: its filter's urgency, and the level its nudge makes of it. */
  const shown = (subscription: FilterSubscription): FilterSubscription => {
    const urgency = urgencyOf(subscription.filterId);
    const at = Math.min(2, Math.max(0, NOTICE_LEVELS.indexOf(urgency) + subscription.nudge));
    return { ...structuredClone(subscription), urgency, level: NOTICE_LEVELS[at] ?? 'normal' };
  };
  /** The nudge a write gives: the one sent; else, from an older app's level, the one that keeps it; else kept, or 0. */
  const nudgeOf = (
    request: { nudge?: number; level?: NoticeLevel },
    filterId: string,
    before: FilterSubscription | undefined,
  ): number =>
    request.nudge ??
    (request.level !== undefined
      ? NOTICE_LEVELS.indexOf(request.level) - NOTICE_LEVELS.indexOf(urgencyOf(filterId))
      : (before?.nudge ?? 0));

  for (const rule of env.alertRules()) {
    const kinds = rule.builtin === null ? ['urgency', 'keep_footage'] : ['urgency'];
    for (const kind of kinds) {
      const id = `${rule.id}-${kind}`;
      rules.set(id, {
        id,
        filterId: rule.id,
        kind,
        // The old rule's urgency is its filter's.
        params: kind === 'urgency' ? { level: rule.urgency } : {},
        on: rule.enabled,
        offUntil: null,
        madeByUserId: null,
        created: CREATED,
        updated: CREATED,
      });
    }
  }

  if (env.modeFilters === true) {
    for (const [id, name, mode] of [
      ['00000000000000000000000000000301', 'Away', 'away'],
      ['00000000000000000000000000000302', 'Vehicles in the yard while nobody is home', 'away'],
      ['00000000000000000000000000000303', 'Deliveries', 'home'],
      ['00000000000000000000000000000304', 'Evening', 'home'],
    ] as const) {
      own.set(id, {
        id,
        name,
        visibility: 'public',
        builtIn: null,
        ownerUserId: null,
        createdBy: null,
        conditions: { version: 1, all: [{ kind: 'mode', include: [mode] }] },
        revision: 1,
        created: CREATED,
        updated: CREATED,
        hiddenCameras: 0,
      });
    }
  }
  const fromRule = (rule: AlertRule): SavedFilter => ({
    id: rule.id,
    name: rule.name,
    visibility: 'public',
    builtIn: null,
    ownerUserId: null,
    createdBy: null,
    conditions: {
      version: 1,
      all: [
        ...pickCondition('camera', rule.conditions.cameras),
        ...pickCondition('source', rule.conditions.sources),
        ...pickCondition('kind', rule.conditions.kinds),
        ...pickCondition('label', rule.conditions.labels),
        ...zoneCondition(rule.conditions.zones),
        // As the box's migration writes an Enters rule with zones: "entered them moving". The
        // editor opens it as the zones in the camera list with "Only moving objects" on.
        ...(rule.trigger.kind === 'enters' && rule.conditions.zones.include.length > 0
          ? [{ kind: 'moving' as const, zones: zonePicks(rule.conditions.zones.include) }]
          : []),
      ],
    },
    revision: 1,
    created: CREATED,
    updated: CREATED,
    hiddenCameras: 0,
  });
  const fromView = (userId: string, view: FeedView): SavedFilter => ({
    id: view.id,
    name: view.name,
    visibility: 'private',
    builtIn: null,
    ownerUserId: userId,
    createdBy: userId,
    conditions: {
      version: 1,
      all: [
        ...pickCondition('camera', view.filter.cameras),
        ...pickCondition('source', view.filter.sources),
        ...pickCondition('kind', view.filter.kinds),
        {
          kind: 'label',
          include: [...(view.filter.labels?.include ?? [])],
          leaveOut: [...(view.filter.labels?.leaveOut ?? [])],
        },
        ...zoneCondition(view.filter.zones),
      ],
    },
    revision: 1,
    created: CREATED,
    updated: CREATED,
    hiddenCameras: 0,
  });

  /** Every filter, private ones of every user included, in the order they came. */
  const all = (): SavedFilter[] => {
    const found = new Map<string, SavedFilter>();
    for (const filter of builtIns) found.set(filter.id, filter);
    for (const rule of env.alertRules()) found.set(rule.id, fromRule(rule));
    for (const [userId, views] of env.feedViews()) {
      for (const view of views) {
        // A view with a rule or urgency list has no filter form (the server leaves it pending).
        if ((view.filter.rules?.include.length ?? 0) > 0 || view.filter.urgency) continue;
        found.set(view.id, fromView(userId, view));
      }
    }
    for (const filter of own.values()) found.set(filter.id, filter);
    return [...found.values()].filter((filter) => !deleted.has(filter.id));
  };
  const usable = (filter: SavedFilter) =>
    filter.ownerUserId === null || filter.ownerUserId === env.userId();
  const find = (id: string) => all().find((filter) => filter.id === id);
  const isSystem = (filter: SavedFilter) =>
    filter.builtIn?.startsWith(FILTER_SYSTEM_PREFIX) === true;

  /** The follow rules naming a camera: at most one. */
  const followRulesOf = (cameraId: string) =>
    [...rules.values()].filter(
      (rule) => rule.kind === 'ptz_autotrack' && rule.params?.camera_id === cameraId,
    );
  const followRuleOf = (cameraId: string): CameraFollowRule => {
    const everything = env.followsEverything?.(cameraId) ?? false;
    const rule = everything ? undefined : followRulesOf(cameraId)[0];
    const filter = rule ? find(rule.filterId) : undefined;
    return {
      everything,
      filterId: filter?.id ?? null,
      filterName: filter?.name ?? null,
      ruleId: rule?.id ?? null,
      on: rule?.on ?? false,
      covers: filter === undefined || mockCovers(filter, cameraId),
      waitingForReturn:
        (rule !== undefined || everything) && (env.waitingForReturn?.(cameraId) ?? false),
      filters: all()
        .filter(
          (one) =>
            one.ownerUserId === null &&
            one.builtIn === null &&
            one.conditions !== null &&
            mockCovers(one, cameraId),
        )
        .sort((a, b) => a.name.localeCompare(b.name))
        .map((one) => ({ filterId: one.id, name: one.name })),
    };
  };
  /** As the box's `FollowRuleRefused`: no built-in, a camera the filter covers, that may follow, that no other filter starts. */
  const followRuleRefused = (
    filter: SavedFilter,
    cameraId: string,
    ruleId: string | null,
    replacing = false,
  ): Answer<never> | null => {
    const name = env.cameraName?.(cameraId);
    const field = (message: string) =>
      invalid('The request cannot be used as it is', [{ path: 'params.camera_id', message }]);
    if (name === undefined) return field('Pick a camera added to Bullseye.');
    if (filter.builtIn !== null)
      return field(
        `${filter.name} is built in, so it cannot start a follow. Make a filter for ${name} and pick that one.`,
      );
    if (!mockCovers(filter, cameraId))
      return field(
        `This filter leaves out ${name}, so it could never start a follow there. Pick a camera the filter covers, or add ${name} to its cameras.`,
      );
    if (!replacing && (env.followsEverything?.(cameraId) ?? false))
      return problem(409, `${name} follows everything`, {
        type: PROBLEM_RULE_EXISTS,
        detail: `${name} follows any object it detects, with no filter. To follow by ${filter.name}, choose it in the camera's Follow automatically.`,
      });
    const why = env.followRefusal?.(cameraId) ?? null;
    if (why !== null) return field(why);
    const other = replacing
      ? undefined
      : followRulesOf(cameraId).find((rule) => rule.id !== ruleId && rule.filterId !== filter.id);
    if (other) {
      const otherName = find(other.filterId)?.name ?? 'another filter';
      return problem(409, `${name} already follows by ${otherName}`, {
        type: PROBLEM_RULE_EXISTS,
        detail: `A camera follows by one filter. Turn it off on ${otherName}, or choose the filter in the camera's Autotrack settings.`,
      });
    }
    return null;
  };

  /** The filter as the reader sees it: cameras they may not see left out and counted. */
  const seen = (filter: SavedFilter): SavedFilter => {
    let hidden = 0;
    const strip = (group: FilterCondition[]): FilterCondition[] =>
      group.map((condition) => {
        if (condition.kind === 'camera') {
          const keep = (cameras: string[]) =>
            cameras.filter((camera) => {
              const sees = env.maySeeCamera(camera);
              if (!sees) hidden++;
              return sees;
            });
          return {
            ...condition,
            include: keep(condition.include),
            leaveOut: keep(condition.leaveOut),
          };
        }
        if (condition.kind === 'any_of')
          return { ...condition, groups: condition.groups.map(strip) };
        return condition;
      });
    const conditions = filter.conditions
      ? { ...filter.conditions, all: strip(filter.conditions.all) }
      : null;
    return structuredClone({ ...filter, conditions, hiddenCameras: hidden });
  };

  const placesOf = (): FilterPlace[] => {
    const stored = places.get(env.userId());
    if (stored) return stored.filter((place) => find(place.filterId) !== undefined);
    return all()
      .filter((filter) => usable(filter) && !isSystem(filter))
      .map((filter, position) => ({ filterId: filter.id, position, pinned: false, hidden: false }));
  };

  const draftErrors = (request: {
    name?: unknown;
    visibility?: unknown;
    conditions?: unknown;
  }): FieldError[] => {
    const errors: FieldError[] = [];
    const name = request.name;
    if (
      typeof name !== 'string' ||
      name.trim() === '' ||
      name.trim() !== name ||
      name.length > FILTER_NAME_MAX
    )
      errors.push({
        path: 'name',
        message: `Must be 1 to ${String(FILTER_NAME_MAX)} characters, not starting or ending with a space.`,
      });
    if (
      request.visibility !== undefined &&
      request.visibility !== 'private' &&
      request.visibility !== 'public'
    )
      errors.push({ path: 'visibility', message: 'Must be private or public.' });
    const conditions = request.conditions as FilterConditions | undefined;
    if (conditions !== undefined && (conditions.version !== 1 || !Array.isArray(conditions.all)))
      errors.push({ path: 'conditions', message: 'Give conditions of version 1.' });
    else if (conditions && countConditions(conditions.all) > FILTER_CONDITIONS_MAX)
      errors.push({
        path: 'conditions',
        message: `At most ${String(FILTER_CONDITIONS_MAX)} conditions.`,
      });
    else if (conditions)
      conditions.all.forEach((condition, index) => {
        for (const error of env.conditionErrors?.(condition) ?? [])
          errors.push({ ...error, path: `conditions.all[${String(index)}].${error.path}` });
      });
    return errors;
  };

  // A module's filters have names of their own: they stand in the module's group.
  const nameTaken = (name: string, ownerUserId: string | null, except?: string) =>
    all().some(
      (filter) =>
        filter.id !== except &&
        filter.builtIn === null &&
        !filter.module &&
        filter.ownerUserId === ownerUserId &&
        filter.name.toLowerCase() === name.toLowerCase(),
    );

  const subscriptionErrors = (request: {
    channels?: unknown;
    level?: unknown;
    breakSeconds?: unknown;
  }): FieldError[] => {
    const errors: FieldError[] = [];
    const channels = request.channels;
    // Null or left out: the subscription follows its level's channels in Settings.
    if (channels === null || channels === undefined) {
      /* follows */
    } else if (!Array.isArray(channels) || channels.length === 0)
      errors.push({
        path: 'channels',
        message: "Choose at least one channel, or follow the level's channels in Settings.",
      });
    else
      channels.forEach((channel, i) => {
        if (!(SUBSCRIPTION_CHANNELS as readonly unknown[]).includes(channel))
          errors.push({ path: `channels[${String(i)}]`, message: 'Must be push or email.' });
      });
    if (
      request.level !== undefined &&
      !(NOTICE_LEVELS as readonly unknown[]).includes(request.level)
    )
      errors.push({ path: 'level', message: 'Must be normal, important or critical.' });
    const pause = request.breakSeconds;
    if (
      pause !== undefined &&
      pause !== null &&
      (typeof pause !== 'number' || pause < 0 || pause > SUBSCRIPTION_BREAK_MAX_S)
    )
      errors.push({
        path: 'breakSeconds',
        message: `Must be 0 to ${String(SUBSCRIPTION_BREAK_MAX_S)} seconds.`,
      });
    return errors;
  };

  /** The demo's events of the last 24 h on cameras I see that pass the conditions (`mockPasses`). */
  const preview = (conditions: FilterConditions | null) => {
    const rows = (env.cameraEvents?.() ?? [])
      .filter(
        (event) =>
          Date.parse(event.start) >= env.now - DAY_MS &&
          (event.cameraId === null || env.maySeeCamera(event.cameraId)) &&
          mockPasses(conditions, {
            cameraId: event.cameraId,
            source: event.source,
            kind: event.kind,
            label: null,
            score: null,
            start: event.start,
          }),
      )
      .sort((a, b) => Date.parse(b.start) - Date.parse(a.start));
    // The demo's weak detections, which only a filter asking for them finds.
    const firstCamera = rows.find((event) => event.cameraId !== null)?.cameraId ?? null;
    const weak = mockWeakEvents(env.now, firstCamera).filter((event) =>
      mockPasses(conditions, {
        cameraId: event.cameraId,
        source: 'server_analytics',
        kind: event.label,
        label: event.label,
        score: event.score,
        start: event.start,
        weak: true,
      }),
    );
    for (const event of weak) {
      rows.push({
        id: event.id,
        cameraId: event.cameraId,
        source: 'server_analytics',
        kind: event.label,
        start: event.start,
        end: event.start,
      } as (typeof rows)[number]);
    }
    rows.sort((a, b) => Date.parse(b.start) - Date.parse(a.start));
    return {
      count: rows.length,
      capped: false,
      rows: rows.slice(0, 50).map((event) => ({
        eventId: event.id,
        cameraId: event.cameraId,
        at: event.start,
        source: event.source,
        kind: event.kind,
        objectId: null,
        label: null,
        zones: [],
        // Its end, and the camera's rolls: the box's defaults (`events.pre_roll` 5 s, `events.post_roll` 10 s).
        ...(event.end === null ? {} : { end: event.end }),
        ...(event.cameraId === null ? {} : { preRollMs: 5_000, postRollMs: 10_000 }),
      })),
    };
  };

  /** Until F5b's flip a rule's or a view's filter is written through its rule or view only. */
  const oldRouteOwns = (id: string) =>
    env.alertRules().some((rule) => rule.id === id) ||
    [...env.feedViews().values()].some((views) => views.some((view) => view.id === id))
      ? problem(409, 'This filter is still an alert rule or a feed view', {
          type: PROBLEM_FILTER_IN_USE,
        })
      : null;

  const builtInRefused = () =>
    problem(409, 'A built-in filter cannot be changed or deleted', { type: PROBLEM_BUILTIN_RULE });

  const moduleRefused = () =>
    problem(409, 'This filter comes with a list: rename or delete it with the list', {
      type: PROBLEM_MODULE_FILTER,
    });

  const forget = (id: string) => {
    own.delete(id);
    deleted.add(id);
    for (const [key, subscription] of subscriptions)
      if (subscription.filterId === id) subscriptions.delete(key);
    for (const [key, rule] of rules) if (rule.filterId === id) rules.delete(key);
  };

  const handlers: FiltersHandlers = {
    'GET filters': () => {
      const order = new Map(placesOf().map((place) => [place.filterId, place.position]));
      // The box's groups (2026-11-08): built-ins System, public Shared, mine Mine, others' Other.
      const grouped = (filter: SavedFilter): SavedFilter => ({
        ...seen(filter),
        urgency: urgencyOf(filter.id),
        group:
          filter.builtIn !== null
            ? 'system'
            : filter.module
              ? filter.module
              : filter.ownerUserId === null
                ? 'shared'
                : filter.ownerUserId === env.userId()
                  ? 'mine'
                  : 'other',
      });
      const moduleGroups = env.moduleGroups?.() ?? [];
      const shown = (filter: SavedFilter) =>
        !filter.module || moduleGroups.some((group) => group.id === filter.module);
      const mine = all()
        .filter(usable)
        .filter(shown)
        .sort((a, b) => (order.get(a.id) ?? 1e9) - (order.get(b.id) ?? 1e9))
        .map(grouped);
      const others = env.isAdmin()
        ? all()
            .filter((filter) => !usable(filter))
            .map(grouped)
        : undefined;
      const groups = [
        { id: 'system', label: 'System', order: 0 },
        { id: 'mine', label: 'Mine', order: 100 },
        { id: 'shared', label: 'Shared', order: 200 },
        { id: 'other', label: "Other people's", order: 300 },
        ...moduleGroups,
      ];
      return ok(200, others ? { filters: mine, others, groups } : { filters: mine, groups });
    },

    'POST filters': (request) => {
      const errors = draftErrors(request);
      if (errors.length > 0) return invalid('The filter was not saved', errors);
      const visibility = request.visibility ?? 'private';
      if (visibility === 'public' && !env.isAdmin()) return forbidden();
      const owner = visibility === 'public' ? null : env.userId();
      if (owner !== null) {
        const count = all().filter((filter) => filter.ownerUserId === owner).length;
        if (count >= FILTERS_PRIVATE_MAX)
          return invalid('The filter was not saved', [
            {
              path: 'name',
              message: `You have ${String(count)} private filters; at most ${String(FILTERS_PRIVATE_MAX)}.`,
            },
          ]);
      }
      if (nameTaken(request.name, owner))
        return invalid('The filter was not saved', [
          { path: 'name', message: 'Another filter has this name.' },
        ]);
      const made: SavedFilter = {
        id: newId('filter'),
        name: request.name,
        visibility,
        builtIn: null,
        ownerUserId: owner,
        createdBy: env.userId(),
        conditions: structuredClone(request.conditions ?? { version: 1, all: [] }),
        revision: 1,
        created: at(),
        updated: at(),
        hiddenCameras: 0,
      };
      own.set(made.id, made);
      const placed = places.get(env.userId());
      if (placed)
        placed.push({ filterId: made.id, position: placed.length, pinned: false, hidden: false });
      return ok(201, seen(made));
    },

    'GET filters/places': () => ok(200, structuredClone(placesOf())),

    'PUT filters/places': (request) => {
      const ids = request.places.map((place) => place.filterId);
      const allowed = (id: string) => {
        const filter = find(id);
        return filter !== undefined && usable(filter) && !isSystem(filter);
      };
      if (new Set(ids).size !== ids.length || !ids.every(allowed))
        return invalid('The places were not saved', [
          {
            path: 'places',
            message: 'Name each filter you may use once; system filters have no place.',
          },
        ]);
      const placed = request.places.map((place, position) => ({
        filterId: place.filterId,
        position,
        pinned: place.pinned ?? false,
        hidden: place.hidden ?? false,
      }));
      places.set(env.userId(), placed);
      return ok(200, structuredClone(placed));
    },

    'GET filters/{id}': (_request, id) => {
      const filter = find(id);
      return filter && (usable(filter) || env.isAdmin())
        ? ok(200, seen(filter))
        : notFound('The filter was not found');
    },

    'PUT filters/{id}': (request, id) => {
      const stored = find(id);
      if (!stored || !(usable(stored) || env.isAdmin()))
        return notFound('The filter was not found');
      if (stored.builtIn !== null) return builtInRefused();
      const mayWrite =
        stored.visibility === 'public' ? env.isAdmin() : stored.ownerUserId === env.userId();
      if (!mayWrite) return forbidden();
      const owned = oldRouteOwns(id);
      if (owned) return owned;
      if (stored.module && request.name !== stored.name) return moduleRefused();
      const errors = draftErrors(request);
      if (errors.length > 0) return invalid('The filter was not saved', errors);
      const visibility = request.visibility ?? stored.visibility;
      if (stored.visibility === 'public' && visibility === 'private')
        return invalid('The filter was not saved', [
          { path: 'visibility', message: 'A public filter stays public.' },
        ]);
      if (visibility === 'public' && !env.isAdmin()) return forbidden();
      const owner = visibility === 'public' ? null : stored.ownerUserId;
      if (!stored.module && nameTaken(request.name, owner, id))
        return invalid('The filter was not saved', [
          { path: 'name', message: 'Another filter has this name.' },
        ]);
      // Left out: the stored ones, whatever they are.
      const conditions =
        request.conditions === undefined ? stored.conditions : structuredClone(request.conditions);
      const changed = JSON.stringify(conditions) !== JSON.stringify(stored.conditions);
      const updated: SavedFilter = {
        ...stored,
        name: request.name,
        visibility,
        ownerUserId: owner,
        conditions,
        revision: stored.revision + (changed ? 1 : 0),
        updated: at(),
      };
      own.set(id, updated);
      return ok(200, seen(updated));
    },

    'DELETE filters/{id}': (_request, id) => {
      const stored = find(id);
      if (!stored || !(usable(stored) || env.isAdmin()))
        return notFound('The filter was not found');
      if (stored.builtIn !== null) return builtInRefused();
      const mayWrite =
        stored.visibility === 'public' ? env.isAdmin() : stored.ownerUserId === env.userId();
      if (!mayWrite) return forbidden();
      const owned = oldRouteOwns(id);
      if (owned) return owned;
      if (stored.module) return moduleRefused();
      forget(id);
      return noContent;
    },

    'GET filters/{id}/preview': (_request, id) => {
      const filter = find(id);
      if (!filter || !usable(filter)) return notFound('The filter was not found');
      return ok(200, preview(filter.conditions));
    },

    'POST filters/preview': (request) => {
      const errors = draftErrors({ name: 'Draft', conditions: request.conditions });
      if (errors.length > 0) return invalid('The preview was not run', errors);
      return ok(200, preview(request.conditions ?? { version: 1, all: [] }));
    },

    'GET filters/{id}/subscription': (_request, id) => {
      const filter = find(id);
      if (!filter || !usable(filter)) return notFound('The filter was not found');
      const mine = [...subscriptions.values()].find(
        (subscription) => subscription.filterId === id && subscription.userId === env.userId(),
      );
      return ok(200, { subscription: mine ? shown(mine) : null, urgency: urgencyOf(id) });
    },

    'PUT filters/{id}/subscription': (request, id) => {
      const filter = find(id);
      if (!filter || !usable(filter)) return notFound('The filter was not found');
      const errors = subscriptionErrors(request);
      if (errors.length > 0) return invalid('The subscription was not saved', errors);
      const before = [...subscriptions.values()].find(
        (subscription) => subscription.filterId === id && subscription.userId === env.userId(),
      );
      const written: FilterSubscription = {
        id: before?.id ?? newId('subscription'),
        userId: env.userId(),
        filterId: id,
        channels: request.channels ? [...new Set(request.channels)] : [],
        followsLevel: !request.channels,
        level: 'normal',
        nudge: nudgeOf(request, id, before),
        urgency: 'normal',
        breakSeconds: request.breakSeconds ?? null,
        quietHours: before?.quietHours ?? null,
        setBy: before?.setBy ?? 'self',
        setByUserId: before?.setByUserId ?? null,
        policy: before?.policy ?? 'may_leave',
        pausedUntil: request.pausedUntil ?? null,
        mayLeave: before?.mayLeave ?? true,
      };
      subscriptions.set(written.id, written);
      return ok(200, shown(written));
    },

    'DELETE filters/{id}/subscription': (_request, id) => {
      const mine = [...subscriptions.values()].find(
        (subscription) => subscription.filterId === id && subscription.userId === env.userId(),
      );
      if (!mine) return notFound('The subscription was not found');
      if (!mine.mayLeave) return forbidden();
      subscriptions.delete(mine.id);
      left.add(`${id} ${env.userId()}`);
      return noContent;
    },

    'GET subscriptions/mine': () =>
      ok(
        200,
        [...subscriptions.values()]
          .filter(
            (subscription) =>
              subscription.userId === env.userId() &&
              (find(subscription.filterId) ?? null) !== null,
          )
          .map(shown),
      ),

    'GET filters/summary': () => {
      const placed = new Map(placesOf().map((place) => [place.filterId, place]));
      const listed = all()
        .filter(
          (filter) => usable(filter) && !isSystem(filter) && placed.get(filter.id)?.hidden !== true,
        )
        .slice(0, FILTER_SUMMARY_MAX);
      return ok(
        200,
        listed.map((filter) => {
          const counted = preview(filter.conditions).count;
          return {
            filterId: filter.id,
            count: Math.min(counted, FILTER_SUMMARY_COUNT_CAP),
            capped: counted > FILTER_SUMMARY_COUNT_CAP,
            notifiesMe: [...subscriptions.values()].some(
              (subscription) =>
                subscription.filterId === filter.id && subscription.userId === env.userId(),
            ),
            notifiesEveryone: audiences.get(filter.id)?.audience === 'everyone',
            rules: [...rules.values()]
              .filter((rule) => rule.filterId === filter.id)
              .map((rule) => ({
                kind: rule.kind,
                on: rule.on,
                offUntil: rule.offUntil,
                level:
                  rule.kind === 'urgency' && typeof rule.params?.level === 'string'
                    ? rule.params.level
                    : null,
              })),
          };
        }),
      );
    },

    'GET filters/notifying': (_request, _id, query) => {
      const camera = query.get('camera') ?? '';
      if (camera === '' || !env.maySeeCamera(camera)) return notFound('The camera was not found');
      const filterIds = all()
        .filter((filter) => usable(filter) && mockNotifiesAbout(filter, camera))
        .map((filter) => filter.id);
      if (!env.isAdmin()) return ok(200, { cameraId: camera, filterIds, heard: true });
      const others: Record<string, number> = {};
      for (const one of subscriptions.values())
        if (one.userId !== env.userId() && filterIds.includes(one.filterId))
          others[one.filterId] = (others[one.filterId] ?? 0) + 1;
      return ok(200, { cameraId: camera, filterIds, others, heard: true });
    },

    'GET subscriptions': (_request, _id, query) => {
      if (!env.isAdmin()) return forbidden();
      const user = query.get('user');
      const filter = query.get('filter');
      return ok(
        200,
        [...subscriptions.values()]
          .filter(
            (subscription) =>
              (user === null || subscription.userId === user) &&
              (filter === null || subscription.filterId === filter),
          )
          .map(shown),
      );
    },

    'GET filters/{id}/audience': (_request, id) => {
      if (!env.isAdmin()) return forbidden();
      const filter = find(id);
      if (!filter || filter.visibility !== 'public') return notFound('The filter was not found');
      return ok(200, structuredClone(audiences.get(id) ?? CHOSEN));
    },

    'PUT filters/{id}/audience': (request, id) => {
      if (!env.isAdmin()) return forbidden();
      const filter = find(id);
      if (!filter) return notFound('The filter was not found');
      if (filter.visibility !== 'public')
        return problem(409, 'Only a public filter notifies others', {
          type: PROBLEM_AUDIENCE_PUBLIC_ONLY,
        });
      if (request.audience === 'chosen') {
        audiences.delete(id);
        return ok(200, CHOSEN);
      }
      const everyone: FilterAudience = {
        audience: 'everyone',
        channels: [...new Set(request.channels)],
        level: request.level ?? 'normal',
      };
      audiences.set(id, everyone);
      for (const userId of env.userIds?.() ?? []) {
        const has = [...subscriptions.values()].some(
          (one) => one.filterId === id && one.userId === userId,
        );
        if (userId === env.userId() || has || left.has(`${id} ${userId}`)) continue;
        const made: FilterSubscription = {
          id: newId('subscription'),
          userId,
          filterId: id,
          channels: everyone.channels?.length ? [...everyone.channels] : [],
          followsLevel: !everyone.channels?.length,
          // It follows the filter's urgency: the audience's level is not read.
          level: 'normal',
          nudge: 0,
          urgency: 'normal',
          breakSeconds: null,
          quietHours: null,
          setBy: 'admin',
          setByUserId: env.userId(),
          policy: 'may_leave',
          pausedUntil: null,
          mayLeave: true,
        };
        subscriptions.set(made.id, made);
      }
      return ok(200, structuredClone(everyone));
    },

    'POST subscriptions': (request) => {
      if (!env.isAdmin()) return forbidden();
      const errors = subscriptionErrors(request);
      // The body is the client's: checked as sent, whatever its type says.
      const policy = request.policy as string | undefined;
      if (policy !== undefined && policy !== 'may_leave')
        errors.push({ path: 'policy', message: 'Must be may_leave.' });
      if (errors.length > 0) return invalid('The subscription was not saved', errors);
      const filter = find(request.filterId);
      if (!filter || (filter.ownerUserId !== null && filter.ownerUserId !== request.userId))
        return notFound('The filter was not found');
      const before = [...subscriptions.values()].find(
        (subscription) =>
          subscription.filterId === filter.id && subscription.userId === request.userId,
      );
      const forOther = request.userId !== env.userId();
      const written: FilterSubscription = {
        id: before?.id ?? newId('subscription'),
        userId: request.userId,
        filterId: filter.id,
        channels: request.channels ? [...new Set(request.channels)] : [],
        followsLevel: !request.channels,
        level: 'normal',
        nudge: nudgeOf(request, filter.id, before),
        urgency: 'normal',
        breakSeconds: request.breakSeconds ?? null,
        quietHours: before?.quietHours ?? null,
        // A change keeps who set it and its policy; only a new one is the admin's.
        setBy: before?.setBy ?? (forOther ? 'admin' : 'self'),
        setByUserId: before ? before.setByUserId : forOther ? env.userId() : null,
        policy: before?.policy ?? 'may_leave',
        pausedUntil: before?.pausedUntil ?? null,
        mayLeave: before?.mayLeave ?? true,
      };
      subscriptions.set(written.id, written);
      return ok(200, shown(written));
    },

    'DELETE subscriptions/{id}': (_request, id) => {
      if (!env.isAdmin()) return forbidden();
      return subscriptions.delete(id) ? noContent : notFound('The subscription was not found');
    },

    'GET filters/{id}/rules': (_request, id) => {
      if (!env.isAdmin()) return forbidden();
      if (!find(id)) return notFound('The filter was not found');
      return ok(200, structuredClone([...rules.values()].filter((rule) => rule.filterId === id)));
    },

    'POST filters/{id}/rules': (request, id) => {
      if (!env.isAdmin()) return forbidden();
      const target = find(id);
      if (!target) return notFound('The filter was not found');
      const owned = oldRouteOwns(id);
      if (owned) return owned;
      if (target.ownerUserId !== null)
        return problem(409, 'Rules go on public filters only', { type: PROBLEM_RULES_PUBLIC_ONLY });
      // An older app's priority (normal or urgent) is the filter's urgency.
      const sent = request.kind as string;
      const kind = sent === 'priority' ? 'urgency' : sent;
      if (kind !== 'urgency' && kind !== 'keep_footage' && kind !== 'ptz_autotrack')
        return invalid('The rule was not saved', [
          { path: 'kind', message: 'Give urgency, keep_footage or ptz_autotrack.' },
        ]);
      if (kind === 'ptz_autotrack') {
        const refused = followRuleRefused(target, request.params?.camera_id ?? '', null);
        if (refused) return refused;
      }
      if ([...rules.values()].some((rule) => rule.filterId === id && rule.kind === kind))
        return problem(409, 'The filter has a rule of this kind already', {
          type: PROBLEM_RULE_EXISTS,
        });
      const made: FilterRule = {
        id: newId('rule'),
        filterId: id,
        kind,
        params:
          kind === 'urgency'
            ? { level: levelOf(request.params?.level) }
            : kind === 'ptz_autotrack'
              ? { camera_id: request.params?.camera_id ?? '' }
              : {},
        on: true,
        offUntil: null,
        madeByUserId: env.userId(),
        created: at(),
        updated: at(),
      };
      rules.set(made.id, made);
      return ok(201, structuredClone(made));
    },

    'PUT filters/{id}/rules/{ruleId}': (request, id, query) => {
      if (!env.isAdmin()) return forbidden();
      const stored = rules.get(query.get('ruleId') ?? '');
      if (!stored || stored.filterId !== id) return notFound('The rule was not found');
      const owned = oldRouteOwns(id);
      if (owned) return owned;
      const camera = request.params?.camera_id;
      if (stored.kind === 'ptz_autotrack' && camera !== undefined) {
        const target = find(id);
        const refused = target ? followRuleRefused(target, camera, stored.id) : null;
        if (refused) return refused;
      }
      const changed: FilterRule = {
        ...stored,
        params:
          stored.kind === 'urgency' && request.params?.level
            ? { level: levelOf(request.params.level) }
            : stored.kind === 'ptz_autotrack' && camera !== undefined
              ? { camera_id: camera }
              : stored.params,
        on: request.on ?? stored.on,
        offUntil: request.offUntil ?? null,
        updated: at(),
      };
      rules.set(changed.id, changed);
      return ok(200, structuredClone(changed));
    },

    'GET devices/{id}/ptz/follow/rule': (_request, id) => {
      if (!env.isAdmin()) return forbidden();
      if (env.cameraName?.(id) === undefined) return notFound('The device was not found');
      return ok(200, followRuleOf(id));
    },

    'PUT devices/{id}/ptz/follow/rule': (request, id) => {
      if (!env.isAdmin()) return forbidden();
      if (env.cameraName?.(id) === undefined) return notFound('The device was not found');
      const current = followRulesOf(id);
      const wanted = request.filterId === '' ? null : request.filterId;
      const everything = request.everything === true;
      if (everything && wanted !== null)
        return invalid('The request cannot be used as it is', [
          { path: 'everything', message: 'Pick Everything or a filter, not both.' },
        ]);
      if (everything) {
        // As the box: the camera may follow; any filter's rule for it is taken away first, Everything written last.
        const why = env.followRefusal?.(id) ?? null;
        if (why !== null)
          return invalid('The request cannot be used as it is', [
            { path: 'params.camera_id', message: why },
          ]);
      }
      if (wanted !== null) {
        const target = find(wanted);
        if (!target)
          return invalid('The request cannot be used as it is', [
            { path: 'filterId', message: 'Pick a filter saved in Bullseye.' },
          ]);
        const kept = current.find((rule) => rule.filterId === wanted);
        if (kept) {
          if (!kept.on) rules.set(kept.id, { ...kept, on: true, offUntil: null, updated: at() });
        } else {
          const refused = followRuleRefused(target, id, null, true);
          if (refused) return refused;
          if (
            [...rules.values()].some(
              (rule) => rule.filterId === wanted && rule.kind === 'ptz_autotrack',
            )
          )
            return problem(409, `${target.name} starts another camera's follows`, {
              type: PROBLEM_RULE_EXISTS,
              detail:
                "A filter starts one camera's follows. Pick another filter, or make one for this camera.",
            });
          const made: FilterRule = {
            id: newId('rule'),
            filterId: wanted,
            kind: 'ptz_autotrack',
            params: { camera_id: id },
            on: true,
            offUntil: null,
            madeByUserId: env.userId(),
            created: at(),
            updated: at(),
          };
          rules.set(made.id, made);
        }
      }
      for (const old of current) if (old.filterId !== wanted) rules.delete(old.id);
      // One select: Everything on last, or off for a filter or Off (every refusal above was said before any write).
      env.setFollowsEverything?.(id, everything);
      return ok(200, followRuleOf(id));
    },

    'DELETE filters/{id}/rules/{ruleId}': (_request, id, query) => {
      if (!env.isAdmin()) return forbidden();
      const stored = rules.get(query.get('ruleId') ?? '');
      if (!stored || stored.filterId !== id) return notFound('The rule was not found');
      const owned = oldRouteOwns(id);
      if (owned) return owned;
      rules.delete(stored.id);
      return noContent;
    },

    'GET notice-log': (_request, _id, query) => {
      const user = query.get('user');
      if (!env.isAdmin() && user !== null && user !== env.userId()) return forbidden();
      const whose = env.isAdmin() ? user : env.userId();
      const items = [...subscriptions.values()]
        .filter((subscription) => whose === null || subscription.userId === whose)
        .flatMap((subscription) => {
          const filter = find(subscription.filterId);
          if (!filter) return [];
          return preview(filter.conditions)
            .rows.slice(0, 3)
            .flatMap((row) =>
              (subscription.followsLevel
                ? (['push', 'email'] as const)
                : subscription.channels
              ).map((channel) => ({
                id: `notice-${subscription.id}-${row.eventId}-${channel}`,
                at: row.at,
                userId: subscription.userId,
                subscriptionId: subscription.id,
                filterId: filter.id,
                filterRevision: filter.revision,
                eventId: row.eventId,
                phase: 'start',
                trigger: 'enters',
                channel,
                level: shown(subscription).level,
                result: 'sent',
                delivery: 'sent' as const,
              })),
            );
        })
        .sort((a, b) => b.at.localeCompare(a.at));
      return ok(200, { items });
    },

    // My notices per filter, from the same log: today's (each event once) and the last one's time.
    'GET subscriptions/mine/activity': () => {
      const log = handlers['GET notice-log'](undefined, '', new URLSearchParams());
      if (log.kind !== 'ok') return ok(200, []);
      const midnight = new Date(env.now);
      midnight.setHours(0, 0, 0, 0);
      const byFilter = new Map<string, { today: Set<string>; lastAt: string }>();
      for (const row of log.body.items) {
        if (row.userId !== env.userId()) continue;
        const one = byFilter.get(row.filterId) ?? { today: new Set<string>(), lastAt: row.at };
        if (Date.parse(row.at) >= midnight.getTime()) one.today.add(row.eventId);
        if (row.at > one.lastAt) one.lastAt = row.at;
        byFilter.set(row.filterId, one);
      }
      return ok(
        200,
        [...byFilter].map(([filterId, one]) => ({
          filterId,
          today: one.today.size,
          lastAt: one.lastAt,
        })),
      );
    },

    // "Send a test": my own subscription only, one each 10 s, marked as a test (never logged).
    'POST subscriptions/{id}/test': (_request, id) => {
      const mine = subscriptions.get(id);
      if (!mine || mine.userId !== env.userId()) return notFound('The subscription was not found');
      if (lastTest !== null && env.now - lastTest < 10_000)
        return problem(429, 'A test was sent a moment ago', {
          type: PROBLEM_TOO_MANY_TESTS,
        });
      lastTest = env.now;
      if (mine.pausedUntil !== null && Date.parse(mine.pausedUntil) > env.now)
        return ok(200, { sent: 0, failed: 0, problem: 'Not sent: this notification is paused.' });
      return ok(200, {
        sent: mine.followsLevel ? 1 : mine.channels.length,
        failed: 0,
        problem: null,
      });
    },

    // The server's re-check, as far as the mock can tell: each condition by the mock's own
    // matcher, a stateful one counted at the time; my subscription's notice when it passes.
    'GET events/{id}/explain': (_request, id, query) => {
      const filterId = query.get('filter');
      if (filterId === null || filterId === '')
        return invalid('The event was not explained', [
          { path: 'filter', message: 'Name the filter.' },
        ]);
      const facts = env.eventFacts?.(id) ?? null;
      if (facts === null || (facts.cameraId !== null && !env.maySeeCamera(facts.cameraId)))
        return notFound('The event was not found');
      const filter = find(filterId);
      if (!filter || !(usable(filter) || env.isAdmin()))
        return notFound('The filter was not found');
      const all = filter.conditions?.all ?? [];
      const passes = mockPasses(filter.conditions, facts);
      const mine = [...subscriptions.values()].find(
        (one) => one.filterId === filter.id && one.userId === env.userId(),
      );
      return ok(200, {
        eventId: id,
        filter: seen(filter),
        revision: filter.revision,
        asItIsNow: Date.parse(filter.updated) > Date.parse(facts.start),
        conditions: all.map((condition, index) => ({
          index,
          kind: condition.kind,
          state: isFactKind(condition.kind)
            ? ('counted_at_the_time' as const)
            : mockPasses({ version: 1, all: [condition] }, facts)
              ? ('matched' as const)
              : ('not_matched' as const),
          ...(condition.kind === 'label' && facts.score !== null ? { score: facts.score } : {}),
          ...(condition.kind === 'zone'
            ? {
                zonesEntered: (facts.zones ?? [])
                  .filter((zone) =>
                    condition.include.some((pick) => (pick.id ?? pick.name) === zone),
                  )
                  .map((zone) => env.zoneName?.(zone) ?? zone),
              }
            : {}),
        })),
        notices:
          passes && mine !== undefined
            ? (mine.followsLevel ? (['push', 'email'] as const) : mine.channels).map((channel) => ({
                at: facts.start,
                mine: true,
                userName: env.userName?.() ?? 'me',
                filterId: filter.id,
                filterName: filter.name,
                filterRevision: filter.revision,
                channel,
                level: shown(mine).level,
                result: 'sent',
                delivery: 'sent' as const,
              }))
            : [],
        urgency: passes && critical(filter.id) ? 'critical' : 'normal',
        keepsFootage: false,
      });
    },
  };
  const usableId = (id: string) => {
    const filter = find(id);
    return filter !== undefined && usable(filter);
  };
  const passes = (id: string, event: MockEventFacts) => {
    const filter = find(id);
    if (!filter || !usable(filter)) return null;
    return mockPasses(filter.conditions, event);
  };
  const critical = (id: string) =>
    [...rules.values()].some(
      (rule) =>
        rule.filterId === id &&
        rule.kind === 'urgency' &&
        rule.on &&
        rule.params?.level === 'critical',
    );
  const zoneUsers = (cameraId: string, zone: { id: string; name: string }): ZoneUser[] =>
    all()
      .filter(usable)
      .filter((filter) => {
        const conditions = filter.conditions?.all ?? [];
        // A pick by name covers the cameras the filter covers: one of its camera conditions may leave this one out.
        const covered = coversCamera(conditions, cameraId);
        return zonePicksOf(conditions).some((pick) =>
          pick.id !== undefined
            ? pick.id === zone.id
            : covered && pick.name?.toLowerCase() === zone.name.toLowerCase(),
        );
      })
      .map((filter) => ({ id: filter.id, name: filter.name }));

  /** The name of the filter a camera follows by, if any (the settings' refusal of Everything beside it). */
  const followFilterName = (cameraId: string) => {
    const rule = followRulesOf(cameraId)[0];
    return rule ? (find(rule.filterId)?.name ?? 'a filter') : null;
  };

  const ofModule: MockFilters['ofModule'] = {
    make: (module, name, conditions) => {
      const id = newId('filter');
      own.set(id, {
        id,
        name,
        visibility: 'public',
        builtIn: null,
        ownerUserId: null,
        createdBy: env.userId(),
        conditions,
        revision: 1,
        created: at(),
        updated: at(),
        hiddenCameras: 0,
        module,
      });
      return id;
    },
    rename: (id, name) => {
      const stored = own.get(id);
      if (stored) own.set(id, { ...stored, name, updated: at() });
    },
    drop: forget,
  };

  return { handlers, ofModule, passes, usable: usableId, critical, zoneUsers, followFilterName };
}
