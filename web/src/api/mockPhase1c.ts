/*
 * The mock's routes of event search and footage days. The still is a JPEG and the mock
 * serves none here: `footageStillUrl` gives the address, and the still loader is handed a fetch
 * that draws a picture in memory (`search/mockStills.ts`). Kept apart from mock.ts as mockPhase1b.ts
 * is. All data is made up, from a fixed seed (no `Math.random`).
 *
 * Failure conventions for tests and the gallery:
 * - `shed` answers its footage days with 503, and its hits have an `unknown` footage state;
 * - `gate` keeps footage for the last 7 days only, so older hits there are `expired`;
 * - the live-only user (`?as=live`) sees only `gate` events, all `not-allowed`.
 */
import {
  FOOTAGE_DAYS_MAX,
  PHASE_1C_ROUTES,
  PROBLEM_MEDIA_UNAVAILABLE,
  PROBLEM_MODULE_OFF,
  SEARCH_COUNT_CAP,
  SEARCH_DEFAULT_LIMIT,
  SEARCH_MAX_CAMERAS,
  SEARCH_MAX_LIMIT,
  SEARCH_MAX_TYPES,
  STREAM_ROLES,
  type ApiRoutes,
  type BoxEventModel,
  type EventDetails,
  type EventHit,
  type FieldError,
  type FootageDay,
  type FootageDayStream,
  type FootageState,
  type StreamRole,
} from './types';
import {
  forbidden,
  invalid,
  mockClassOf,
  notFound,
  ok,
  problem,
  SHED_DOOR_EVENT,
  type Answer,
} from './mockPhase1b';
import type { MockEventFacts } from './mockFilters';
import { mockOverlapsTimeOfDay, mockTimeOfDayOf } from './mockTimeOfDay';

export type Phase1cHandlers = {
  [Key in (typeof PHASE_1C_ROUTES)[number]]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

export interface Phase1cEnv {
  /** The mock's clock, in Unix milliseconds. */
  now: number;
  /** The rule of `GET events`, from `mockPhase1b`: system events for admins, camera events by Live and view scope. */
  maySeeEvent(event: Pick<BoxEventModel, 'cameraId' | 'source' | 'kind'>): boolean;
  /** Whether the signed-in user may play back this camera's footage. */
  mayPlayBack(cameraId: string): boolean;
  /** How many events the demo holds over its 30 days (1200 unless asked), to try a busy box. */
  eventCount?: number;
  /** `filter=`: whether an event passes a saved filter; null when the user may not use it. */
  savedFilter?: (filterId: string, event: MockEventFacts) => boolean | null;
  /** The box's zone, the wall clock of `timeOfDayFrom` and `timeOfDayTo`; UTC when not given. */
  zone?: () => string;
  /**
   * The modules' part of a search: their read events, searched beside the demo's, and
   * whether one passes the asked `text` and `list`; null while no module that asks them is on (the
   * box then refuses them at their field).
   */
  moduleSearch?: () => MockModuleSearch | null;
  /** An event of the review feed by its id (an alert row's `eventId`), as a result; null for none. */
  feedEvent?: (eventId: string) => { event: BoxEventModel; details: EventDetails } | null;
}

/** What a search asks of the modules: a read's text and lists, people and unknown faces. */
export interface MockModuleAsk {
  text: string | null;
  lists: readonly string[];
  people: readonly string[];
  unknownFaces: boolean;
}

/** The modules' read events and their matching of what is asked. */
export interface MockModuleSearch {
  /** The modules that add search conditions and are on: plates (text, lists), faces (people, unknown faces, lists). */
  on: { plates: boolean; faces: boolean };
  events: readonly { event: BoxEventModel; details: EventDetails }[];
  passes(details: EventDetails, asked: MockModuleAsk): boolean;
}

/** The longest text a search asks, as the box's `text_match` takes it. */
const TEXT_MAX_LENGTH = 32;

const HOUR_MS = 3_600_000;
const DAY_MS = 24 * HOUR_MS;
/** The demo's events, unless the box is asked for more (`Phase1cEnv.eventCount`). */
const EVENT_COUNT = 1200;
const HISTORY_DAYS = 30;
/** The camera ids of the search data: one place, so a rename is one line. */
const GATE = 'gate';
const YARD = 'yard';
const GANTRY = 'gantry';
const SHED = 'shed';
/** `gate` keeps its footage for this long. */
const FRONT_GATE_KEEPS_DAYS = 7;
const FRONT_GATE_KEEPS_MS = FRONT_GATE_KEEPS_DAYS * DAY_MS;
const SEED = 20_261_024;
/** How long ago the newest alert started. */
const RECENT_ALERT_MS = 20_000;
/** How long ago someone walked past two cameras at once: near now, and where Playback opens. */
const WALKS_AGO_MS = [6 * 60_000, 3 * 3_600_000 + 5 * 60_000];

/** The cameras of the search data, with the names `mockPhase1b` gives them. */
export const SEARCH_CAMERAS: Readonly<Record<string, string>> = {
  [GATE]: 'Gate',
  [YARD]: 'Yard',
  [GANTRY]: 'Gantry',
  [SHED]: 'Shed',
};
const CAMERA_IDS = Object.keys(SEARCH_CAMERAS);
/** The cameras whose footage days the mock answers (`shed` answers 503). */
const DAYS_CAMERAS = [GATE, YARD, GANTRY];

/** mulberry32: a small deterministic generator. */
export function generator(seed: number): () => number {
  let state = seed >>> 0;
  return () => {
    state = (state + 0x6d2b79f5) >>> 0;
    let t = state;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4_294_967_296;
  };
}

interface Kind {
  source: string;
  kind: string;
  object?: string;
}

/** Cumulative share of the events and the kind each band holds. */
const MIX: readonly (readonly [number, Kind])[] = [
  [0.7, { source: 'onvif_profile_t', kind: 'motion' }],
  [0.82, { source: 'onvif_profile_m', kind: 'person', object: 'person' }],
  [0.9, { source: 'onvif_profile_m', kind: 'vehicle', object: 'vehicle' }],
  [0.93, { source: 'onvif_profile_t', kind: 'tamper' }],
  [0.95, { source: 'onvif_profile_t', kind: 'vendor.RuleEngine/CellMotion' }],
  [0.96, { source: 'onvif_profile_m', kind: 'line_cross' }],
];
const SYSTEM_KINDS = ['camera_offline', 'recorder_unreachable', 'storage_problem'] as const;

interface Stored {
  event: BoxEventModel;
  details: EventDetails;
}

/** The mock's events, newest first. The same on every call. */
function makeEvents(now: number, count: number = EVENT_COUNT): Stored[] {
  const random = generator(SEED);
  const made = Array.from({ length: count }, () => {
    const startMs = now - Math.floor(random() * HISTORY_DAYS * DAY_MS);
    const pick = random();
    const band = MIX.find(([limit]) => pick < limit)?.[1];
    const systemKind =
      SYSTEM_KINDS[Math.floor(random() * SYSTEM_KINDS.length)] ?? 'storage_problem';
    const cameraChoice = CAMERA_IDS[Math.floor(random() * CAMERA_IDS.length)] ?? GATE;
    const open = random() < 0.08;
    const lengthMs = 5000 + Math.floor(random() * 55_000);
    const confidence = Math.round((0.5 + random() * 0.49) * 100) / 100;
    const arrival = random() < 0.1;
    return { startMs, band, systemKind, cameraChoice, open, lengthMs, confidence, arrival };
  });
  // A camera's status reports, a few a day: kept and searchable, never alarms (EventClasses).
  const STATUS = [
    'vendor.Monitoring/ProcessorUsage',
    'vendor.Monitoring/OperatingTime/LastReboot',
    'vendor.Device/HardwareFailure/StorageFailure',
  ];
  for (let at = 0; at < HISTORY_DAYS * 3; at++) {
    made.push({
      startMs: now - 47 * 60_000 - at * 8 * 3_600_000,
      band: { source: 'onvif_profile_t', kind: STATUS[at % STATUS.length] ?? 'vendor.unnamed' },
      systemKind: 'storage_problem',
      cameraChoice: CAMERA_IDS[at % CAMERA_IDS.length] ?? GATE,
      open: false,
      lengthMs: 1000,
      confidence: 0,
      arrival: false,
    });
  }
  // The newest alert is moments old, so today has one at any hour of the run (the phone's Recent
  // alerts read the box's day from its midnight; the random ones above may all be before it).
  made.push({
    startMs: now - RECENT_ALERT_MS,
    band: { source: 'onvif_profile_m', kind: 'person', object: 'person' },
    systemKind: 'storage_problem',
    cameraChoice: GANTRY,
    open: false,
    lengthMs: 8000,
    confidence: 0.91,
    arrival: false,
  });
  made.sort((a, b) => b.startMs - a.startMs);
  const seeded = made.map((row, index): Stored => {
    const { band } = row;
    const source = band?.source ?? 'system';
    const kind = band?.kind ?? row.systemKind;
    const cameraId = band === undefined && kind !== 'camera_offline' ? null : row.cameraChoice;
    const name = cameraId === null ? 'The server' : (SEARCH_CAMERAS[cameraId] ?? cameraId);
    const camera = band !== undefined || cameraId !== null;
    return {
      event: {
        id: `hit-${String(index + 1).padStart(4, '0')}`,
        source,
        kind,
        cameraId,
        severity: kind === 'tamper' ? 'warning' : band === undefined ? 'error' : 'info',
        start: new Date(row.startMs).toISOString(),
        end: row.open ? null : new Date(row.startMs + row.lengthMs).toISOString(),
        message: camera ? `${name}: ${kind}` : `${kind} on ${name}`,
      },
      details: {
        rule: kind === 'line_cross' ? 'Dune' : null,
        objectClass: band?.object ?? null,
        confidence: source === 'onvif_profile_m' ? row.confidence : null,
        timeSource: band === undefined ? null : row.arrival ? 'arrival' : 'camera',
      },
    };
  });
  // Someone walks past Yard and Gantry, seen by both within a second: one fold of Alerts on the
  // grid's scale near now, and another three hours ago where Playback opens. Their own ids, so
  // the seeded events keep theirs.
  const walks = WALKS_AGO_MS.flatMap((agoMs, walk) =>
    [YARD, GANTRY].map((cameraId, at): Stored => {
      const startMs = now - agoMs + at * 800;
      return {
        event: {
          id: `walk-${String(walk + 1)}-${cameraId}`,
          source: 'onvif_profile_m',
          kind: 'person',
          cameraId,
          severity: 'info',
          start: new Date(startMs).toISOString(),
          end: new Date(startMs + 9000).toISOString(),
          message: `${SEARCH_CAMERAS[cameraId] ?? cameraId}: person`,
        },
        details: { rule: null, objectClass: 'person', confidence: 0.88, timeSource: 'camera' },
      };
    }),
  );
  // The person who forced the shed door, ten hours ago: the event the demo case's first clip was
  // added from (`SHED_DOOR_EVENT`), so the case player's Open event finds it.
  const shedDoorMs = now - 10 * 3_600_000 + 30_000;
  const shedDoor: Stored = {
    event: {
      id: SHED_DOOR_EVENT,
      source: 'onvif_profile_m',
      kind: 'person',
      cameraId: SHED,
      severity: 'info',
      start: new Date(shedDoorMs).toISOString(),
      end: new Date(shedDoorMs + 40_000).toISOString(),
      message: `${SEARCH_CAMERAS[SHED] ?? SHED}: person`,
    },
    details: { rule: null, objectClass: 'person', confidence: 0.93, timeSource: 'camera' },
  };
  return [...seeded, ...walks, shedDoor].sort((a, b) => b.event.start.localeCompare(a.event.start));
}

const CAMERA_ID = /^[a-z0-9]+(?:-[a-z0-9]+)*$/;
const DATE = /^\d{4}-\d{2}-\d{2}$/;

const isTime = (value: string) => !Number.isNaN(Date.parse(value));
const dateMs = (date: string) => Date.parse(`${date}T00:00:00Z`);
const isDate = (date: string) =>
  DATE.test(date) &&
  !Number.isNaN(dateMs(date)) &&
  new Date(dateMs(date)).toISOString().startsWith(date);

export function createMockPhase1c(env: Phase1cEnv): {
  handlers: Phase1cHandlers;
  hold: (event: BoxEventModel) => void;
  /** The demo's camera events, newest first: the feed lists them too. */
  events: () => BoxEventModel[];
  /** One event as a filter reads it ("Why is this here?"), or null. */
  eventFacts: (eventId: string) => MockEventFacts | null;
} {
  const { now } = env;
  const events = makeEvents(now, env.eventCount);

  /** What the signed-in user may do with a hit's footage. */
  const footageOf = (event: BoxEventModel): FootageState => {
    if (event.cameraId === null) return 'not-allowed';
    if (!env.mayPlayBack(event.cameraId)) return 'not-allowed';
    if (event.cameraId === SHED) return 'unknown';
    const endedMs = Date.parse(event.end ?? event.start);
    if (event.end !== null && event.cameraId === GATE && now - endedMs > FRONT_GATE_KEEPS_MS) {
      return 'expired';
    }
    return 'available';
  };

  function searchErrors(query: URLSearchParams): FieldError[] {
    const errors: FieldError[] = [];
    const cameras = query.getAll('camera');
    if (cameras.some((camera) => !CAMERA_ID.test(camera))) {
      errors.push({ path: 'camera', message: 'Must be a camera id.' });
    } else if (cameras.length > SEARCH_MAX_CAMERAS) {
      errors.push({ path: 'camera', message: `At most ${String(SEARCH_MAX_CAMERAS)} cameras.` });
    }
    const types = query.getAll('type');
    // A pair is `<source>.<kind>`: the first dot splits it, and neither side may be empty.
    if (types.some((type) => type.indexOf('.') < 1 || type.indexOf('.') === type.length - 1)) {
      errors.push({
        path: 'type',
        message: 'Must be a source and a kind, such as onvif_profile_m.person.',
      });
    } else if (types.length > SEARCH_MAX_TYPES) {
      errors.push({ path: 'type', message: `At most ${String(SEARCH_MAX_TYPES)} types.` });
    }
    const from = query.get('from');
    const to = query.get('to');
    if (from !== null && !isTime(from)) {
      errors.push({ path: 'from', message: 'Must be an ISO 8601 time.' });
    }
    if (to !== null && !isTime(to)) {
      errors.push({ path: 'to', message: 'Must be an ISO 8601 time.' });
    } else if (from !== null && to !== null && isTime(from) && Date.parse(to) <= Date.parse(from)) {
      errors.push({ path: 'to', message: 'Must be after from.' });
    }
    const limit = query.get('limit');
    if (
      limit !== null &&
      !(/^\d+$/.test(limit) && Number(limit) >= 1 && Number(limit) <= SEARCH_MAX_LIMIT)
    ) {
      errors.push({
        path: 'limit',
        message: `Must be a whole number from 1 to ${String(SEARCH_MAX_LIMIT)}.`,
      });
    }
    return errors;
  }

  const handlers: Phase1cHandlers = {
    'GET search/events': (_request, _id, query) => {
      const errors = searchErrors(query);
      if (errors.length > 0) return invalid('The query cannot be used', errors);
      const cameras = new Set(query.getAll('camera'));
      // Search finds detections only, as the server does (EventClasses.IsSearched): the server's own
      // events and a camera's status reports are dropped from the ask, and never found.
      const searched = (source: string, kind: string) =>
        source !== 'system' && mockClassOf(source, kind) === 'alarm';
      const sources = new Set(query.getAll('source').filter((source) => source !== 'system'));
      const types = new Set(
        query.getAll('type').filter((type) => {
          const dot = type.indexOf('.');
          return searched(type.slice(0, dot), type.slice(dot + 1));
        }),
      );
      const from = query.get('from');
      const to = query.get('to');
      const before = query.get('before');
      const limit = Number(query.get('limit') ?? SEARCH_DEFAULT_LIMIT);
      const savedId = query.get('filter');
      const timeOfDay = mockTimeOfDayOf(query);
      if (timeOfDay === 'invalid') {
        return invalid('The query cannot be used', [
          {
            path: 'timeOfDayTo',
            message:
              'Give both timeOfDayFrom and timeOfDayTo as HH:mm (00:00 to 23:59), and not the same time.',
          },
        ]);
      }
      // A module's text and lists: its read events too, refused while it is off.
      const text = query.get('text')?.trim() ?? '';
      const lists = query.getAll('list');
      // People and unknown faces, the faces module's.
      const people = query.getAll('person');
      const unknownFaces = query.get('unknownFaces') === 'true';
      const asksModules = text !== '' || lists.length > 0 || people.length > 0 || unknownFaces;
      const modules = env.moduleSearch?.() ?? null;
      // A module the search needs that is off is the box's module-off, naming it, as the server answers it:
      // text needs plates; a list plates or faces; a person or unknown faces needs faces.
      const on = modules?.on ?? { plates: false, faces: false };
      const off =
        text !== '' && !on.plates
          ? { path: 'text', module: 'plates', name: 'Licence plates' }
          : lists.length > 0 && !on.plates && !on.faces
            ? { path: 'list', module: 'plates', name: 'Licence plates' }
            : (people.length > 0 || unknownFaces) && !on.faces
              ? {
                  path: people.length > 0 ? 'person' : 'unknownFaces',
                  module: 'faces',
                  name: 'Face recognition',
                }
              : null;
      if (asksModules && off !== null) {
        return problem(409, `${off.name} is off`, {
          type: PROBLEM_MODULE_OFF,
          detail: `Switch ${off.name} on for a camera to search by it.`,
          module: off.module,
          errors: [
            {
              path: off.path,
              message: 'The condition needs its module switched on for a camera first.',
            },
          ],
        });
      }
      // The box's own refusal of a text with nothing to look for, or too long.
      if (text !== '' && (text.length > TEXT_MAX_LENGTH || !/[\p{L}\p{N}?]/u.test(text))) {
        return invalid('The request cannot be used as it is', [
          {
            path: 'text',
            message: `Give some letters or digits, at most ${String(TEXT_MAX_LENGTH)} characters; ? is one character and * any run.`,
          },
        ]);
      }
      const searchedEvents =
        modules === null
          ? events
          : [...modules.events, ...events].toSorted((a, b) =>
              b.event.start.localeCompare(a.event.start),
            );
      const modulePasses = (details: EventDetails) =>
        !asksModules ||
        (modules?.passes(details, {
          text: text === '' ? null : text,
          lists,
          people,
          unknownFaces,
        }) ??
          false);
      const zone = env.zone?.() ?? 'UTC';
      const savedPasses = (event: BoxEventModel, details: EventDetails) =>
        savedId === null ||
        env.savedFilter?.(savedId, {
          cameraId: event.cameraId,
          source: event.source,
          kind: event.kind,
          label: details.objectClass,
          score: details.confidence,
          start: event.start,
        }) === true;
      if (savedId !== null && env.savedFilter !== undefined) {
        const probe = { cameraId: null, source: '', kind: '', label: null, score: null, start: '' };
        if (env.savedFilter(savedId, probe) === null) return notFound('The filter was not found');
      }

      const matching = searchedEvents.filter(
        ({ event, details }) =>
          env.maySeeEvent(event) &&
          savedPasses(event, details) &&
          modulePasses(details) &&
          searched(event.source, event.kind) &&
          (cameras.size === 0 || (event.cameraId !== null && cameras.has(event.cameraId))) &&
          // Source and type together are a union: a hit may match either. Asked for nothing: every detection.
          (sources.size + types.size === 0 ||
            sources.has(event.source) ||
            types.has(`${event.source}.${event.kind}`)) &&
          // Overlap: it began before `to` (exclusive) and is open or ended at or after `from`.
          (to === null || Date.parse(event.start) < Date.parse(to)) &&
          (from === null || event.end === null || Date.parse(event.end) >= Date.parse(from)) &&
          (timeOfDay === null ||
            mockOverlapsTimeOfDay(
              Date.parse(event.start),
              event.end === null ? now : Date.parse(event.end),
              timeOfDay,
              zone,
            )),
      );
      let rest = matching;
      if (before !== null) {
        const at = matching.findIndex(({ event }) => event.id === before);
        rest = at < 0 ? [] : matching.slice(at + 1);
      }
      const items: EventHit[] = rest.slice(0, limit).map(({ event, details }) => ({
        event,
        details,
        footage: footageOf(event),
        // The box's default rolls (`events.pre_roll` 5 s, `events.post_roll` 10 s): the mock keeps no override of them.
        ...(event.cameraId === null ? {} : { preRollMs: 5_000, postRollMs: 10_000 }),
      }));
      const last = items.at(-1);
      return ok(200, {
        items,
        ...(rest.length > limit && last !== undefined ? { next: last.event.id } : {}),
        ...(before === null
          ? {
              total: {
                count: Math.min(matching.length, SEARCH_COUNT_CAP),
                more: matching.length > SEARCH_COUNT_CAP,
              },
            }
          : {}),
      });
    },

    // One event as a result (a notice's link): 404 alike for one not kept and one not the user's.
    'GET search/events/{id}': (_request, id) => {
      // The feed's events too (an alert's push names its event, which the demo's log does not hold).
      const found =
        [...(env.moduleSearch?.()?.events ?? []), ...events].find(({ event }) => event.id === id) ??
        env.feedEvent?.(id) ??
        undefined;
      if (found === undefined || !env.maySeeEvent(found.event)) {
        return notFound('The event was not found');
      }
      const { event, details } = found;
      return ok(200, {
        event,
        details,
        footage: footageOf(event),
        ...(event.cameraId === null ? {} : { preRollMs: 5_000, postRollMs: 10_000 }),
      });
    },

    'GET devices/{id}/footage/days': (_request, id, query) => {
      if (!(id in SEARCH_CAMERAS)) return notFound('No such camera');
      if (!env.mayPlayBack(id)) return forbidden();
      const from = query.get('from');
      const to = query.get('to');
      const errors: FieldError[] = [];
      if (from === null || !isDate(from)) {
        errors.push({ path: 'from', message: 'Must be a date, YYYY-MM-DD.' });
      }
      if (to === null || !isDate(to)) {
        errors.push({ path: 'to', message: 'Must be a date, YYYY-MM-DD.' });
      }
      if (errors.length === 0 && from !== null && to !== null) {
        const span = (dateMs(to) - dateMs(from)) / DAY_MS;
        if (span < 0) errors.push({ path: 'to', message: 'Must not be before from.' });
        else if (span > FOOTAGE_DAYS_MAX - 1) {
          errors.push({
            path: 'to',
            message: `At most ${String(FOOTAGE_DAYS_MAX)} days.`,
          });
        }
      }
      if (errors.length > 0 || from === null || to === null) {
        return invalid('The query cannot be used', errors);
      }
      if (!DAYS_CAMERAS.includes(id)) {
        return problem(503, 'The recorder does not answer', { type: PROBLEM_MEDIA_UNAVAILABLE });
      }

      const todayMs = Math.floor(now / DAY_MS) * DAY_MS;
      const days: FootageDay[] = [];
      for (let startMs = dateMs(from); startMs <= dateMs(to); startMs += DAY_MS) {
        if (startMs > todayMs) break;
        const back = (todayMs - startMs) / DAY_MS;
        days.push(dayOf(id, startMs, back));
      }
      return ok(200, { zone: 'UTC', days });
    },
  };

  /** One day of a camera's footage; `back` counts the days back from today. */
  function dayOf(cameraId: string, startMs: number, back: number): FootageDay {
    const endMs = startMs + DAY_MS;
    const recordedUntil = Math.min(endMs, now);
    const stream = (role: StreamRole): FootageDayStream => {
      const kept =
        back < (cameraId === GATE ? FRONT_GATE_KEEPS_DAYS : HISTORY_DAYS) &&
        !(cameraId === GANTRY && back === 3) &&
        !(cameraId === GANTRY && back === 2 && role === 'main');
      if (!kept) {
        return { role, recordedMs: 0, holes: 0, droppedMs: 0, first: null, last: null };
      }
      const holes = cameraId === YARD && back === 4 && role === 'main' ? 3 : 0;
      const droppedMs = holes > 0 ? 120_000 : 0;
      return {
        role,
        recordedMs: recordedUntil - startMs - droppedMs,
        holes,
        droppedMs,
        first: new Date(startMs).toISOString(),
        last: new Date(recordedUntil).toISOString(),
      };
    };
    return {
      date: new Date(startMs).toISOString().slice(0, 10),
      start: new Date(startMs).toISOString(),
      end: new Date(endMs).toISOString(),
      streams: STREAM_ROLES.map(stream),
    };
  }

  /** An event the ingest took after the start: found by the search from now on, in its place by start. */
  const hold = (event: BoxEventModel) => {
    if (events.some((stored) => stored.event.id === event.id)) return;
    const at = events.findIndex((stored) => stored.event.start < event.start);
    const stored: Stored = {
      event,
      details: { rule: null, objectClass: null, confidence: null, timeSource: 'camera' },
    };
    events.splice(at < 0 ? events.length : at, 0, stored);
  };

  const eventFacts = (eventId: string) => {
    const stored = events.find((one) => one.event.id === eventId);
    if (stored === undefined) return null;
    const { event, details } = stored;
    return {
      cameraId: event.cameraId,
      source: event.source,
      kind: event.kind,
      label: details.objectClass,
      score: details.confidence,
      start: event.start,
    };
  };

  return { handlers, hold, events: () => events.map((stored) => stored.event), eventFacts };
}
