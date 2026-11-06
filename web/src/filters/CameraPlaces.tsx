import { Button } from '../components/Button';
import { Checkbox } from '../components/Checkbox';
import { InfoTip } from '../components/InfoTip';
import { SegmentedControl } from '../components/SegmentedControl';
import type { Zone } from '../api/types';
import type { SheetCamera } from '../feed/FilterSheet';
import type { Places } from './places';
import styles from './filters.module.css';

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
  disabled?: boolean;
}

/**
 * Where an event must be: one Cameras section, each camera ticked with the
 * whole picture or only some of its zones ("any of"); across cameras it is OR (`places.ts`).
 */
export function CameraPlaces({
  cameras,
  zones,
  value,
  onChange,
  admin,
  disabled,
}: CameraPlacesProps) {
  const picked = (id: string) => value.whole.includes(id) || id in value.zoned;
  const count = new Set([...value.whole, ...Object.keys(value.zoned)]).size;
  const without = (id: string): Places => {
    const zoned = Object.fromEntries(
      Object.entries(value.zoned).filter(([camera]) => camera !== id),
    );
    return { whole: value.whole.filter((one) => one !== id), zoned };
  };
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
      <div className={styles.filtersRow}>
        <Button
          variant="link"
          disabled={disabled}
          onClick={() => {
            onChange({ whole: cameras.map((camera) => camera.id), zoned: {} });
          }}
        >
          All
        </Button>
        <Button
          variant="link"
          disabled={disabled}
          onClick={() => {
            onChange({ whole: [], zoned: {} });
          }}
        >
          None
        </Button>
      </div>
      <ul className={styles.filtersPlaceList}>
        {cameras.map((camera) => {
          const own = zones.get(camera.id) ?? [];
          const zoned = value.zoned[camera.id];
          return (
            <li key={camera.id} className={styles.filtersPlace}>
              <Checkbox
                label={camera.name}
                checked={picked(camera.id)}
                disabled={disabled}
                onChange={() => {
                  onChange(
                    picked(camera.id)
                      ? without(camera.id)
                      : { ...value, whole: [...value.whole, camera.id] },
                  );
                }}
              />
              {picked(camera.id) && own.length > 0 && (
                <div className={styles.filtersPlaceZones}>
                  <SegmentedControl<'whole' | 'zones'>
                    label={`${camera.name}: where`}
                    fill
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
                    <div role="group" aria-label={`${camera.name}: zones, any of`}>
                      {own.map((zone) => (
                        <Checkbox
                          key={zone.id}
                          label={zone.name}
                          checked={zoned.includes(zone.id)}
                          disabled={disabled}
                          onChange={() => {
                            onChange({
                              ...value,
                              zoned: {
                                ...value.zoned,
                                [camera.id]: zoned.includes(zone.id)
                                  ? zoned.filter((one) => one !== zone.id)
                                  : [...zoned, zone.id],
                              },
                            });
                          }}
                        />
                      ))}
                      {zoned.length === 0 && (
                        <p className={styles.filtersNote}>
                          Pick a zone, or this camera counts nowhere.
                        </p>
                      )}
                    </div>
                  )}
                </div>
              )}
              {picked(camera.id) && own.length === 0 && (
                <p className={styles.filtersPlaceZones}>
                  <span className={styles.filtersNote}>Whole picture</span>
                  {admin && (
                    <a
                      className={styles.filtersQuietLink}
                      href={`#/devices/${encodeURIComponent(camera.id)}`}
                    >
                      Draw zones
                    </a>
                  )}
                </p>
              )}
            </li>
          );
        })}
      </ul>
    </section>
  );
}
