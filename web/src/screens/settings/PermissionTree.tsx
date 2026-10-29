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
    'talk',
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
      { id: 'talk', label: 'Talk through the camera' },
    ],
  },
];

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
