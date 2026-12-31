import {
  Activity,
  Bell,
  Cctv,
  Clock,
  HardDrive,
  House,
  KeyRound,
  MonitorCog,
  Network,
  Puzzle,
  ScanEye,
  Settings as SettingsIcon,
  UsersRound,
  Video,
  type LucideIcon,
} from 'lucide-react';

export interface Section {
  id: string;
  label: string;
  icon: LucideIcon;
  /**
   * Only an administrator sees and opens the section. Every section is one now: Settings holds
   * only what changes Bullseye for everyone, and what follows one person is in
   * Preferences. Kept per section, so a later section open to all can still say so.
   */
  adminOnly: boolean;
}

/** The settings menu, in its groups. */
export const GROUPS: readonly (readonly Section[])[] = [
  [
    { id: 'general', label: 'General', icon: SettingsIcon, adminOnly: true },
    { id: 'recording', label: 'Recording', icon: Video, adminOnly: true },
    { id: 'storage', label: 'Storage & Retention', icon: HardDrive, adminOnly: true },
    { id: 'cameras', label: 'Cameras', icon: Cctv, adminOnly: true },
    { id: 'intelligence', label: 'Intelligence', icon: ScanEye, adminOnly: true },
    // Every source's event types and their own options, after the detector that makes some of them.
    { id: 'events', label: 'Events', icon: Activity, adminOnly: true },
    { id: 'time', label: 'Time', icon: Clock, adminOnly: true },
  ],
  [
    { id: 'notifications', label: 'Notifications', icon: Bell, adminOnly: true },
    // Home and Away: the weekly schedule, the mode values and the filters that check the mode.
    { id: 'modes', label: 'Modes', icon: House, adminOnly: true },
    { id: 'users', label: 'Users & Access', icon: UsersRound, adminOnly: true },
    // What programs use Bullseye with, beside the people who sign in.
    { id: 'api', label: 'API', icon: KeyRound, adminOnly: true },
    { id: 'network', label: 'Network', icon: Network, adminOnly: true },
    // A platform concept's one home: the box's modules, their switches and data.
    { id: 'modules', label: 'Modules', icon: Puzzle, adminOnly: true },
    { id: 'system', label: 'System', icon: MonitorCog, adminOnly: true },
  ],
];

export const SECTIONS: readonly Section[] = GROUPS.flat();

/** The groups a user sees: an administrator all of them, anyone else the sections open to all. */
export function groupsFor(isAdmin: boolean): readonly (readonly Section[])[] {
  return GROUPS.map((group) => group.filter((section) => isAdmin || !section.adminOnly)).filter(
    (group) => group.length > 0,
  );
}

/** Whether the section a settings address (`#/settings/users/...`) names is for administrators only. */
export function isAdminOnlyHref(href: string): boolean {
  const id = href.replace(/^#\/settings\/?/, '').split(/[/?]/)[0];
  return SECTIONS.some((section) => section.id === id && section.adminOnly);
}
