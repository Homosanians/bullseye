import { useId, useState } from 'react';
import type { CameraScopeModel } from '../../api/types';
import { Chip } from '../../components/Chip';
import { InfoTip } from '../../components/InfoTip';
import { Select } from '../../components/Select';
import { SegmentedControl } from '../../components/SegmentedControl';
import styles from './users.module.css';

type Mode = 'all' | 'except' | 'only';

const MODES = [
  { value: 'all', label: 'All' },
  { value: 'except', label: 'All except' },
  { value: 'only', label: 'Only' },
] as const;

/** Which of the three a scope shows as: "all" is the scope that leaves nothing out. */
export function modeOf(scope: CameraScopeModel): Mode {
  if (scope.kind === 'noneExcept') return 'only';
  return scope.cameras.length === 0 ? 'all' : 'except';
}

/** "All", "All but 2", "3 cameras", "No cameras": a scope in a table cell. */
export function scopeWords(scope: CameraScopeModel): string {
  const count = scope.cameras.length;
  if (scope.kind === 'allExcept') return count === 0 ? 'All' : `All but ${count.toString()}`;
  if (count === 0) return 'No cameras';
  return count === 1 ? '1 camera' : `${count.toString()} cameras`;
}

export interface ScopeFieldProps {
  /** Names the field: "Cameras they may watch". */
  label: string;
  value: CameraScopeModel;
  onChange: (scope: CameraScopeModel) => void;
  /** Every camera the box holds, by id and name. */
  cameras: ReadonlyMap<string, string>;
  /** What the field is for, behind an (i) after its label. */
  info?: string;
  /** A note under the field, such as what an empty "Only" means. */
  emptyOnlyNote?: string;
}

/**
 * Which cameras a person may watch or change: all of them, all but some, or only some. The
 * chosen cameras are chips with a remove button, and a list adds another. "All except" with no
 * camera chosen is the same as "All", so the choice is kept here until a camera is picked.
 */
export function ScopeField({
  label,
  value,
  onChange,
  cameras,
  emptyOnlyNote,
  info,
}: ScopeFieldProps) {
  const id = useId();
  const [mode, setMode] = useState<Mode>(() => modeOf(value));
  const chosen = value.cameras;
  const left = [...cameras]
    .filter(([cameraId]) => !chosen.includes(cameraId))
    .map(([cameraId, name]) => ({ value: cameraId, label: name }));

  function choose(next: Mode) {
    setMode(next);
    if (next === 'all') onChange({ kind: 'allExcept', cameras: [] });
    // Keep the list when the kind stays the same, start empty when it turns.
    else if (next === 'except') {
      onChange({ kind: 'allExcept', cameras: value.kind === 'allExcept' ? chosen : [] });
    } else onChange({ kind: 'noneExcept', cameras: value.kind === 'noneExcept' ? chosen : [] });
  }

  return (
    <div role="group" aria-labelledby={`${id}-label`} className={styles.scope}>
      <span className={styles.fieldLabelLine}>
        <span id={`${id}-label`} className={styles.fieldLabel}>
          {label}
        </span>
        {info !== undefined && <InfoTip about={label}>{info}</InfoTip>}
      </span>
      <SegmentedControl
        label={`${label}: which cameras`}
        options={MODES}
        value={mode}
        fill
        className={styles.touchSeg}
        onChange={choose}
      />
      {mode !== 'all' && (
        <>
          {chosen.length > 0 && (
            <ul className={styles.chips} aria-label={mode === 'only' ? 'Only these' : 'Not these'}>
              {chosen.map((cameraId) => {
                const name = cameras.get(cameraId) ?? 'A camera that is gone';
                return (
                  <li key={cameraId}>
                    <Chip
                      label={name}
                      onRemove={() => {
                        onChange({
                          kind: value.kind,
                          cameras: chosen.filter((c) => c !== cameraId),
                        });
                      }}
                    />
                  </li>
                );
              })}
            </ul>
          )}
          {left.length > 0 && (
            <Select
              label={
                mode === 'only' ? `Add a camera to ${label}` : `Leave a camera out of ${label}`
              }
              hideLabel
              // Always shows its prompt: choosing adds the camera, and the list starts again.
              value=""
              options={[
                {
                  value: '',
                  label: mode === 'only' ? 'Add a camera' : 'Leave one out',
                  disabled: true,
                },
                ...left,
              ]}
              onChange={(event) => {
                const picked = event.target.value;
                if (picked !== '') onChange({ kind: value.kind, cameras: [...chosen, picked] });
              }}
            />
          )}
          {mode === 'only' && chosen.length === 0 && emptyOnlyNote && (
            <p className={styles.hint}>{emptyOnlyNote}</p>
          )}
        </>
      )}
    </div>
  );
}
