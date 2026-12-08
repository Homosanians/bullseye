/*
 * The Live grid's choices of this browser (design 2.7, Task L7): how many columns All cameras and
 * automatic views show, (for L8) whether the grid is a list, and whether the other cameras sit
 * on the left of one camera shown large or under it (the wide layout). A phone wants 1 column and
 * a TV wants 5, so they are kept per browser in `localStorage`, never on the box, and anyone may
 * change them.
 * One in-memory store holds them, so that View options and the grid see a change at once.
 */
import { useSyncExternalStore } from 'react';
import { parseColumnsChoice, type ColumnsChoice } from './layout';

const COLUMNS_KEY = 'bullseye.liveColumns';
const LIST_KEY = 'bullseye.liveListMode';
const THUMBS_KEY = 'bullseye.liveThumbs';
const MARKS_KEY = 'bullseye.liveTimelineEvents';
const MARKS_HIDDEN_KEY = 'bullseye.liveTimelineEventsHidden';
const GRID_TIMELINE_KEY = 'bullseye.liveGridTimeline';
const OTHER_STRIP_KEY = 'bullseye.liveOtherStrip';
const EVENTS_OPEN_KEY = 'bullseye.liveEventsOpenCamera';

/** Where the other cameras sit beside one camera shown large, on a wide screen. */
export type ThumbsPlace = 'left' | 'bottom';

/**
 * What the grid's timeline marks: nothing, or its cameras' events under one of the filters the
 * Events page lists: All events, Detections or a saved filter (`filter:<id>`).
 */
export type TimelineEvents = 'off' | 'detections' | 'all' | `filter:${string}`;

/** A stored choice; Detections for none, for the Alerts of an older release, or for one this build does not know. */
export function parseTimelineEvents(value: string | null): TimelineEvents {
  if (value === 'off' || value === 'detections' || value === 'all') return value;
  if (value?.startsWith('filter:') === true && value.length > 'filter:'.length)
    return value as TimelineEvents;
  return 'detections';
}

/**
 * The timeline's choice as it can be drawn: a filter that is gone (deleted, or no longer mine to
 * use) marks Detections, once the filters are read; until then the choice stands.
 */
export function timelineChoice(
  events: TimelineEvents,
  filters: { has: (id: string) => boolean },
  read: boolean,
): TimelineEvents {
  if (!events.startsWith('filter:') || !read) return events;
  return filters.has(events.slice('filter:'.length)) ? events : 'detections';
}

export interface LivePrefs {
  columns: ColumnsChoice;
  list: boolean;
  thumbs: ThumbsPlace;
  /** The grid timeline's event marks. */
  events: TimelineEvents;
  /**
   * The cameras whose marks the grid's timeline leaves out. Kept as the ones left out, so that
   * a camera added later is shown (ticked) until it is cleared.
   */
  eventsHidden: readonly string[];
  /**
   * A phone held upright: the grid's timeline docked under the cameras. Off by
   * default there; the tablet and the desktop always show it.
   */
  gridTimeline: boolean;
  /** A phone held upright: the other cameras' strip over one camera. Off by default; elsewhere as ever. */
  otherStrip: boolean;
  /**
   * A press on an event of the grid (a mark of its timeline, a row of its Detections, the phone's
   * Alerts) opens that camera at the event. Off, the grid stays and every camera plays from that
   * moment. On by default.
   */
  eventsOpenCamera: boolean;
}

const KEYS: readonly string[] = [
  COLUMNS_KEY,
  LIST_KEY,
  THUMBS_KEY,
  MARKS_KEY,
  MARKS_HIDDEN_KEY,
  GRID_TIMELINE_KEY,
  OTHER_STRIP_KEY,
  EVENTS_OPEN_KEY,
];

const sameList = (a: readonly string[], b: readonly string[]) =>
  a.length === b.length && a.every((id, at) => id === b[at]);

const same = (a: LivePrefs, b: LivePrefs) =>
  a.columns === b.columns &&
  a.list === b.list &&
  a.thumbs === b.thumbs &&
  a.events === b.events &&
  sameList(a.eventsHidden, b.eventsHidden) &&
  a.gridTimeline === b.gridTimeline &&
  a.otherStrip === b.otherStrip &&
  a.eventsOpenCamera === b.eventsOpenCamera;

/**
 * Auto, Grid, the others on the left, Alerts on the timeline, and on a phone no docked grid timeline
 * and no strip over one camera, and an event opens its camera: a fresh browser, and one whose
 * storage refuses.
 */
const DEFAULTS: LivePrefs = Object.freeze({
  columns: 'auto',
  list: false,
  thumbs: 'left',
  events: 'detections',
  eventsHidden: Object.freeze([]),
  gridTimeline: false,
  otherStrip: false,
  eventsOpenCamera: true,
});

/** The left-out cameras as stored: a JSON list of ids; anything else is none. */
function parseHidden(text: string | null): readonly string[] {
  if (text === null) return DEFAULTS.eventsHidden;
  try {
    const value: unknown = JSON.parse(text);
    return Array.isArray(value)
      ? value.filter((id): id is string => typeof id === 'string')
      : DEFAULTS.eventsHidden;
  } catch {
    return DEFAULTS.eventsHidden;
  }
}

const listeners = new Set<() => void>();
/**
 * The choices as this page knows them: read from the browser's storage once, then the source of
 * truth, so that a browser that will not keep them still has the page's own answer. One object,
 * replaced on a change only, as `useSyncExternalStore` needs. Null until read.
 */
let held: LivePrefs | null = null;
/** The browser refused the last write: what it holds is older than the page's answer. */
let unkept = false;

/** What the browser holds; null where its storage is blocked. */
function storedOrNull(): LivePrefs | null {
  try {
    const storage = window.localStorage;
    return {
      columns: parseColumnsChoice(storage.getItem(COLUMNS_KEY)),
      list: storage.getItem(LIST_KEY) === '1',
      thumbs: storage.getItem(THUMBS_KEY) === 'bottom' ? 'bottom' : 'left',
      events: parseTimelineEvents(storage.getItem(MARKS_KEY)),
      eventsHidden: parseHidden(storage.getItem(MARKS_HIDDEN_KEY)),
      gridTimeline: storage.getItem(GRID_TIMELINE_KEY) === '1',
      otherStrip: storage.getItem(OTHER_STRIP_KEY) === '1',
      eventsOpenCamera: storage.getItem(EVENTS_OPEN_KEY) !== '0',
    };
  } catch {
    return null;
  }
}

function read(): LivePrefs {
  // Storage is blocked: the choices last as long as the page.
  held ??= storedOrNull() ?? DEFAULTS;
  return held;
}

const tell = () => {
  listeners.forEach((listener) => {
    listener();
  });
};

/** The choices now. */
export function getLivePrefs(): LivePrefs {
  return read();
}

/** Changes some of the choices, for this browser. */
export function setLivePrefs(next: Partial<LivePrefs>): void {
  const was = read();
  const now: LivePrefs = { ...was, ...next };
  if (same(now, was)) return;
  held = now;
  try {
    if (now.columns !== was.columns) window.localStorage.setItem(COLUMNS_KEY, String(now.columns));
    if (now.list !== was.list) window.localStorage.setItem(LIST_KEY, now.list ? '1' : '0');
    if (now.thumbs !== was.thumbs) window.localStorage.setItem(THUMBS_KEY, now.thumbs);
    if (now.events !== was.events) window.localStorage.setItem(MARKS_KEY, now.events);
    if (now.gridTimeline !== was.gridTimeline) {
      window.localStorage.setItem(GRID_TIMELINE_KEY, now.gridTimeline ? '1' : '0');
    }
    if (now.otherStrip !== was.otherStrip) {
      window.localStorage.setItem(OTHER_STRIP_KEY, now.otherStrip ? '1' : '0');
    }
    if (now.eventsOpenCamera !== was.eventsOpenCamera) {
      window.localStorage.setItem(EVENTS_OPEN_KEY, now.eventsOpenCamera ? '1' : '0');
    }
    if (!sameList(now.eventsHidden, was.eventsHidden)) {
      window.localStorage.setItem(MARKS_HIDDEN_KEY, JSON.stringify(now.eventsHidden));
    }
    unkept = false;
  } catch {
    // Not kept past this page.
    unkept = true;
  }
  tell();
}

/**
 * Takes what the browser holds now, if it differs. Where the browser refuses to read, or did not
 * keep the page's last change, the page keeps its own answer.
 */
function refresh(): boolean {
  const was = read();
  const now = unkept ? null : storedOrNull();
  if (now === null) return false;
  if (same(now, was)) return false;
  held = now;
  return true;
}

/** Another tab of this browser changed them. */
function onStorage(event: StorageEvent) {
  if (event.key !== null && !KEYS.includes(event.key)) return;
  if (refresh()) tell();
}

const subscribe = (listener: () => void) => {
  // Nobody listened while another tab may have changed them: read the browser again. React
  // compares the snapshot once it has subscribed, so the new value renders.
  if (listeners.size === 0) {
    refresh();
    window.addEventListener('storage', onStorage);
  }
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
    if (listeners.size === 0) window.removeEventListener('storage', onStorage);
  };
};

const serverSnapshot = () => DEFAULTS;

/** The choices and their setter, shared by View options and the grid. */
export function useLivePrefs(): [LivePrefs, (next: Partial<LivePrefs>) => void] {
  const prefs = useSyncExternalStore(subscribe, read, serverSnapshot);
  return [prefs, setLivePrefs];
}
