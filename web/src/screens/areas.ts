import {
  Activity,
  Cctv,
  ClipboardList,
  FolderOpen,
  History,
  LayoutGrid,
  ListVideo,
  Settings,
  SlidersHorizontal,
  type LucideIcon,
} from 'lucide-react';
import { lazy, type ComponentType } from 'react';
import { CASES_FEATURE } from '../api/featureAccess';
import type { Permission } from '../api/types';
import { MODULE_MANIFESTS, MODULE_SCREENS, moduleAreas } from '../modules/screens';
import { legacyEventsHref } from './events/eventsAddress';
import { Live } from './Live';

/*
 * Live, the landing area, is in the first download with the shell. Every other area's screen is
 * a chunk of its own, loaded when it is first opened (the shell's Suspense draws its wait) or
 * fetched ahead while the page is idle (`preloadScreens`), so a phone's first load is the shell
 * and Live only.
 */
const loadEvents = () => import('./events/Events');
const loadRecordings = () => import('./Recordings');
const loadDevices = () => import('./Devices');
const loadCases = () => import('./Cases');
const loadSettings = () => import('./Settings');
const loadLogs = () => import('./Logs');
const loadSystem = () => import('./System');

const Events = lazy(async () => ({ default: (await loadEvents()).Events }));
const Recordings = lazy(async () => ({ default: (await loadRecordings()).Recordings }));
const Devices = lazy(async () => ({ default: (await loadDevices()).Devices }));
const Cases = lazy(async () => ({ default: (await loadCases()).Cases }));
const SettingsScreen = lazy(async () => ({ default: (await loadSettings()).Settings }));
const Logs = lazy(async () => ({ default: (await loadLogs()).Logs }));
const System = lazy(async () => ({ default: (await loadSystem()).System }));
const Preferences = lazy(async () => ({
  default: (await import('./preferences/Preferences')).Preferences,
}));

/**
 * Fetches the screens a person most likely opens next, the phone bar's places after Live, while
 * the page is idle: the chunk is then at hand when they go there. A failure is left for the
 * screen's own load to meet when it is opened.
 */
export function preloadScreens() {
  for (const load of [loadEvents, loadRecordings, loadDevices]) {
    load().catch(() => undefined);
  }
}

export interface ScreenProps {
  area: Area;
  /**
   * The rest of the route after the area: `#/devices/gate/streams` gives the Devices
   * screen `gate/streams`. Empty on the area's own page. What it means is up to the screen.
   */
  path: string;
}

export interface Area {
  id: string;
  label: string;
  icon: LucideIcon;
  /**
   * Where the rail shows it: main areas at the top, settings and logs at the bottom. `account`: not
   * in the rail at all; it opens from the avatar menu (More on a phone), as Preferences does.
   */
  group: 'main' | 'footer' | 'account';
  screen: ComponentType<ScreenProps>;
  /** What the user must hold to see the area in the rail and open it; `admin` is an administrator. */
  needs?: Permission | 'admin';
  /**
   * The feature the area is (permissions layer 1): it is in the rail and opens only for a user who
   * views it or more. The core's `cases`, or a module's manifest `userAccess.feature`.
   */
  feature?: string;
  /**
   * The module whose screen it is: the area is in the rail and opens only while the
   * module is on; while it is off its address is a page that is not there.
   */
  module?: string;
}

/**
 * The areas of the tech spec's "Core screens": the rail, the routes and the screens
 * all come from this list. An area joins it when its screen is built: an unbuilt one is never
 * shown (on a "Plates: This area is not built yet" page). The modules' screens
 * follow the core's, from their manifests and folders (`modules/screens.ts`); Automations (Phase
 * 3's rules) joins in Phase 3.
 */
const CORE_AREAS: readonly Area[] = [
  { id: 'live', label: 'Live', icon: LayoutGrid, group: 'main', screen: Live },
  // Search and the feed as one page, second (the events page plan, E-R1; it replaces Alerts and
  // Search); its Rules tab is an administrator's.
  { id: 'events', label: 'Events', icon: ListVideo, group: 'main', screen: Events },
  {
    id: 'timeline',
    label: 'Recordings',
    icon: History,
    group: 'main',
    screen: Recordings,
    needs: 'playback',
  },
  { id: 'devices', label: 'Devices', icon: Cctv, group: 'main', screen: Devices },
  {
    id: 'cases',
    label: 'Cases',
    icon: FolderOpen,
    group: 'main',
    screen: Cases,
    needs: 'playback',
    feature: CASES_FEATURE,
  },
  // Only what changes Bullseye for everyone: an admin's. Anyone else's own
  // settings are in Preferences.
  {
    id: 'settings',
    label: 'Settings',
    icon: Settings,
    group: 'footer',
    screen: SettingsScreen,
    needs: 'admin',
  },
  {
    id: 'logs',
    label: 'Logs',
    icon: ClipboardList,
    group: 'footer',
    screen: Logs,
    needs: 'admin',
  },
  {
    id: 'system',
    label: 'System',
    icon: Activity,
    group: 'footer',
    screen: System,
  },
  // What follows one person (Account) and what this browser keeps (This device), for everyone.
  {
    id: 'preferences',
    label: 'Preferences',
    icon: SlidersHorizontal,
    group: 'account',
    screen: Preferences,
  },
];

/**
 * Old addresses of renamed areas, by the address they open: `#/rules` (and anything after it)
 * opens the Events page's Rules tab, which holds the alert rules (E-R6).
 */
export const RENAMED_AREAS: Readonly<Record<string, string>> = { rules: '#/events/rules' };

/**
 * The addresses a module's screen may never take: the core's areas, the old ones that open
 * another (`RENAMED_AREAS`, and Search and Alerts, which `legacyEventsHref` sends to Events) and
 * the component gallery's.
 */
const TAKEN_ROUTES: ReadonlySet<string> = new Set([
  ...CORE_AREAS.map((area) => area.id),
  ...Object.keys(RENAMED_AREAS),
  'search',
  'alerts',
  'gallery',
]);

/** The modules' screens, each at a route of its own. */
const MODULE_AREAS = moduleAreas(MODULE_MANIFESTS, MODULE_SCREENS, TAKEN_ROUTES);

/** The core's areas with the modules' after them: a module's main screens after the core's main ones. */
export const AREAS: readonly Area[] = [
  ...CORE_AREAS.filter((area) => area.group === 'main'),
  ...MODULE_AREAS.filter((area) => area.group === 'main'),
  ...CORE_AREAS.filter((area) => area.group === 'footer'),
  ...MODULE_AREAS.filter((area) => area.group === 'footer'),
  ...CORE_AREAS.filter((area) => area.group === 'account'),
];

/**
 * Where an old address goes: a renamed area's (the rest of the address kept), or the Events
 * page's for the Alerts and Search pages it replaced (`legacyEventsHref`: the same results). Null
 * when the address is current.
 */
export function redirectOf(areaId: string, path: string): string | null {
  const renamed = RENAMED_AREAS[areaId];
  if (renamed !== undefined) {
    const rest = path === '' ? '' : path.startsWith('?') ? path : `/${path}`;
    return `${renamed}${rest}`;
  }
  return legacyEventsHref(areaId, path);
}

/**
 * Settings is an admin's: anyone else's old Settings address (a link to General's theme and Talk, or
 * to their notification cards) opens Preferences, where those went. Null for an administrator, and
 * while who is signed in is not known yet (`admin` null).
 */
export function preferencesRedirect(areaId: string, admin: boolean | null): string | null {
  return areaId === 'settings' && admin === false ? areaHref('preferences') : null;
}

/** The live grid is the landing area. */
export const DEFAULT_AREA_ID = 'live';

/** Hash routes need no server rewrite rule and work under any base path. */
export function areaHref(id: string): string {
  return `#/${id}`;
}
