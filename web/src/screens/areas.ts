import {
  Activity,
  Bell,
  Car,
  Cctv,
  ClipboardList,
  FolderOpen,
  History,
  LayoutGrid,
  ScanSearch,
  Settings,
  Workflow,
  type LucideIcon,
} from 'lucide-react';
import type { ComponentType } from 'react';
import type { Permission } from '../api/types';
import { Alerts } from './alerts/Alerts';
import { Devices } from './Devices';
import { Live } from './Live';
import { Cases } from './Cases';
import { Logs } from './Logs';
import { Placeholder } from './Placeholder';
import { Settings as SettingsScreen } from './Settings';
import { Recordings } from './Recordings';
import { Search } from './Search';
import { System } from './System';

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
  /** Where the rail shows it: main areas at the top, settings and logs at the bottom. */
  group: 'main' | 'footer';
  screen: ComponentType<ScreenProps>;
  /** What the user must hold to see the area in the rail and open it; `admin` is an administrator. */
  needs?: Permission | 'admin';
  /**
   * The module whose screen it is: the area is in the rail and opens only while the
   * module is on; while it is off its address is a page that is not there.
   */
  module?: string;
}

/**
 * The areas of the tech spec's "Core screens": the rail, the routes and the screens
 * all come from this list. Building an area means replacing its `Placeholder`.
 */
export const AREAS: readonly Area[] = [
  { id: 'live', label: 'Live', icon: LayoutGrid, group: 'main', screen: Live },
  // The alert rules' feed, second; its Rules tab is an administrator's.
  { id: 'alerts', label: 'Alerts', icon: Bell, group: 'main', screen: Alerts },
  {
    id: 'timeline',
    label: 'Recordings',
    icon: History,
    group: 'main',
    screen: Recordings,
    needs: 'playback',
  },
  { id: 'search', label: 'Search', icon: ScanSearch, group: 'main', screen: Search },
  // The plates module's screen (manifest `plates`, route `/plates`); the screen itself is 1f Task 17.
  {
    id: 'plates',
    label: 'Plates',
    icon: Car,
    group: 'main',
    screen: Placeholder,
    module: 'plates',
  },
  // Phase 3's rules that make the system do things: never one page with alert rules.
  {
    id: 'automations',
    label: 'Automations',
    icon: Workflow,
    group: 'main',
    screen: Placeholder,
  },
  { id: 'devices', label: 'Devices', icon: Cctv, group: 'main', screen: Devices },
  {
    id: 'cases',
    label: 'Cases',
    icon: FolderOpen,
    group: 'main',
    screen: Cases,
    needs: 'playback',
  },
  { id: 'settings', label: 'Settings', icon: Settings, group: 'footer', screen: SettingsScreen },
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
    needs: 'admin',
  },
];

/**
 * Old addresses of renamed areas: `#/rules` (and anything after it) opens Automations, Phase 3's
 * rules, since the alert rules have their own tab on the Alerts page.
 */
export const RENAMED_AREAS: Readonly<Record<string, string>> = { rules: 'automations' };

/** The live grid is the landing area. */
export const DEFAULT_AREA_ID = 'live';

/** Hash routes need no server rewrite rule and work under any base path. */
export function areaHref(id: string): string {
  return `#/${id}`;
}
