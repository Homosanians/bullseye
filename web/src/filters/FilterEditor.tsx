import { ArrowLeft, Copy, Plus, Shapes, Trash2 } from 'lucide-react';
import { useEffect, useMemo, useState, type ReactNode, type SubmitEvent } from 'react';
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
import { EmptyState } from '../components/EmptyState';
import { DurationField } from '../components/DurationField';
import { Icon } from '../components/Icon';
import { InfoTip } from '../components/InfoTip';
import { PHONE_QUERY, useMediaQuery } from '../components/useMediaQuery';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { Modal, ModalActions } from '../components/Modal';
import { NumberField } from '../components/NumberField';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import { useSaveFailures } from '../components/saveFailure';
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
import { conditionWords, impliedCameraNotes, orWords, sameObjectHint } from './conditionWords';
import {
  convertZones,
  isPlacesGroup,
  placesOf,
  placesSummary,
  withPlaces,
  type Places,
} from './places';
import { FilterRules } from './FilterRules';
import { NotifyMe } from './NotifyMe';
import {
  SWITCH_OVER_DETAIL,
  SWITCH_OVER_WORDS,
  fieldErrorsOf,
  isFilterInUse,
  isRefusedForGood,
  refusalWords,
} from './problems';
import { PreviewStrip } from './PreviewStrip';
import { PanelRow } from './SettingRows';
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
  /** The page's search over the filter: "Save as copy" keeps its cameras and kinds too. */
  search: Pick<EventSearchState, 'cameras' | 'sources' | 'types'>;
  /** Drawn in the middle column of a wide screen (its parts in two columns where they fit). */
  wide?: boolean;
  /** Already a full-screen sheet (a phone's editor): a row's panel opens inside it, not as a second sheet. */
  inSheet?: boolean;
  /** A filter was saved as new (Save as copy): the page shows it. */
  onSavedAs: (filter: SavedFilter) => void;
  /** The filter was saved or deleted: the list is read again. */
  onChanged: () => void;
  onDeleted: () => void;
}

/**
 * The filter editor, "When… Then…": the name with who sees it
 * and the preview's quiet line; When, a row a condition; Then, Notify me, Notify others, Priority
 * and Keep footage; a row's panel in their place (a sheet on a phone), with today's controls; and
 * Delete, Save as copy and Save in the foot. Edits not saved are a draft: the results follow the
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
  inSheet = false,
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
  // What the box confirmed last (a save), until the filter read back takes its place.
  const [stored, setStored] = useState<{
    key: string;
    conditions: FilterConditions;
    name: string;
    visibility: FilterVisibility;
  } | null>(null);
  const base =
    stored?.key === savedKey
      ? stored
      : { conditions: saved, name: filter.name, visibility: filter.visibility };
  const current = held.key === savedKey ? held : null;
  const draft = current?.conditions ?? saved;
  const name = current?.name ?? filter.name;
  const visibility = current?.visibility ?? filter.visibility;
  const setVisibility = (next: FilterVisibility) => {
    setHeld({ key: savedKey, conditions: draft, name, visibility: next });
  };
  const [errors, setErrors] = useState<Map<ErrorPlace, string>>(new Map());
  // A refused save or delete is a mark on its button, never a red line (README rule 23).
  const refusals = useSaveFailures();
  // A delete the box refused: the link goes, so it is never offered again for a filter I may not delete.
  const [undeletable, setUndeletable] = useState(false);
  const [inUse, setInUse] = useState(false);
  const [busy, setBusy] = useState(false);
  const [savingAs, setSavingAs] = useState(false);
  const [deleting, setDeleting] = useState(false);
  // A row's panel, in place of When and Then (a sheet on a phone).
  const [panel, setPanel] = useState<Panel | null>(null);
  const [adding, setAdding] = useState(false);
  const phone = useMediaQuery(PHONE_QUERY) && !inSheet;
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

  const changed = !sameConditions(draft, base.conditions);
  // Conditions of another version or kind (the server reads them as null): shown as such, never edited.
  const unreadable = filter.conditions === null;
  // A filter cut to the cameras I may see: a copy would lose the rest and widen to "any camera".
  const cut =
    filter.hiddenCameras > 0 || (filter.conditions?.all ?? []).some((one) => (one.hidden ?? 0) > 0);
  const renamed = name !== base.name || visibility !== base.visibility;
  const dirty = isNew || changed || renamed;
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

  const failed = (failure: unknown, control: 'save' | 'delete' = 'save') => {
    const fields = fieldErrorsOf(failure);
    if (fields.length > 0) {
      const placed = errorsByPlace(fields);
      setErrors(placed);
      // The panel that holds the first condition at fault opens, its error at its field.
      const at = [...placed.keys()].find((key): key is number => typeof key === 'number');
      if (at !== undefined) setPanel(panelOf(all, at));
      return;
    }
    if (isFilterInUse(failure)) setInUse(true);
    else if (control === 'delete') {
      // Marked on the link for its time; refused for good, the link then goes.
      if (isRefusedForGood(failure)) setUndeletable(true);
      refusals.fail('delete', 'The filter', refusalWords(failure));
    } else refusals.fail('save', 'The filter', refusalWords(failure));
  };

  const save = () => {
    setBusy(true);
    setErrors(new Map());
    refusals.succeed('save');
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
        ...(visibility !== base.visibility ? { visibility } : {}),
        // Left out unless changed: the server keeps the stored ones (E2 review), so a rename never
        // rewrites conditions this release cannot read, nor ones cut to what I may see.
        ...(changed && !unreadable ? { conditions: draft } : {}),
      })
      .then(
        () => {
          setBusy(false);
          // Confirmed: the editor is on what was saved (Save off, no Discard) until it is read back.
          setStored({ key: savedKey, conditions: draft, name, visibility });
          onChanged();
        },
        (failure: unknown) => {
          setBusy(false);
          failed(failure);
        },
      );
  };

  const remove = () => {
    // The confirmation's button is busy until the box confirms; the dialog closes on success.
    setBusy(true);
    api.deleteFilter(filter.id).then(
      () => {
        setBusy(false);
        setDeleting(false);
        onDeleted();
      },
      (failure: unknown) => {
        setBusy(false);
        setDeleting(false);
        failed(failure, 'delete');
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
        {zoneNames.length === 0 && (
          <EmptyState compact icon={Shapes}>
            No zones drawn yet
          </EmptyState>
        )}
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

  const nameOfZone = (id: string) => zonesById.get(id)?.name ?? 'a zone';
  const labelCondition = all.find((condition) => condition.kind === 'label');
  const typeCount = all
    .filter((condition) => condition.kind === 'source' || condition.kind === 'kind')
    .reduce((sum, condition) => sum + ('include' in condition ? condition.include.length : 0), 0);
  const objectsValue = [
    labelCondition === undefined
      ? 'Any event'
      : labelCondition.include.length === 0
        ? 'Any object'
        : labelCondition.include.map(capital).join(', '),
    leastScore === null ? null : `${String(leastScore)}% or more`,
    typeCount === 0 ? null : `${String(typeCount)} event type${typeCount === 1 ? '' : 's'}`,
  ]
    .filter((part) => part !== null)
    .join(', ');
  const camerasValue =
    placesSummary(places, { camera: cameraNameOf, zone: nameOfZone }) || 'Any camera';
  const scheduleValue =
    time === null
      ? 'Any time'
      : `${String(time.reduce((sum, day) => sum + (day.match(/1/g)?.length ?? 0), 0))} of 168 hours`;
  const used = new Set(all.map((condition) => condition.kind));
  const toAdd: { key: string; label: string }[] = [
    ...(time === null ? [{ key: 'time', label: 'Schedule' }] : []),
    ...FACT_KINDS.filter((kind) => !used.has(kind)).map((kind) => ({
      key: kind,
      label: KIND_WORDS[kind],
    })),
  ];

  /** One line of When or Then: its label and its value; a press opens its panel. */
  const row = (label: string, value: string, open: Panel) => (
    <PanelRow
      key={open}
      label={label}
      value={value}
      onOpen={() => {
        setPanel(open);
      }}
    />
  );

  const whenRows: ReactNode[] = [
    row('Cameras', camerasValue, 'cameras'),
    // A zone condition from before is its own row, its explanation in its panel.
    ...(legacyZone >= 0
      ? [
          row(
            'Zone',
            legacyZoneWords(all[legacyZone] as FilterCondition, zonesById, cameraNameOf),
            'zone',
          ),
        ]
      : []),
    row('Objects', objectsValue, 'objects'),
    ...(time === null ? [] : [row('Schedule', scheduleValue, 'schedule')]),
    ...all.flatMap((condition, index) =>
      isFact(condition)
        ? [
            row(
              KIND_WORDS[condition.kind],
              factValue(condition, cameraNameOf, zoneNameOf),
              `fact:${String(index)}`,
            ),
          ]
        : [],
    ),
  ];

  const panelTitle = (open: Panel): string => {
    if (open === 'cameras') return 'Cameras';
    if (open === 'zone') return 'Zone';
    if (open === 'objects') return 'Objects';
    if (open === 'schedule') return 'Schedule';
    if (open === 'preview') return 'Matches in the last 24 h';
    if (open === 'notify') return 'Notify me';
    if (open === 'others') return 'Notify others';
    if (open === 'priority') return 'Priority';
    const fact = all[Number(open.slice('fact:'.length))];
    return fact === undefined ? 'Condition' : KIND_WORDS[fact.kind];
  };

  // What the conditions mean together: said in the panels they concern, never loose in the overview.
  const hints = (
    <>
      {sameObjectHint(all) !== null && <p className={styles.filtersNote}>{sameObjectHint(all)}</p>}
      {impliedCameraNotes(all, zonesById, cameraNameOf).map((note) => (
        <p key={note} className={styles.filtersNote}>
          {note}
        </p>
      ))}
    </>
  );

  const panelBody = (open: Panel): ReactNode => {
    if (open === 'cameras')
      return (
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
          {hints}
          {conditionErrors(
            (condition) =>
              condition.kind === 'camera' || condition.kind === 'zone' || isPlacesGroup(condition),
          )}
        </div>
      );
    if (open === 'zone')
      return (
        <div className={styles.filtersFields}>
          {legacyZone >= 0 && (
            <div
              className={styles.filtersCard}
              role="group"
              aria-label="Zone condition from before"
            >
              <p className={styles.filtersNote}>
                This filter also has a zone condition from before:{' '}
                {legacyZoneWords(all[legacyZone] as FilterCondition, zonesById, cameraNameOf)}.
                It&apos;s kept.
                {converted === null
                  ? ' Its zones are named across cameras, so it stays a condition of its own.'
                  : ''}
              </p>
              {converted !== null && writable && (
                <Button
                  variant="link"
                  onClick={() => {
                    set(converted);
                  }}
                >
                  Move it into the camera list
                </Button>
              )}
            </div>
          )}
          {hints}
          {conditionErrors((condition) => condition.kind === 'zone')}
        </div>
      );
    if (open === 'objects')
      return (
        <div className={styles.filtersFields}>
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
          {conditionErrors((condition) => ['label', 'source', 'kind'].includes(condition.kind))}
        </div>
      );
    if (open === 'schedule')
      return (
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
          {conditionErrors((condition) => condition.kind === 'time')}
        </div>
      );
    if (open === 'preview')
      return (
        <div className={styles.filtersPreviewHold}>
          <PreviewStrip state={preview} cameraName={cameraNameOf} />
        </div>
      );
    if (open === 'notify') return <NotifyMe filter={filter} part="notify" />;
    if (open === 'others') return <NotifyMe filter={filter} part="others" />;
    if (open === 'priority') return <FilterRules filter={filter} part="priority" />;
    const index = Number(open.slice('fact:'.length));
    const fact = all[index];
    return fact !== undefined && isFact(fact) ? factCard(fact, index) : null;
  };

  /** The 422s of the conditions a panel holds, at its foot. */
  function conditionErrors(holds: (condition: FilterCondition) => boolean) {
    return all.map((condition, index) =>
      holds(condition) && errors.get(index) !== undefined ? (
        <p key={`error-${String(index)}`} role="alert" className={styles.filtersError}>
          {errors.get(index)}
        </p>
      ) : null,
    );
  }

  const panelHead = (open: Panel) => (
    <div className={styles.filtersPanelHead}>
      <button
        type="button"
        className={styles.filtersRowAction}
        aria-label="Back"
        title="Back"
        onClick={() => {
          setPanel(null);
        }}
      >
        <Icon icon={ArrowLeft} size="sm" />
      </button>
      <h3 className={styles.filtersPanelTitle}>{panelTitle(open)}</h3>
      <Button
        variant="primary"
        onClick={() => {
          setPanel(null);
        }}
      >
        Done
      </Button>
    </div>
  );

  const visibilityWords = visibility === 'public' ? 'Everyone' : 'Only me';
  const head = (
    <div className={styles.filtersEditorHead}>
      {/* F5b: how the filter came to be, when it says something ("Rule limit removed: …"). */}
      {filter.note !== undefined && filter.note !== null && filter.note !== '' && (
        <p className={styles.filtersNote}>{filter.note}</p>
      )}
      <div className={styles.filtersTitleRow}>
        {writable ? (
          <TextInput
            label="Name"
            hideLabel
            className={styles.filtersTitleInput}
            value={name}
            maxLength={FILTER_NAME_MAX}
            error={errors.get('name')}
            onChange={(event) => {
              setHeld({ key: savedKey, conditions: draft, name: event.target.value, visibility });
            }}
          />
        ) : (
          <h3 className={styles.filtersTitle}>{filter.name}</h3>
        )}
        {writable && isAdmin ? (
          // A small labelled menu, "Only me ▾" or "Everyone ▾".
          <div className={styles.filtersVisibility}>
            <Select
              label="Who sees it"
              hideLabel
              options={[
                // A public filter stays public: others may have placed it, subscribed or ruled on it.
                { value: 'private', label: 'Only me', disabled: filter.visibility === 'public' },
                { value: 'public', label: 'Everyone' },
              ]}
              value={visibility}
              onChange={(event) => {
                const next = event.target.value as FilterVisibility;
                if (filter.visibility === 'public' && next === 'private') return;
                setVisibility(next);
              }}
            />
          </div>
        ) : (
          <span className={styles.filtersVisibilityWords}>{visibilityWords}</span>
        )}
      </div>
      {errors.get('visibility') !== undefined && (
        <p role="alert" className={styles.filtersError}>
          {errors.get('visibility')}
        </p>
      )}
      <PreviewStrip
        state={preview}
        cameraName={cameraNameOf}
        compact
        onOpen={() => {
          setPanel('preview');
        }}
      />
      {filter.builtIn !== null && (
        <p className={styles.filtersNote}>
          A built-in list: it cannot be changed or deleted. Change the conditions and save them as a
          filter of your own.
        </p>
      )}
    </div>
  );

  const overview = (
    <div className={styles.filtersEditorBody}>
      <section className={styles.filtersWhen}>
        <h3 className={styles.filtersSectionTitle}>When</h3>
        {unreadable ? (
          <p className={styles.filtersNote}>
            This filter uses conditions this screen can&apos;t edit.
          </p>
        ) : (
          <>
            <p className={styles.filtersMuted}>All of these must match</p>
            <div className={styles.filtersGroup} role="group" aria-label="When">
              {whenRows}
              {all.map((condition, index) => {
                const words = hiddenWords(condition);
                return words === null ? null : (
                  <p key={`hidden-${String(index)}`} className={styles.filtersGroupNote}>
                    {KIND_WORDS[condition.kind]}: {words}. They are kept.
                  </p>
                );
              })}
              {kept.length > 0 && (
                <div className={styles.filtersGroupNote} role="group" aria-label="Kept as it is">
                  Kept as it is:{' '}
                  {kept.map((index) => KIND_WORDS[(all[index] as FilterCondition).kind]).join(', ')}
                  <InfoTip about="Kept as it is">
                    Shown here only; saved with the filter unchanged.
                  </InfoTip>
                </div>
              )}
            </div>
            <div className={styles.filtersAddRow}>
              {writable && toAdd.length > 0 && (
                <Button
                  variant="link"
                  className={styles.filtersAdd}
                  aria-expanded={adding}
                  onClick={() => {
                    setAdding((was) => !was);
                  }}
                >
                  <Icon icon={Plus} size="sm" />
                  Add condition
                </Button>
              )}
              {adding && (
                <div className={styles.filtersAddList} role="group" aria-label="Conditions to add">
                  {toAdd.map((one) => (
                    <Button
                      key={one.key}
                      variant="secondary"
                      onClick={() => {
                        setAdding(false);
                        if (one.key === 'time') {
                          set(withTime(all, [...ALL_WEEK]));
                          setPanel('schedule');
                          return;
                        }
                        set([...all, newFact(one.key as FactKind)]);
                        setPanel(`fact:${String(all.length)}`);
                      }}
                    >
                      {one.label}
                    </Button>
                  ))}
                </div>
              )}
            </div>
            {errors.get('conditions') !== undefined && (
              <p role="alert" className={styles.filtersError}>
                {errors.get('conditions')}
              </p>
            )}
          </>
        )}
      </section>
      {!isNew && (
        <section className={styles.filtersWhen}>
          <h3 className={styles.filtersSectionTitle}>Then</h3>
          <div className={styles.filtersGroup} role="group" aria-label="Then">
            <NotifyMe filter={filter} onOpen={setPanel} />
            {isAdmin && filter.visibility === 'public' && filter.builtIn === null && (
              <FilterRules
                filter={filter}
                onOpen={() => {
                  setPanel('priority');
                }}
              />
            )}
          </div>
        </section>
      )}
    </div>
  );

  return (
    <div
      className={styles.filtersEditor}
      aria-label={`${filter.name}: conditions`}
      role="region"
      data-wide={wide || undefined}
    >
      {head}
      {panel === null || phone ? (
        overview
      ) : (
        <div className={styles.filtersEditorBody}>
          {panelHead(panel)}
          {panelBody(panel)}
        </div>
      )}
      {panel !== null && phone && (
        <Modal
          title={panelTitle(panel)}
          // The title takes the focus, so no field's tip opens over the panel by itself.
          initialFocus="title"
          onClose={() => {
            setPanel(null);
          }}
        >
          {panelBody(panel)}
          <ModalActions>
            <Button
              variant="primary"
              onClick={() => {
                setPanel(null);
              }}
            >
              Done
            </Button>
          </ModalActions>
        </Modal>
      )}
      <div className={styles.filtersEditorFoot}>
        {cut && (
          <p className={styles.filtersNote}>
            A copy can&apos;t take the cameras you can&apos;t see: ask an administrator.
          </p>
        )}
        {inUse && (
          <p role="status" className={styles.filtersNote}>
            <strong>{SWITCH_OVER_WORDS}.</strong> {SWITCH_OVER_DETAIL}
          </p>
        )}
        {refusals.announcer}
        {/* ("could be more polished"): at rest two quiet links, Delete filter and
            Save as copy; after an edit, Discard and Save at the right. Red only in the delete
            confirmation. */}
        <div
          className={styles.filtersFooter}
          role="group"
          aria-label="Save"
          // Save beside Discard: a phone has no room for Save as copy too until the edit is settled.
          data-saving={(writable && dirty) || undefined}
        >
          {/* Only where I may delete it (a built-in never; a public filter an administrator's). */}
          {writable &&
            !isNew &&
            filter.builtIn === null &&
            (!undeletable || refusals.of('delete') !== null) && (
              <Button
                variant="link"
                className={styles.filtersQuietLink}
                disabled={busy || undeletable}
                saveFailure={refusals.of('delete')}
                onClick={() => {
                  setDeleting(true);
                }}
              >
                <Icon icon={Trash2} size="sm" />
                Delete filter
              </Button>
            )}
          <span className={styles.filtersFooterGap} />
          {!isNew && (
            <Button
              variant="link"
              className={`${styles.filtersQuietLink} ${styles.filtersCopyLink}`}
              disabled={busy || unreadable || cut}
              onClick={() => {
                setSavingAs(true);
              }}
            >
              <Icon icon={Copy} size="sm" />
              Save as copy
            </Button>
          )}
          {dirty && !isNew && (
            <Button
              disabled={busy}
              onClick={() => {
                setHeld({
                  key: savedKey,
                  conditions: base.conditions,
                  name: base.name,
                  visibility: base.visibility,
                });
              }}
            >
              Discard
            </Button>
          )}
          {/* Save states live on the button: off with nothing to save, busy
              while saving, never a status line. */}
          {writable && (
            <Button
              variant="primary"
              disabled={!dirty}
              busy={busy}
              saveFailure={refusals.of('save')}
              onClick={save}
            >
              Save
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
          busy={busy}
          onConfirm={remove}
        >
          The filter goes, with its subscriptions and rules. The events stay.
        </ConfirmDialog>
      )}
    </div>
  );
}

/** Which panel holds a condition: its 422 opens it. */
type Panel =
  | 'cameras'
  | 'zone'
  | 'objects'
  | 'schedule'
  | 'preview'
  | 'notify'
  | 'others'
  | 'priority'
  | `fact:${string}`;

function panelOf(all: readonly FilterCondition[], index: number): Panel | null {
  const condition = all[index];
  if (condition === undefined) return null;
  if (condition.kind === 'zone') return 'zone';
  if (condition.kind === 'camera' || isPlacesGroup(condition)) return 'cameras';
  if (condition.kind === 'label' || condition.kind === 'source' || condition.kind === 'kind')
    return 'objects';
  if (condition.kind === 'time') return 'schedule';
  return isFact(condition) ? `fact:${String(index)}` : null;
}

/** "Gate on camera Gate or Porch on camera Yard": a zone condition from before, by zone and camera. */
function legacyZoneWords(
  condition: FilterCondition,
  zones: ReadonlyMap<string, { name: string; cameraId: string }>,
  cameraName: (id: string) => string,
): string {
  if (condition.kind !== 'zone') return '';
  const one = (pick: { id?: string; name?: string }) => {
    const zone = pick.id === undefined ? undefined : zones.get(pick.id);
    return zone === undefined
      ? `zone ${pick.name ?? 'not found'}`
      : `${zone.name} on camera ${cameraName(zone.cameraId)}`;
  };
  const inside = condition.include.map(one);
  const outside = condition.leaveOut.map(one);
  return [
    inside.length > 0 ? orWords(inside) : '',
    outside.length > 0 ? `not ${orWords(outside)}` : '',
  ]
    .filter((part) => part !== '')
    .join(', ');
}

const capital = (word: string) => word.charAt(0).toUpperCase() + word.slice(1);

/** A stateful condition's value on its row: its words without its head and the "counted from" note. */
function factValue(
  condition: FilterCondition,
  cameraName: (id: string) => string,
  zoneName: (id: string) => string,
): string {
  const words = conditionWords(condition, cameraName, zoneName);
  const head = `${KIND_WORDS[condition.kind]}: `;
  return (words.startsWith(head) ? words.slice(head.length) : words)
    .replace(` ${COUNTED_FROM_CREATION}`, '')
    .replace(/\.$/, '');
}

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

/** "Save as copy": a name (and, for an administrator, who sees it); the 422s at their fields. */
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
    <Modal title="Save as copy" onClose={onCancel} compact>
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
          <Button block variant="primary" type="submit" busy={saving}>
            Save
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}
