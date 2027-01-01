import { Video } from 'lucide-react';
import { useState } from 'react';
import {
  ALL_CAMERAS,
  cameraItemId,
  camerasMatching,
  camerasShown,
  cameraTreeChange,
  cameraTreeChecked,
} from '../components/cameraTree';
import { CheckboxTree, type CheckboxTreeItem } from '../components/CheckboxTree';
import { EmptyState } from '../components/EmptyState';
import { SearchField } from '../components/SearchField';
import { Select } from '../components/Select';
import { Truncate } from '../components/Truncate';
import type { Zone } from '../api/types';
import { navigate } from '../navigation';
import type { Places } from './places';
import styles from './filters.module.css';

export interface SheetCamera {
  id: string;
  name: string;
}

/** The Cameras card's (i): what picking means. */
export const CAMERAS_TIP =
  'Pick cameras. For each, the whole picture or only some zones. An event on any picked camera counts. Example: Fence on its whole picture, and Dune only in its Dune zone. Nothing picked: every camera counts.';

export interface CameraPlacesProps {
  cameras: readonly SheetCamera[];
  /** Each camera's zones, by camera id. */
  zones: ReadonlyMap<string, readonly Zone[]>;
  value: Places;
  onChange: (places: Places) => void;
  /** An administrator gets "Draw zones…" on a camera with none. */
  admin: boolean;
  /** "Draw zones…" chosen: the page goes to the camera (the editor asks first when it holds a draft). */
  onDrawZones?: (cameraId: string) => void;
}

const WHOLE = 'whole';
const SOME = 'some';
const DRAW = 'draw';
const zoneValue = (id: string) => `zone:${id}`;

/** The camera's page, where its zones are drawn. */
export function drawZonesOn(cameraId: string) {
  navigate(`/devices/${encodeURIComponent(cameraId)}`, { force: true });
}

/**
 * Where an event must be: the cameras in one `CheckboxTree`
 * under "All cameras", each ticked camera with a quiet `Select` at its row's end: Whole picture,
 * one of its zones, or several ("Some zones…", its zones then ticked under the row, any of them);
 * an administrator's "Draw zones…" on a camera with none. Across cameras it is OR (`places.ts`).
 */
export function CameraPlaces({
  cameras,
  zones,
  value,
  onChange,
  admin,
  onDrawZones = drawZonesOn,
}: CameraPlacesProps) {
  const [search, setSearch] = useState('');
  // A camera put on "Some zones…" with fewer than two ticked yet keeps its zone list open.
  const [some, setSome] = useState<ReadonlySet<string>>(new Set());
  const picked = [
    ...value.whole,
    ...Object.keys(value.zoned).filter((id) => !value.whole.includes(id)),
  ];
  const isPicked = (id: string) => picked.includes(id);
  const without = (id: string, from: Places = value): Places => {
    const zoned = Object.fromEntries(
      Object.entries(from.zoned).filter(([camera]) => camera !== id),
    );
    return { ...from, whole: from.whole.filter((one) => one !== id), zoned };
  };

  const matching = camerasMatching(cameras, search);
  const shown = camerasShown(cameras, search, picked);
  const shownIds = shown.map((camera) => camera.id);
  const checked = cameraTreeChecked(shownIds, picked);
  const isSome = (camera: SheetCamera) => {
    const zoned = value.zoned[camera.id];
    return zoned !== undefined && (zoned.length !== 1 || some.has(camera.id));
  };

  const choiceOf = (camera: SheetCamera) => {
    const own = zones.get(camera.id) ?? [];
    const zoned = value.zoned[camera.id];
    if (own.length === 0 && !admin)
      return <span className={styles.filtersPlaceWhere}>Whole picture</span>;
    const several = zoned !== undefined && zoned.length > 1;
    const options = [
      { value: WHOLE, label: 'Whole picture' },
      ...own.map((zone) => ({ value: zoneValue(zone.id), label: zone.name })),
      ...(own.length > 1
        ? [{ value: SOME, label: several ? `${String(zoned.length)} zones` : 'Some zones…' }]
        : []),
      ...(own.length === 0 ? [{ value: DRAW, label: 'Draw zones…' }] : []),
    ];
    const current =
      zoned === undefined
        ? WHOLE
        : isSome(camera)
          ? own.length > 1
            ? SOME
            : WHOLE
          : zoneValue(zoned[0] ?? '');
    return (
      <Select
        label={`${camera.name}: where`}
        hideLabel
        variant="quiet"
        options={options}
        value={current}
        invalid={zoned !== undefined && zoned.length === 0}
        onChange={(event) => {
          const next = event.target.value;
          if (next === DRAW) {
            onDrawZones(camera.id);
            return;
          }
          const rest = without(camera.id);
          const others = new Set(some);
          others.delete(camera.id);
          if (next === WHOLE) {
            setSome(others);
            onChange({ ...rest, whole: [...rest.whole, camera.id] });
          } else if (next === SOME) {
            setSome(new Set([...others, camera.id]));
            onChange({ ...rest, zoned: { ...rest.zoned, [camera.id]: zoned ?? [] } });
          } else {
            setSome(others);
            onChange({
              ...rest,
              zoned: { ...rest.zoned, [camera.id]: [next.slice('zone:'.length)] },
            });
          }
        }}
      />
    );
  };

  const zoneChoice = (camera: SheetCamera) => {
    const own = zones.get(camera.id) ?? [];
    const zoned = value.zoned[camera.id] ?? [];
    return (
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
        const hasZones = (zones.get(camera.id) ?? []).length > 1;
        return {
          id: cameraItemId(camera.id),
          label: <Truncate>{camera.name}</Truncate>,
          title: camera.name,
          trailing: on ? choiceOf(camera) : undefined,
          below: on && hasZones && isSome(camera) ? zoneChoice(camera) : undefined,
        };
      }),
    },
  ];

  return (
    <div className={styles.filtersPlaces}>
      {cameras.length > 0 && (
        <SearchField
          label="Search cameras"
          placeholder="Search cameras"
          value={search}
          onChange={(event) => {
            setSearch(event.target.value);
          }}
        />
      )}
      {shown.length === 0 && (
        <EmptyState compact icon={Video}>
          No cameras
        </EmptyState>
      )}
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
            onChange(places);
          }}
        />
      )}
    </div>
  );
}
