import { CheckboxTree, type CheckboxTreeItem } from '../../components/CheckboxTree';
import type { AccessLevel, Permission } from '../../api/types';
import styles from './users.module.css';

export const LEVEL_LABEL: Readonly<Record<AccessLevel, string>> = {
  full: 'Full',
  viewOnly: 'View only',
  liveOnly: 'Live only',
  custom: 'Custom',
};

/** What each preset holds (decision Q17: View only may download). `custom` holds what is chosen. */
export const PRESETS: Readonly<Record<Exclude<AccessLevel, 'custom'>, readonly Permission[]>> = {
  full: [
    'live',
    'playback',
    'playbackDownload',
    'deleteFootage',
    'editDeviceSettings',
    'removeDevice',
  ],
  viewOnly: ['live', 'playback', 'playbackDownload'],
  liveOnly: ['live'],
};

/** What each level means, in a sentence, for the panel. */
export const LEVEL_HELP: Readonly<Record<AccessLevel, string>> = {
  full: 'Everything, including users and settings. An administrator.',
  viewOnly: 'Watch live and recorded video, and download it. Changes nothing.',
  liveOnly: 'Watch live video only. No recordings.',
  custom: 'Choose what this person may do.',
};

const NOTE_DELETE = 'Used when deleting footage arrives in a later version.';

const ITEMS: readonly CheckboxTreeItem[] = [
  {
    id: 'live',
    label: 'Live',
    children: [
      {
        id: 'playback',
        label: 'Playback',
        children: [
          { id: 'playbackDownload', label: 'Playback download' },
          {
            id: 'deleteFootage',
            label: 'Delete footage',
            after: <span className={styles.treeNote}>{NOTE_DELETE}</span>,
          },
        ],
      },
      {
        id: 'editDeviceSettings',
        label: 'Edit device settings',
        children: [{ id: 'removeDevice', label: 'Remove device' }],
      },
    ],
  },
];

/** The set the nesting allows: every permission's parent is in it too. */
const NEEDS: Readonly<Partial<Record<Permission, Permission>>> = {
  playback: 'live',
  playbackDownload: 'playback',
  deleteFootage: 'playback',
  editDeviceSettings: 'live',
  removeDevice: 'editDeviceSettings',
};

/** Adds the parents a set is missing, so that it is closed. */
export function closed(permissions: readonly Permission[]): Permission[] {
  const set = new Set(permissions);
  for (const permission of permissions) {
    for (let parent = NEEDS[permission]; parent !== undefined; parent = NEEDS[parent]) {
      set.add(parent);
    }
  }
  return Array.from(set);
}

/** The level a set of permissions is, when it is exactly a preset; otherwise `custom`. */
export function levelOf(permissions: readonly Permission[]): AccessLevel {
  const held = new Set(permissions);
  for (const level of ['full', 'viewOnly', 'liveOnly'] as const) {
    const preset = PRESETS[level];
    if (preset.length === held.size && preset.every((permission) => held.has(permission))) {
      return level;
    }
  }
  return 'custom';
}

export interface PermissionTreeProps {
  value: readonly Permission[];
  onChange: (permissions: Permission[]) => void;
}

/**
 * The permissions as nested checkboxes. Ticking a box ticks the boxes above it; clearing one
 * clears those under it. So the set is always closed, and the server's refusal of a set that
 * breaks the nesting can come only from a form that is out of date.
 */
export function PermissionTree({ value, onChange }: PermissionTreeProps) {
  return (
    <CheckboxTree
      label="Permissions"
      items={ITEMS}
      tickParents
      checked={new Set<string>(value)}
      onChange={(next) => {
        onChange(Array.from(next) as Permission[]);
      }}
    />
  );
}
