import { ChevronDown } from 'lucide-react';
import { useId, useState } from 'react';
import {
  ALL_CAMERAS,
  cameraItemId,
  camerasMatching,
  camerasShown,
  cameraTreeChange,
  cameraTreeChecked,
} from '../components/cameraTree';
import { CheckboxTree, type CheckboxTreeItem } from '../components/CheckboxTree';
import { cx } from '../components/cx';
import { Icon } from '../components/Icon';
import { InfoTip } from '../components/InfoTip';
import { SearchField } from '../components/SearchField';
import { SegmentedControl } from '../components/SegmentedControl';
import { Truncate } from '../components/Truncate';
import type { Zone } from '../api/types';
import type { Places } from './places';
import styles from './filters.module.css';

export interface SheetCamera {
  id: string;
  name: string;
}

export const CAMERAS_HELP =
  'Pick cameras. For each, the whole picture or only some zones. An event on any picked camera counts.';
const CAMERAS_TIP =
  'Example: Fence on its whole picture, and Dune only in its Dune zone. A person anywhere on Fence counts, and on Dune only inside that zone. Nothing picked: every camera counts.';

export interface CameraPlacesProps {
  cameras: readonly SheetCamera[];
  /** Each camera's zones, by camera id. */
  zones: ReadonlyMap<string, readonly Zone[]>;
  value: Places;
  onChange: (places: Places) => void;
  /** An administrator gets "Draw zones" on a camera with none. */
  admin: boolean;
}

/** What a ticked camera's choice says: "Whole picture", "2 zones". */
function whereWords(zoned: readonly string[] | undefined): string {
  if (zoned === undefined) return 'Whole picture';
  if (zoned.length === 0) return 'No zone';
  return zoned.length === 1 ? '1 zone' : `${String(zoned.length)} zones`;
}

/**
 * Where an event must be: one Cameras section, each camera ticked with the
 * whole picture or only some of its zones ("any of"); across cameras it is OR (`places.ts`). The
 * cameras are the shared `CheckboxTree` under "All cameras" (one look for every
 * list of ticks); a ticked camera's choice is a small control at its row's end ("Whole picture ▾",
 * "2 zones ▾") that opens the zone choice under the row.
 */
export function CameraPlaces({ cameras, zones, value, onChange, admin }: CameraPlacesProps) {
  const [search, setSearch] = useState('');
  // The camera whose zone choice is open under its row; one at a time.
  const [open, setOpen] = useState<string | null>(null);
  const baseId = useId();
  const picked = [
    ...value.whole,
    ...Object.keys(value.zoned).filter((id) => !value.whole.includes(id)),
  ];
  const isPicked = (id: string) => picked.includes(id);
  const count = picked.length;
  const without = (id: string, from: Places = value): Places => {
    const zoned = Object.fromEntries(
      Object.entries(from.zoned).filter(([camera]) => camera !== id),
    );
    return { whole: from.whole.filter((one) => one !== id), zoned };
  };

  const matching = camerasMatching(cameras, search);
  const shown = camerasShown(cameras, search, picked);
  const shownIds = shown.map((camera) => camera.id);
  const checked = cameraTreeChecked(shownIds, picked);

  const choiceOf = (camera: SheetCamera) => {
    const own = zones.get(camera.id) ?? [];
    const zoned = value.zoned[camera.id];
    if (own.length === 0)
      return (
        <span className={styles.filtersPlaceNoZones}>
          <span className={styles.filtersPlaceWhere}>Whole picture</span>
          {admin && (
            <a
              className={styles.filtersQuietLink}
              href={`#/devices/${encodeURIComponent(camera.id)}`}
              aria-label={`Draw zones on ${camera.name}`}
            >
              Draw zones
            </a>
          )}
        </span>
      );
    const expanded = open === camera.id;
    const words = whereWords(zoned);
    return (
      <button
        type="button"
        className={cx(styles.filtersPlaceChoice, zoned?.length === 0 && styles.filtersPlaceWarn)}
        aria-label={`${camera.name}: ${words}`}
        aria-expanded={expanded}
        aria-controls={expanded ? `${baseId}-${camera.id}` : undefined}
        onClick={() => {
          setOpen(expanded ? null : camera.id);
        }}
      >
        {words}
        <Icon
          icon={ChevronDown}
          size="sm"
          className={cx(styles.filtersPlaceChevron, expanded && styles.filtersPlaceChevronOpen)}
        />
      </button>
    );
  };

  const zoneChoice = (camera: SheetCamera) => {
    const own = zones.get(camera.id) ?? [];
    const zoned = value.zoned[camera.id];
    return (
      <div id={`${baseId}-${camera.id}`} className={styles.filtersPlaceZones}>
        <SegmentedControl<'whole' | 'zones'>
          label={`${camera.name}: where`}
          options={[
            { value: 'whole', label: 'Whole picture' },
            { value: 'zones', label: 'In zones' },
          ]}
          value={zoned === undefined ? 'whole' : 'zones'}
          onChange={(next) => {
            const rest = without(camera.id);
            onChange(
              next === 'whole'
                ? { ...rest, whole: [...rest.whole, camera.id] }
                : { ...rest, zoned: { ...rest.zoned, [camera.id]: [] } },
            );
          }}
        />
        {zoned !== undefined && (
          <>
            <CheckboxTree
              label={`${camera.name}: zones, any of`}
              items={own.map((zone) => ({
                id: zone.id,
                label: <Truncate>{zone.name}</Truncate>,
                title: zone.name,
              }))}
              checked={new Set(zoned)}
              onChange={(next) => {
                onChange({
                  ...value,
                  zoned: {
                    ...value.zoned,
                    [camera.id]: own.map((zone) => zone.id).filter((id) => next.has(id)),
                  },
                });
              }}
            />
            {zoned.length === 0 && (
              <p className={styles.filtersNote}>Pick a zone, or this camera counts nowhere.</p>
            )}
          </>
        )}
      </div>
    );
  };

  const words = search.trim() === '' ? 'All cameras' : 'All matching cameras';
  const items: CheckboxTreeItem[] = [
    {
      id: ALL_CAMERAS,
      label: <Truncate>{words}</Truncate>,
      title: words,
      fold: 'open',
      children: shown.map((camera) => {
        const on = isPicked(camera.id);
        const hasZones = (zones.get(camera.id) ?? []).length > 0;
        return {
          id: cameraItemId(camera.id),
          label: <Truncate>{camera.name}</Truncate>,
          title: camera.name,
          trailing: on ? choiceOf(camera) : undefined,
          below: on && hasZones && open === camera.id ? zoneChoice(camera) : undefined,
        };
      }),
    },
  ];

  return (
    <section className={styles.filtersPlaces} aria-label="Cameras">
      <div className={styles.filtersSectionHead}>
        <h4 className={styles.filtersCardTitle}>
          Cameras
          <span className={styles.filtersCombine}>{count === 0 ? 'Any' : 'Any of these'}</span>
        </h4>
        <InfoTip about="Cameras">{CAMERAS_TIP}</InfoTip>
      </div>
      <p className={styles.filtersNote}>{CAMERAS_HELP}</p>
      <SearchField
        label="Search cameras"
        placeholder="Search cameras"
        value={search}
        onChange={(event) => {
          setSearch(event.target.value);
        }}
      />
      {shown.length === 0 && <p className={styles.filtersNote}>No cameras</p>}
      {shown.length > 0 && (
        <CheckboxTree
          label="Cameras"
          items={items}
          checked={checked}
          tickParents
          mixedTicksAll
          onChange={(next) => {
            const chosen = cameraTreeChange(
              shownIds,
              matching.map((camera) => camera.id),
              picked,
              checked,
              next,
            );
            // A camera that went: out of both lists. One that came: on its whole picture. The rest,
            // and every camera not in my list, stay as they were.
            let places: Places = value;
            for (const id of picked) if (!chosen.includes(id)) places = without(id, places);
            const added = chosen.filter((id) => !picked.includes(id));
            places = { ...places, whole: [...places.whole, ...added] };
            if (open !== null && !chosen.includes(open)) setOpen(null);
            onChange(places);
          }}
        />
      )}
    </section>
  );
}
