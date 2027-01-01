import { createApiClient, type Fetch } from '../api/client';
import {
  FILTER_ALL_EVENTS_ID,
  FILTER_DETECTIONS_ID,
  type AlertWhy,
  type EventKind,
  type FeedRow,
  type FeedView,
  type FilterPlace,
  type SavedFilter,
  type Zone,
} from '../api/types';

/*
 * A box for the feed's tests: the feed's three lists, the user's views, the saved filters
 * and the feed under one (`filter=`: its rows of a person), zones per camera and the rule
 * routes the feed calls, each request kept. Not part of the app.
 */

export const FAKE_NOW = Date.parse('2026-11-05T12:00:00Z');
const MINUTE = 60_000;

const at = (minutesAgo: number) => new Date(FAKE_NOW - minutesAgo * MINUTE).toISOString();

function row(id: string, minutesAgo: number, extra: Partial<FeedRow>): FeedRow {
  return {
    id,
    show: 'detection',
    cameraId: 'gate',
    start: at(minutesAgo),
    end: new Date(FAKE_NOW - minutesAgo * MINUTE + 12_000).toISOString(),
    eventId: `event-${id}`,
    objectId: `object-${id}`,
    reviewItemId: null,
    source: 'server_analytics',
    kind: null,
    label: 'person',
    score: 0.9,
    zones: [],
    ...extra,
  };
}

export const FAKE_ALERTS: FeedRow[] = [
  row('a-urgent', 30, {
    show: 'alert',
    ruleId: 'rule-door',
    ruleName: 'Front door people',
    urgency: 'critical',
    trigger: 'enters',
    pushed: true,
    reviewed: false,
  }),
  row('a-normal', 5, {
    show: 'alert',
    label: 'vehicle',
    ruleId: 'rule-gate',
    ruleName: 'Gate vehicles',
    urgency: 'normal',
    trigger: 'enters',
    pushed: false,
    reviewed: false,
  }),
];

export const FAKE_DETECTIONS: FeedRow[] = [
  row('d-person', 3, {}),
  row('d-car', 8, { label: 'vehicle' }),
];

export const FAKE_ALL: FeedRow[] = [
  ...FAKE_DETECTIONS.map((one) => ({ ...one, show: 'event' as const })),
  row('e-motion', 4, {
    show: 'event',
    source: 'server_motion',
    kind: 'motion',
    label: null,
    objectId: null,
    score: null,
  }),
];

/** The box's kinds: a camera's person and tamper, our person and motion, a status report. */
export const FAKE_KINDS: EventKind[] = [
  { source: 'onvif_profile_m', kind: 'person', class: 'alarm' },
  { source: 'server_analytics', kind: 'person', class: 'alarm' },
  { source: 'onvif_profile_t', kind: 'tamper', class: 'alarm' },
  { source: 'server_motion', kind: 'motion', class: 'alarm' },
  { source: 'onvif_profile_t', kind: 'vendor.Monitoring/ProcessorUsage', class: 'status' },
];

export const FAKE_ZONES: Record<string, Zone[]> = {
  gate: [zone('z-gate-street', 'Street'), zone('z-gate-drive', 'Drive')],
  yard: [zone('z-yard-street', 'street')],
  door: [],
};

function zone(id: string, name: string): Zone {
  return {
    id,
    name,
    kind: 'zone',
    points: [
      { x: 0, y: 0 },
      { x: 1, y: 0 },
      { x: 1, y: 1 },
    ],
    labels: [],
    minBoxHeight: null,
    color: 'zone-1',
  };
}

export const FAKE_WHY: AlertWhy = {
  alertId: 'a-urgent',
  ruleId: 'rule-door',
  ruleName: 'Front door people',
  ruleExists: true,
  conditions: 'People entering Door',
  urgency: 'critical',
  matched: {
    zones: [{ id: 'z-door', name: 'Door' }],
    label: 'person',
    score: 0.91,
    trigger: 'enters',
    scheduled: true,
  },
  push: { state: 'not-sent', reasons: ['muted'] },
};

function savedFilter(id: string, name: string, extra: Partial<SavedFilter> = {}): SavedFilter {
  return {
    id,
    name,
    visibility: 'public',
    builtIn: null,
    ownerUserId: null,
    createdBy: null,
    conditions: { version: 1, all: [] },
    revision: 1,
    created: at(60 * 24),
    updated: at(60 * 24),
    hiddenCameras: 0,
    ...extra,
  };
}

/** The built-ins, then a rule's public filter (same id as the rule) and a user's private one. */
export const FAKE_FILTERS: SavedFilter[] = [
  savedFilter(FILTER_ALL_EVENTS_ID, 'All events', { builtIn: 'all_events' }),
  savedFilter(FILTER_DETECTIONS_ID, 'Detections', {
    builtIn: 'detections',
    conditions: { version: 1, all: [{ kind: 'label', include: [], leaveOut: [] }] },
  }),
  savedFilter('rule-door', 'Front door people', {
    conditions: { version: 1, all: [{ kind: 'label', include: ['person'], leaveOut: [] }] },
  }),
  savedFilter('mine', 'My cars', {
    visibility: 'private',
    ownerUserId: 'u1',
    createdBy: 'u1',
    conditions: { version: 1, all: [{ kind: 'label', include: ['vehicle'], leaveOut: [] }] },
  }),
];

export function fakeFeedBox(options: { views?: FeedView[]; filters?: SavedFilter[] } = {}) {
  const asked: { method: string; path: string; query: URLSearchParams; body?: unknown }[] = [];
  let views: FeedView[] = [...(options.views ?? [])];
  const filters = [...(options.filters ?? FAKE_FILTERS)];
  let places: FilterPlace[] = [];
  let doorSubscription = {
    id: 'sub-door',
    userId: 'u1',
    filterId: 'rule-door',
    channels: [] as string[],
    level: 'critical',
    breakSeconds: null,
    quietHours: null,
    setBy: 'self',
    setByUserId: null,
    policy: 'may_leave',
    pausedUntil: null as string | null,
    mayLeave: true,
    followsLevel: true,
    nudge: 0,
    urgency: 'critical',
  };
  let nextView = views.length + 1;
  const json = (body: unknown, status = 200) => Response.json(body, { status });
  const fetch: Fetch = (input, init) => {
    const url = new URL(input, 'https://box.example');
    const method = init?.method ?? 'GET';
    const path = url.pathname.replace(/^\/api\/v1\//, '');
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as unknown) : undefined;
    asked.push({ method, path, query: url.searchParams, ...(body === undefined ? {} : { body }) });
    const route = `${method} ${path}`;
    if (route === 'GET feed') {
      const show = url.searchParams.get('show');
      const saved = url.searchParams.get('filter');
      const rows =
        saved !== null
          ? [
              // `quiet`: a filter nothing passed yet (the empty list).
              ...FAKE_ALL.filter(
                (one) =>
                  saved !== 'quiet' && one.label === (saved === 'mine' ? 'vehicle' : 'person'),
              ),
              // The door rule's filter keeps its urgent lane: an older urgent event.
              ...(saved === 'rule-door'
                ? [{ ...row('e-urgent', 40, { show: 'event' }), urgency: 'critical' as const }]
                : []),
            ]
          : show === 'alerts'
            ? FAKE_ALERTS
            : show === 'detections'
              ? FAKE_DETECTIONS
              : FAKE_ALL;
      return Promise.resolve(json({ items: rows }));
    }
    if (route === 'GET filters') return Promise.resolve(json({ filters }));
    if (route === 'POST filters') {
      const made: SavedFilter = {
        ...(body as Pick<SavedFilter, 'name' | 'visibility' | 'conditions'>),
        id: `made-${String(filters.length)}`,
        builtIn: null,
        ownerUserId: 'u1',
        createdBy: 'u1',
        revision: 1,
        created: '2026-01-02T03:04:05Z',
        updated: '2026-01-02T03:04:05Z',
        hiddenCameras: 0,
      };
      filters.push(made);
      return Promise.resolve(json(made, 201));
    }
    const subscriptionOf = /^filters\/([^/]+)\/subscription$/.exec(path)?.[1];
    if (subscriptionOf !== undefined && method === 'GET')
      return Promise.resolve(
        json({
          subscription: subscriptionOf === 'rule-door' ? doorSubscription : null,
          urgency: subscriptionOf === 'rule-door' ? 'critical' : 'normal',
        }),
      );
    if (subscriptionOf !== undefined && method === 'PUT') {
      const sent = body as { channels?: string[] | null };
      doorSubscription = {
        ...doorSubscription,
        ...(body as object),
        channels: sent.channels ?? [],
        followsLevel: !sent.channels,
      };
      return Promise.resolve(json(doorSubscription));
    }
    if (route === 'GET filters/summary')
      return Promise.resolve(
        json([
          {
            filterId: 'rule-door',
            count: 46,
            capped: false,
            notifiesMe: true,
            notifiesEveryone: false,
            rules: [{ kind: 'urgency', on: true, offUntil: null, level: 'critical' }],
          },
          {
            filterId: 'mine',
            count: 0,
            capped: false,
            notifiesMe: false,
            notifiesEveryone: false,
            rules: [],
          },
        ]),
      );
    if (route === 'GET filters/places') return Promise.resolve(json(places));
    if (route === 'PUT filters/places') {
      const draft = body as { places: { filterId: string; pinned?: boolean; hidden?: boolean }[] };
      places = draft.places.map((one, position) => ({
        filterId: one.filterId,
        position,
        pinned: one.pinned ?? false,
        hidden: one.hidden ?? false,
      }));
      return Promise.resolve(json(places));
    }
    if (route === 'GET feed-views') return Promise.resolve(json(views));
    if (route === 'POST feed-views') {
      const draft = body as { name: string; filter?: object };
      const view: FeedView = {
        id: `view-${String(nextView++)}`,
        name: draft.name,
        filter: draft.filter ?? {},
        position: views.length,
      };
      views = [...views, view];
      return Promise.resolve(json(view, 201));
    }
    const viewId = /^feed-views\/([^/]+)$/.exec(path)?.[1];
    if (viewId !== undefined && method === 'PUT') {
      const draft = body as { name: string; filter?: object };
      const kept = views.find((one) => one.id === viewId);
      if (!kept) return Promise.resolve(json({ title: 'Not found', status: 404 }, 404));
      const changed = { ...kept, name: draft.name, filter: draft.filter ?? {} };
      views = views.map((one) => (one.id === viewId ? changed : one));
      return Promise.resolve(json(changed));
    }
    if (viewId !== undefined && method === 'DELETE') {
      views = views.filter((one) => one.id !== viewId);
      return Promise.resolve(new Response(null, { status: 204 }));
    }
    const zonesOf = /^devices\/([^/]+)\/zones$/.exec(path)?.[1];
    if (zonesOf !== undefined) return Promise.resolve(json(FAKE_ZONES[zonesOf] ?? []));
    if (route === 'GET alert-rules') return Promise.resolve(json([]));
    if (route === 'GET events/kinds') return Promise.resolve(json({ items: FAKE_KINDS }));
    if (/^alert-rules\/[^/]+\/mute$/.test(path) && method === 'PUT') {
      return Promise.resolve(json({ mutedUntil: new Date(FAKE_NOW + 60 * MINUTE).toISOString() }));
    }
    if (/^feed\/[^/]+\/why$/.test(path)) return Promise.resolve(json(FAKE_WHY));
    return Promise.resolve(json({ title: 'Not found', status: 404 }, 404));
  };
  const api = createApiClient({ fetch });
  const feedAsks = () => asked.filter((one) => one.method === 'GET' && one.path === 'feed');
  /** Another page, or another administrator, deletes a filter. */
  const deleteFilter = (id: string) => {
    filters.splice(
      filters.findIndex((one) => one.id === id),
      1,
    );
  };
  return { api, fetch, asked, feedAsks, views: () => views, deleteFilter };
}
