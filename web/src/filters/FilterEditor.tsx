import { Fragment, useEffect, useMemo, useState, type SubmitEvent } from 'react';
import { useApi } from '../api/context';
import { usePermissions } from '../api/permissions';
import {
  FILTER_NAME_MAX,
  RULE_STAYS_MAX_SECONDS,
  type FilterCondition,
  type FilterConditions,
  type FilterVisibility,
  type SavedFilter,
  type Zone,
} from '../api/types';
import { Button } from '../components/Button';
import { Checkbox } from '../components/Checkbox';
import { DurationField } from '../components/DurationField';
import { InfoTip } from '../components/InfoTip';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { Modal, ModalActions } from '../components/Modal';
import { NumberField } from '../components/NumberField';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import { Switch } from '../components/Switch';
import { TextInput } from '../components/TextInput';
import { ALL_WEEK, WeekScheduleField } from '../components/WeekScheduleField';
import { FilterFields, type SheetCamera } from '../feed/FilterSheet';
import type { EventSearchState } from '../screens/search/searchAddress';
import {
  COUNTED_FROM_CREATION,
  FACT_KINDS,
  KIND_WORDS,
  NO_CONDITIONS,
  errorsByPlace,
  hiddenWords,
  isFact,
  keptAsIs,
  leastScoreOf,
  newFact,
  picksOf,
  sameConditions,
  timeOf,
  withLeastScore,
  withPicks,
  withSearch,
  withTime,
  type ErrorPlace,
  type FactCondition,
  type FactKind,
} from './filterDraft';
import { CameraPlaces } from './CameraPlaces';
import {
  conditionWords,
  filterSummary,
  impliedCameraNotes,
  sameObjectHint,
} from './conditionWords';
import { convertZones, placesOf, withPlaces, type Places } from './places';
import { FilterRules } from './FilterRules';
import { NotifyMe } from './NotifyMe';
import {
  SWITCH_OVER_DETAIL,
  SWITCH_OVER_WORDS,
  fieldErrorsOf,
  isFilterInUse,
  refusalWords,
} from './problems';
import { PreviewStrip } from './PreviewStrip';
import { useFilterPreview } from './useFilterPreview';
import styles from './filters.module.css';

/** The longest dwell a filter asks for: the old Stays rule's bound (`RULE_STAYS_MAX_SECONDS`). */
const DWELL_MAX_S = RULE_STAYS_MAX_SECONDS;

/** Between two parts of a filter: one thin divider with AND at its middle (every part must pass). */
function AndDivider() {
  return (
    <div role="separator" className={styles.filtersAnd}>
      <span>AND</span>
    </div>
  );
}

/** "+ New filter"'s draft: not on the box until Save. */
export const NEW_FILTER_ID = '';

export function newFilterDraft(me: { id: string } | null, now = new Date()): SavedFilter {
  return {
    id: NEW_FILTER_ID,
    name: 'New filter',
    visibility: 'private',
    builtIn: null,
    ownerUserId: me?.id ?? null,
    createdBy: me?.id ?? null,
    conditions: { version: 1, all: [] },
    revision: 0,
    created: now.toISOString(),
    updated: now.toISOString(),
    hiddenCameras: 0,
  };
}

/** Whether I may change a filter: never a built-in; a public one as an admin; a private one as its owner. */
export function mayWrite(
  filter: SavedFilter,
  me: { id: string } | null,
  isAdmin: boolean,
): boolean {
  if (filter.builtIn !== null) return false;
  return filter.visibility === 'public' ? isAdmin : filter.ownerUserId === me?.id;
}

export interface FilterEditorProps {
  filter: SavedFilter;
  /** The cameras I see, for the conditions' lists. */
  cameras: readonly SheetCamera[];
  /** The page's search over the filter: "Save as filter" keeps its cameras and kinds too. */
  search: Pick<EventSearchState, 'cameras' | 'sources' | 'types'>;
  /** Drawn in the middle column of a wide screen (its parts in two columns where they fit). */
  wide?: boolean;
  /** A filter was saved as new (Save as filter): the page shows it. */
  onSavedAs: (filter: SavedFilter) => void;
  /** The filter was saved or deleted: the list is read again. */
  onChanged: () => void;
  onDeleted: () => void;
}

/**
 * The filter editor (the events page plan, E-R3), under the selected filter in the
 * left column: its conditions, each kind with its own fields, the preview "would have matched N
 * times in the last 24 hours", Save, Save as filter and Delete; then Notify me and, for an
 * administrator on a public filter, its Rules. Edits not saved are a draft: the results follow the
 * filter as saved, and the preview follows the draft.
 */
export function FilterEditor({
  filter,
  cameras,
  search,
  onSavedAs,
  onChanged,
  onDeleted,
  wide = false,
}: FilterEditorProps) {
  const api = useApi();
  const { me, isAdmin } = usePermissions();
  const isNew = filter.id === NEW_FILTER_ID;
  const writable = isNew || mayWrite(filter, me, isAdmin);
  const saved = filter.conditions ?? NO_CONDITIONS;
  // What is saved: a new revision, name or visibility read back puts the editor on it again.
  const savedKey = `${filter.id}|${String(filter.revision)}|${filter.name}|${filter.visibility}`;
  const [held, setHeld] = useState({
    key: savedKey,
    conditions: saved,
    name: filter.name,
    visibility: filter.visibility,
  });
  if (held.key !== savedKey)
    setHeld({ key: savedKey, conditions: saved, name: filter.name, visibility: filter.visibility });
  const current = held.key === savedKey ? held : null;
  const draft = current?.conditions ?? saved;
  const name = current?.name ?? filter.name;
  const visibility = current?.visibility ?? filter.visibility;
  const setVisibility = (next: FilterVisibility) => {
    setHeld({ key: savedKey, conditions: draft, name, visibility: next });
  };
  const [errors, setErrors] = useState<Map<ErrorPlace, string>>(new Map());
  const [refusal, setRefusal] = useState<string | null>(null);
  const [inUse, setInUse] = useState(false);
  const [busy, setBusy] = useState(false);
  const [savingAs, setSavingAs] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const [adding, setAdding] = useState('');
  const { names: zoneNames, byId: zonesById, byCamera: zonesByCamera } = useZones(cameras);
  // The Cameras section's own state while it is what wrote the conditions: a camera switched to
  // "Only in zones" with none picked yet is not stored, and must not fold back (`places.ts`).
  const [placesHeld, setPlacesHeld] = useState<{ base: string; places: Places } | null>(null);
  const cameraNameOf = (id: string) => cameras.find((camera) => camera.id === id)?.name ?? id;
  // A zone by its name and its camera's: never its id (E2 review).
  const zoneNameOf = (id: string) => {
    const zone = zonesById.get(id);
    return zone === undefined ? 'a zone' : `${zone.name} on ${cameraNameOf(zone.cameraId)}`;
  };

  const changed = !sameConditions(draft, saved);
  // Conditions of another version or kind (the server reads them as null): shown as such, never edited.
  const unreadable = filter.conditions === null;
  // A filter cut to the cameras I may see: a copy would lose the rest and widen to "any camera".
  const cut =
    filter.hiddenCameras > 0 || (filter.conditions?.all ?? []).some((one) => (one.hidden ?? 0) > 0);
  const renamed = name !== filter.name || visibility !== filter.visibility;
  const preview = useFilterPreview(filter.id, changed || isNew ? draft : null, true);
  const all = draft.all;
  const set = (next: FilterCondition[]) => {
    setHeld({ key: savedKey, conditions: { ...draft, all: next }, name, visibility });
  };
  const picks = useMemo(() => picksOf(all), [all]);
  const objectsOnly = all.some((condition) => condition.kind === 'label');
  const leastScore = leastScoreOf(all);
  const time = timeOf(all);
  const kept = keptAsIs(all);
  const read = placesOf(all);
  const places =
    placesHeld !== null && placesHeld.base === JSON.stringify(all)
      ? placesHeld.places
      : read.places;
  const legacyZone = all.findIndex((condition) => condition.kind === 'zone');
  const converted = legacyZone < 0 ? null : convertZones(all, zonesById);

  const failed = (failure: unknown) => {
    const fields = fieldErrorsOf(failure);
    if (fields.length > 0) {
      setErrors(errorsByPlace(fields));
      return;
    }
    if (isFilterInUse(failure)) setInUse(true);
    else setRefusal(refusalWords(failure));
  };

  const save = () => {
    setBusy(true);
    setErrors(new Map());
    setRefusal(null);
    setInUse(false);
    if (isNew) {
      api.createFilter({ name: name.trim(), visibility, conditions: draft }).then(
        (made) => {
          setBusy(false);
          onSavedAs(made);
        },
        (failure: unknown) => {
          setBusy(false);
          failed(failure);
        },
      );
      return;
    }
    api
      .updateFilter(filter.id, {
        name,
        ...(visibility !== filter.visibility ? { visibility } : {}),
        // Left out unless changed: the server keeps the stored ones (E2 review), so a rename never
        // rewrites conditions this release cannot read, nor ones cut to what I may see.
        ...(changed && !unreadable ? { conditions: draft } : {}),
      })
      .then(
        () => {
          setBusy(false);
          onChanged();
        },
        (failure: unknown) => {
          setBusy(false);
          failed(failure);
        },
      );
  };

  const remove = () => {
    setDeleting(false);
    setBusy(true);
    api.deleteFilter(filter.id).then(
      () => {
        setBusy(false);
        onDeleted();
      },
      (failure: unknown) => {
        setBusy(false);
        failed(failure);
      },
    );
  };

  const factCard = (condition: FactCondition, index: number) => {
    const put = (next: FactCondition) => {
      set(all.map((one, at) => (at === index ? next : one)));
    };
    const zonesOf = (one: { zones: { name?: string; id?: string }[] }) =>
      new Set(one.zones.map((zone) => zone.name ?? zone.id ?? ''));
    const zonePicker = (one: Extract<FactCondition, { zones: unknown }>) => (
      <div
        className={styles.filtersChecks}
        role="group"
        aria-label={`${KIND_WORDS[one.kind]}: zones`}
      >
        {zoneNames.length === 0 && <p className={styles.filtersNote}>No zones are drawn yet.</p>}
        {zoneNames.map((zone) => {
          const chosen = zonesOf(one);
          return (
            <Checkbox
              key={zone}
              label={zone}
              checked={chosen.has(zone)}
              disabled={!writable}
              onChange={() => {
                const zones = chosen.has(zone)
                  ? one.zones.filter((pick) => (pick.name ?? pick.id) !== zone)
                  : [...one.zones, { name: zone }];
                put({ ...one, zones });
              }}
            />
          );
        })}
      </div>
    );
    return (
      <div
        key={index}
        className={styles.filtersCard}
        role="group"
        aria-label={KIND_WORDS[condition.kind]}
      >
        <div className={styles.filtersSectionHead}>
          <h4 className={styles.filtersCardTitle}>{KIND_WORDS[condition.kind]}</h4>
          {writable && (
            <Button
              variant="link"
              onClick={() => {
                set(all.filter((_, at) => at !== index));
              }}
            >
              Remove
            </Button>
          )}
        </div>
        <p className={styles.filtersNote}>{COUNTED_FROM_CREATION}</p>
        {condition.kind === 'dwell' && (
          <>
            {zonePicker(condition)}
            <DurationField
              label="Stays at least"
              min={1}
              max={DWELL_MAX_S}
              disabled={!writable}
              seconds={condition.seconds}
              onChange={(seconds) => {
                put({ ...condition, seconds: seconds ?? 0 });
              }}
            />
          </>
        )}
        {condition.kind === 'moving' && zonePicker(condition)}
        {condition.kind === 'first_step' && (
          <InfoTip about="First confirmed step" align="start">
            The first step a track is confirmed on, in any zone.
          </InfoTip>
        )}
        {condition.kind === 'count' && (
          <>
            {zonePicker(condition)}
            <NumberField
              label="At least"
              unit="in the zone"
              min={1}
              step={1}
              disabled={!writable}
              value={String(condition.atLeast)}
              onChange={(text) => {
                put({ ...condition, atLeast: Number(text) || 0 });
              }}
            />
          </>
        )}
        {condition.kind === 'line' && (
          <>
            <TextInput
              label="Lines, by name"
              disabled={!writable}
              value={condition.include.join(', ')}
              onChange={(event) => {
                put({
                  ...condition,
                  include: event.target.value
                    .split(',')
                    .map((one) => one.trim())
                    .filter((one) => one !== ''),
                });
              }}
            />
            <Select
              label="Direction"
              options={[
                { value: '', label: 'Either way' },
                { value: 'a_to_b', label: 'A to B' },
                { value: 'b_to_a', label: 'B to A' },
              ]}
              value={condition.direction ?? ''}
              onChange={(event) => {
                const next = { ...condition };
                if (event.target.value === '') delete next.direction;
                else next.direction = event.target.value as 'a_to_b' | 'b_to_a';
                put(next);
              }}
            />
            <InfoTip about="Direction" align="start">
              A crossing whose direction the camera does not say matches no direction.
            </InfoTip>
          </>
        )}
        {errors.get(index) !== undefined && (
          <p role="alert" className={styles.filtersError}>
            {errors.get(index)}
          </p>
        )}
      </div>
    );
  };

  return (
    <div
      className={styles.filtersEditor}
      aria-label={`${filter.name}: conditions`}
      role="region"
      data-wide={wide || undefined}
    >
      <div className={styles.filtersEditorHead}>
        {/* F5b: how the filter came to be, when it says something ("Rule limit removed: …"). */}
        {filter.note !== undefined && filter.note !== null && filter.note !== '' && (
          <p className={styles.filtersNote}>{filter.note}</p>
        )}
        {writable && (
          <div className={styles.filtersField}>
            <TextInput
              label="Name"
              value={name}
              maxLength={FILTER_NAME_MAX}
              error={errors.get('name')}
              onChange={(event) => {
                setHeld({ key: savedKey, conditions: draft, name: event.target.value, visibility });
              }}
            />
          </div>
        )}
        {writable && isAdmin && (
          <div className={styles.filtersField}>
            <SegmentedControl<FilterVisibility>
              label="Who sees it"
              fill
              options={[
                { value: 'private', label: 'Only me' },
                { value: 'public', label: 'Everyone' },
              ]}
              value={visibility}
              onChange={(next) => {
                // A public filter stays public: others may have placed it, subscribed or ruled on it.
                if (filter.visibility === 'public' && next === 'private') return;
                setVisibility(next);
              }}
            />
            {filter.visibility === 'public' && (
              <p className={styles.filtersNote}>A public filter stays public.</p>
            )}
            {errors.get('visibility') !== undefined && (
              <p role="alert" className={styles.filtersError}>
                {errors.get('visibility')}
              </p>
            )}
          </div>
        )}
        {filter.builtIn !== null && (
          <p className={styles.filtersNote}>
            A built-in list: it cannot be changed or deleted. Change the conditions and save them as
            a filter of your own.
          </p>
        )}
      </div>
      <div className={styles.filtersEditorMain}>
        <h3 className={styles.filtersSectionTitle}>Conditions</h3>
        {unreadable ? (
          <p className={styles.filtersNote}>
            This filter uses conditions this screen can&apos;t edit.
          </p>
        ) : (
          <>
            <p className={styles.filtersNote}>
              Every part must pass; inside a part, any of its ticks.
            </p>
            <div className={styles.filtersFields}>
              <CameraPlaces
                cameras={cameras}
                zones={zonesByCamera}
                value={places}
                admin={isAdmin}
                onChange={(next) => {
                  const written = withPlaces(all, next);
                  setPlacesHeld({ base: JSON.stringify(written), places: next });
                  set(written);
                }}
              />
              {legacyZone >= 0 && (
                <div className={styles.filtersCard} role="group" aria-label="Zones, as a condition">
                  <p className={styles.filtersNote}>
                    {conditionWords(all[legacyZone] as FilterCondition, cameraNameOf, zoneNameOf)}.
                    Edited elsewhere, shown as a condition: kept as it is.
                    {converted === null
                      ? ' Zones named across cameras, or left out, cannot be picked per camera here.'
                      : ''}
                  </p>
                  {converted !== null && writable && (
                    <Button
                      variant="link"
                      onClick={() => {
                        set(converted);
                      }}
                    >
                      Pick these zones per camera
                    </Button>
                  )}
                </div>
              )}
              <FilterFields
                for="rule"
                places={false}
                between={<AndDivider />}
                filter={picks}
                onChange={(next) => {
                  set(withPicks(all, next, objectsOnly, ['label', 'source', 'kind']));
                }}
                cameras={cameras}
              />
            </div>
            {all.map((condition, index) => {
              const words = hiddenWords(condition);
              return words === null ? null : (
                <p key={`hidden-${String(index)}`} className={styles.filtersNote}>
                  {KIND_WORDS[condition.kind]}: {words}. They are kept.
                </p>
              );
            })}
            <AndDivider />
            <div className={styles.filtersField}>
              <Checkbox
                label="Only events with a detected object"
                checked={objectsOnly}
                onChange={() => {
                  set(
                    objectsOnly
                      ? all.filter((condition) => condition.kind !== 'label')
                      : withLeastScore(all, null),
                  );
                }}
              />
              {objectsOnly && (
                <>
                  <SegmentedControl<'inherit' | 'own'>
                    label="Least confidence"
                    options={[
                      { value: 'inherit', label: "Camera's default" },
                      { value: 'own', label: 'Custom' },
                    ]}
                    value={leastScore === null ? 'inherit' : 'own'}
                    onChange={(next) => {
                      set(withLeastScore(all, next === 'inherit' ? null : 60));
                    }}
                  />
                  {leastScore !== null && (
                    <NumberField
                      label="Least confidence, custom"
                      unit="%"
                      min={1}
                      max={100}
                      step={1}
                      value={String(leastScore)}
                      onChange={(text) => {
                        const percent = Number(text);
                        if (Number.isFinite(percent)) set(withLeastScore(all, percent));
                      }}
                    />
                  )}
                  <InfoTip about="Least confidence" align="start">
                    A filter can only raise the camera&apos;s least score, never lower it.
                  </InfoTip>
                </>
              )}
            </div>
            <AndDivider />
            <div className={styles.filtersField}>
              <Switch
                label="Schedule"
                checked={time !== null}
                onChange={(on) => {
                  set(withTime(all, on ? [...ALL_WEEK] : null));
                }}
              />
              {time !== null && (
                <WeekScheduleField
                  value={time}
                  onChange={(days) => {
                    set(withTime(all, days));
                  }}
                />
              )}
            </div>
            {all.map((condition, index) =>
              isFact(condition) ? (
                <Fragment key={`fact-${String(index)}`}>
                  <AndDivider />
                  {factCard(condition, index)}
                </Fragment>
              ) : null,
            )}
            {kept.length > 0 && (
              <div className={styles.filtersCard} role="group" aria-label="Kept as it is">
                <div className={styles.filtersSectionHead}>
                  <h4 className={styles.filtersCardTitle}>Kept as it is</h4>
                  <InfoTip about="Kept as it is">
                    Shown here only; saved with the filter unchanged.
                  </InfoTip>
                </div>
                <ul className={styles.filtersKept}>
                  {kept.map((index) => (
                    <li key={index}>{KIND_WORDS[(all[index] as FilterCondition).kind]}</li>
                  ))}
                </ul>
              </div>
            )}
            <Select
              label="Add condition"
              options={[
                { value: '', label: 'Add a condition…' },
                ...FACT_KINDS.map((kind) => ({ value: kind, label: KIND_WORDS[kind] })),
              ]}
              value={adding}
              onChange={(event) => {
                const kind = event.target.value as FactKind | '';
                setAdding('');
                if (kind !== '') set([...all, newFact(kind)]);
              }}
            />
            {errors.get('conditions') !== undefined && (
              <p role="alert" className={styles.filtersError}>
                {errors.get('conditions')}
              </p>
            )}

            <p className={styles.filtersSummary} aria-label="In short">
              {filterSummary(all, {
                camera: cameraNameOf,
                zone: (id) => zonesById.get(id)?.name ?? 'a zone',
              })}
            </p>
            {sameObjectHint(all) !== null && (
              <p className={styles.filtersNote}>{sameObjectHint(all)}</p>
            )}
            {impliedCameraNotes(all, zonesById, cameraNameOf).map((note) => (
              <p key={note} className={styles.filtersNote}>
                {note}
              </p>
            ))}
          </>
        )}
      </div>
      <div className={styles.filtersEditorSide}>
        {/* The preview: at the top of the side, held in view while the conditions scroll. */}
        <div className={styles.filtersPreviewHold}>
          <PreviewStrip state={preview} cameraName={cameraNameOf} />
        </div>
        {!isNew && <NotifyMe filter={filter} />}
        {!isNew && isAdmin && filter.visibility === 'public' && filter.builtIn === null && (
          <FilterRules filter={filter} />
        )}
      </div>
      <div className={styles.filtersEditorFoot}>
        {cut && (
          <p className={styles.filtersNote}>
            Save as can&apos;t copy the cameras you can&apos;t see: ask an administrator.
          </p>
        )}
        {changed && (
          <p className={styles.filtersDraft}>Not saved: the results show the filter as saved.</p>
        )}
        {inUse && (
          <p role="status" className={styles.filtersNote}>
            <strong>{SWITCH_OVER_WORDS}.</strong> {SWITCH_OVER_DETAIL}
          </p>
        )}
        {refusal !== null && (
          <p role="alert" className={styles.filtersError}>
            {refusal}
          </p>
        )}
        <div className={styles.filtersFooter} role="group" aria-label="Save">
          {writable && (
            <Button
              variant="primary"
              disabled={busy || (!isNew && !changed && !renamed)}
              onClick={save}
            >
              Save
            </Button>
          )}
          {writable && !isNew && !changed && !renamed && (
            <span className={styles.filtersNote}>No changes</span>
          )}
          {!isNew && (
            <Button
              disabled={busy || unreadable || cut}
              onClick={() => {
                setSavingAs(true);
              }}
            >
              Save as filter
            </Button>
          )}
          {changed && (
            <Button
              variant="link"
              onClick={() => {
                setHeld({ key: savedKey, conditions: saved, name, visibility });
              }}
            >
              Discard changes
            </Button>
          )}
          {writable && !isNew && (
            <Button
              variant="linkDanger"
              disabled={busy}
              onClick={() => {
                setDeleting(true);
              }}
            >
              Delete
            </Button>
          )}
        </div>
      </div>

      {savingAs && (
        <SaveAsDialog
          conditions={withSearch(draft, search)}
          admin={isAdmin}
          onCancel={() => {
            setSavingAs(false);
          }}
          onSaved={(made) => {
            setSavingAs(false);
            onSavedAs(made);
          }}
        />
      )}
      {deleting && (
        <ConfirmDialog
          title={`Delete ${filter.name}?`}
          confirmLabel="Delete"
          destructive
          onCancel={() => {
            setDeleting(false);
          }}
          onConfirm={remove}
        >
          The filter goes, with its subscriptions and rules. The events stay.
        </ConfirmDialog>
      )}
    </div>
  );
}

/** The zone names of the cameras, once each, for the stateful conditions' zones. */
function useZones(cameras: readonly SheetCamera[]): {
  names: string[];
  byId: ReadonlyMap<string, { name: string; cameraId: string }>;
  byCamera: ReadonlyMap<string, readonly Zone[]>;
} {
  const api = useApi();
  const [found, setFound] = useState<{
    names: string[];
    byId: ReadonlyMap<string, { name: string; cameraId: string }>;
    byCamera: ReadonlyMap<string, readonly Zone[]>;
  }>({ names: [], byId: new Map(), byCamera: new Map() });
  const key = cameras.map((camera) => camera.id).join(',');
  useEffect(() => {
    let live = true;
    const ids = key === '' ? [] : key.split(',');
    void Promise.all(
      ids.map((id) =>
        api.getZones(id).then(
          (list) =>
            list.filter((zone) => zone.kind === 'alert').map((zone) => ({ ...zone, cameraId: id })),
          () => [] as (Zone & { cameraId: string })[],
        ),
      ),
    ).then((lists) => {
      if (!live) return;
      const byName = new Map<string, string>();
      const byId = new Map<string, { name: string; cameraId: string }>();
      for (const zone of lists.flat()) {
        byName.set(zone.name.toLowerCase(), zone.name);
        byId.set(zone.id, { name: zone.name, cameraId: zone.cameraId });
      }
      const byCamera = new Map<string, Zone[]>();
      for (const zone of lists.flat())
        byCamera.set(zone.cameraId, [...(byCamera.get(zone.cameraId) ?? []), zone]);
      setFound({
        names: [...byName.values()].sort((a, b) => a.localeCompare(b)),
        byId,
        byCamera,
      });
    });
    return () => {
      live = false;
    };
  }, [api, key]);
  return found;
}

/** "Save as filter": a name (and, for an administrator, who sees it); the 422s at their fields. */
function SaveAsDialog({
  conditions,
  admin,
  onCancel,
  onSaved,
}: {
  conditions: FilterConditions;
  admin: boolean;
  onCancel: () => void;
  onSaved: (filter: SavedFilter) => void;
}) {
  const api = useApi();
  const [name, setName] = useState('');
  const [visibility, setVisibility] = useState<FilterVisibility>('private');
  const [errors, setErrors] = useState<Map<ErrorPlace, string>>(new Map());
  const [saving, setSaving] = useState(false);
  const submit = (event: SubmitEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (name.trim() === '') {
      setErrors(new Map([['name', 'Give the filter a name.']]));
      return;
    }
    setSaving(true);
    api
      .createFilter({ name: name.trim(), visibility, conditions })
      .then(onSaved, (failure: unknown) => {
        setSaving(false);
        const fields = fieldErrorsOf(failure);
        setErrors(
          fields.length > 0 ? errorsByPlace(fields) : new Map([['name', refusalWords(failure)]]),
        );
      });
  };
  return (
    <Modal title="Save as filter" onClose={onCancel} compact>
      <form onSubmit={submit} className={styles.filtersForm}>
        <TextInput
          label="Name"
          value={name}
          maxLength={FILTER_NAME_MAX}
          error={errors.get('name')}
          onChange={(event) => {
            setName(event.target.value);
            setErrors(new Map());
          }}
        />
        {admin && (
          <SegmentedControl<FilterVisibility>
            label="Who sees it"
            fill
            options={[
              { value: 'private', label: 'Only me' },
              { value: 'public', label: 'Everyone' },
            ]}
            value={visibility}
            onChange={setVisibility}
          />
        )}
        {[...errors]
          .filter(([place]) => place !== 'name')
          .map(([place, message]) => (
            <p key={String(place)} role="alert" className={styles.filtersError}>
              {message}
            </p>
          ))}
        <ModalActions>
          <Button block type="button" onClick={onCancel}>
            Cancel
          </Button>
          <Button block variant="primary" type="submit" disabled={saving}>
            Save
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}
