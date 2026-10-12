import {
  Cctv,
  ClipboardList,
  History,
  LayoutGrid,
  ScanSearch,
  Settings,
  Workflow,
  type LucideIcon,
} from 'lucide-react';

export interface Area {
  id: string;
  label: string;
  icon: LucideIcon;
  /** Where the rail shows it: main areas at the top, settings and logs at the bottom. */
  group: 'main' | 'footer';
}

/** The areas of the tech spec's "Core screens". Only Devices is built so far. */
export const AREAS: readonly Area[] = [
  { id: 'live', label: 'Live', icon: LayoutGrid, group: 'main' },
  { id: 'timeline', label: 'Timeline', icon: History, group: 'main' },
  { id: 'search', label: 'Search', icon: ScanSearch, group: 'main' },
  { id: 'rules', label: 'Rules', icon: Workflow, group: 'main' },
  { id: 'devices', label: 'Devices', icon: Cctv, group: 'main' },
  { id: 'settings', label: 'Settings', icon: Settings, group: 'footer' },
  { id: 'logs', label: 'Logs', icon: ClipboardList, group: 'footer' },
];

/** Devices is the landing area until the live grid exists. */
export const DEFAULT_AREA_ID = 'devices';

/** Hash routes need no server rewrite rule and work under any base path. */
export function areaHref(id: string): string {
  return `#/${id}`;
}
