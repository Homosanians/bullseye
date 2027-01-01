import { Lock, Shapes, Users } from 'lucide-react';
import {
  Suspense,
  useEffect,
  useImperativeHandle,
  useMemo,
  useRef,
  useState,
  type ReactNode,
  type Ref,
  type SubmitEvent,
} from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../api/context';
import { usePermissions } from '../api/permissions';
import {
  FILTER_CONDITIONS_MAX,
  FILTER_NAME_MAX,
  RULE_STAYS_MAX_SECONDS,
  type FeedFilter,
  type FilterCondition,
  type FilterConditions,
  type FilterVisibility,
  type RulePick,
  type SavedFilter,
  type Zone,
} from '../api/types';
import { ActionLinks } from '../components/ActionLinks';
import { Button } from '../components/Button';
import { Callout } from '../components/Callout';
import { CheckboxTree } from '../components/CheckboxTree';
import { ConfirmAction } from '../components/ConfirmDialog';
import { DurationField, formatDuration } from '../components/DurationField';
import { EmptyState } from '../components/EmptyState';
import { Groups, Section } from '../components/Grouping';
import { Icon } from '../components/Icon';
import { MenuButton } from '../components/MenuButton';
import { Modal, ModalActions } from '../components/Modal';
import { NumberField } from '../components/NumberField';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import { CompactRows, SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import { Switch } from '../components/Switch';
import { useSaveFailures } from '../components/saveFailure';
import { SavingFields } from '../components/SavingFields';
import { TextInput } from '../components/TextInput';
import { useEditCount } from '../components/useEditCount';
import { ALL_WEEK, WeekScheduleField } from '../components/WeekScheduleField';
import { navigate } from '../navigation';
import type { EventSearchState } from '../screens/search/searchAddress';
import {
  COUNTED_FROM_CREATION,
  ADDABLE_FACTS,
  KIND_WORDS,
  NO_CONDITIONS,
  asksFor,
  conditionFieldErrors,
  errorsByPlace,
  hiddenWords,
  isFact,
  keptAsIs,
  leastScoreOf,
  namedIn,
  newFact,
  picksOf,
  sameConditions,
  modesOf,
  timeOf,
  withLeastScore,
  withPicks,
  withSearch,
  withoutNamed,
  withModes,
  withTime,
  type ErrorPlace,
  type FactCondition,
  type FactKind,
  type NamedKind,
} from './filterDraft';
import { DETECTOR_SOURCE } from '../events/eventKinds';
import { useModuleConditionWords, useModuleConditions } from '../modules/conditions';
import { namedWords } from './namedWords';
import { ModuleThingsContext, useModuleThings } from '../modules/namedConditions';
import { useModules } from '../modules/useModules';
import { useDetectionShown } from '../modules/detection/detection';
import { CAMERAS_TIP, CameraPlaces, drawZonesOn, type SheetCamera } from './CameraPlaces';
import { sameObjectHint } from './conditionWords';
import {
  ModeGroup,
  NO_PICK,
  ObjectsGroup,
  PickGroup,
  sourcesOffered,
  sourceName,
  useKindOptions,
} from './FilterFields';
import {
  convertLegacy,
  conditionCount,
  isPlacesGroup,
  placesCarryLabel,
  placesWithoutLabel,
  placesOf,
  withPlaces,
  withPlacesSynced,
  type Places,
} from './places';
import { FilterSentence } from './FilterSentence';
import { FilterRules } from './FilterRules';
import { LeaveFilter } from './LeaveFilter';
import { NotifyMeGroup, NotifyOthersGroup, ThenRefused, useThen } from './NotifyMe';
import {
  SWITCH_OVER_DETAIL,
  SWITCH_OVER_WORDS,
  fieldErrorsOf,
  isFilterInUse,
  isGone,
  isRefusedForGood,
  refusalWords,
} from './problems';
import { PreviewStrip } from './PreviewStrip';
import { useFilterPreview } from './useFilterPreview';
import styles from './filters.module.css';
import { useFilters } from './useFilters';

/** The longest dwell a filter asks for: the old Stays rule's bound (`RULE_STAYS_MAX_SECONDS`). */
const DWELL_MAX_S = RULE_STAYS_MAX_SECONDS;
const FIRST_STEP_INFO = 'The first step a track is confirmed on, in any zone.';
const DIRECTION_INFO = 'A crossing whose direction the camera does not say matches no direction.';

/** A line's direction, as its Select offers it (and its row's summary says it). */
const DIRECTION_OPTIONS = [
  { value: '', label: 'Either way' },
  { value: 'a_to_b', label: 'A to B' },
  { value: 'b_to_a', label: 'B to A' },
];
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

/** A thing's name as a filter's: no longer than one may be; null for none. */
const draftName = (name: string): string | null =>
  name.trim() === '' ? null : name.trim().slice(0, FILTER_NAME_MAX).trimEnd();

/**
 * "New filter" on a vehicle's card or a person's page: a draft named after them that asks for them
 * alone, by id; not on the server until Save.
 */
export function namedFilterDraft(
  me: { id: string } | null,
  thing: { id: string; name: string },
  now = new Date(),
): SavedFilter {
  const draft = newFilterDraft(me, now);
  return {
    ...draft,
    name: draftName(thing.name) ?? draft.name,
    conditions: { version: 1, all: [{ kind: 'identity_match', identities: [thing.id] }] },
  };
}

/**
 * "Make a filter for this zone"'s draft: a new filter of the camera and its zone (by
 * id), named after the zone; not on the box until Save, like "+ New filter"'s.
 */
export function zoneFilterDraft(
  me: { id: string } | null,
  zone: { cameraId: string; zoneId: string; name: string },
  now = new Date(),
): SavedFilter {
  const draft = newFilterDraft(me, now);
  return {
    ...draft,
    name: draftName(zone.name) ?? draft.name,
    conditions: {
      version: 1,
      all: [
        { kind: 'camera', include: [zone.cameraId], leaveOut: [] },
        { kind: 'zone', include: [{ id: zone.zoneId }], leaveOut: [] },
      ],
    },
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

/** What the page that shows an editor asks of it before it closes it, or puts another in its place. */
export interface FilterEditorHandle {
  /** The person changed something since it opened; what a new filter was opened with is no change. */
  touched: () => boolean;
  /** Goes on at once, or after the question while the person's changes are not saved. */
  leave: (way: 'close' | 'page', go: () => void) => void;
}

/** What the person changed of a filter and has not saved; null for a part they left as it is. */
interface Held {
  conditions: FilterConditions | null;
  name: string | null;
  visibility: FilterVisibility | null;
}
const NOTHING_HELD: Held = { conditions: null, name: null, visibility: null };

/** Tells one version of a filter from another: a rename alone does not raise the revision. */
const versionOf = ({ id, revision, name, visibility }: SavedFilter) =>
  JSON.stringify([id, revision, name, visibility]);

/** What of it differs from a version of the filter: a part put back as it was is no change. */
const stillMine = (
  held: Held,
  filter: Pick<SavedFilter, 'conditions' | 'name' | 'visibility'>,
): Held => ({
  conditions:
    held.conditions !== null && !sameConditions(held.conditions, filter.conditions ?? NO_CONDITIONS)
      ? held.conditions
      : null,
  name: held.name !== filter.name ? held.name : null,
  visibility: held.visibility !== filter.visibility ? held.visibility : null,
});
const holds = (held: Held) =>
  held.conditions !== null || held.name !== null || held.visibility !== null;

export type EditorPlaceName = 'column' | 'dialog' | 'fold';

export interface FilterEditorProps {
  ref?: Ref<FilterEditorHandle>;
  filter: SavedFilter;
  /** A new filter that starts with Notify me on: to be told is what it was asked for. */
  notifyMe?: boolean;
  /** The cameras I see, for the conditions' lists. */
  cameras: readonly SheetCamera[];
  /** The page's search over the filter: "Save as copy" keeps its cameras, kinds and a module's part too. */
  search: Pick<
    EventSearchState,
    'cameras' | 'sources' | 'types' | 'text' | 'lists' | 'people' | 'unknownFaces'
  >;
  /**
   * Where it stands: the middle column of a wide screen, in place of the results; a dialog of its own;
   * a fold of the Filters sheet. It may change while the editor is open (a tablet that is turned).
   */
  place?: EditorPlaceName;
  /** A filter was saved as new (Save as copy): the page shows it. */
  onSavedAs: (filter: SavedFilter) => void;
  /** Whether there is anything to lose, as it changes: a page that draws by it. */
  onTouched?: (touched: boolean) => void;
  /** The filter is not on the server any more: the editor stands for what was changed of it. */
  deleted?: boolean;
  /** The filter was saved or deleted: the list is read again. */
  onChanged: () => void;
  onDeleted: () => void;
}

/** Says that a module made this filter with a list of its own, and leads to the module's page, where the list is. */
function ModuleFilterNote({ module: id }: { module: string }) {
  const { t } = useTranslation('core');
  const module = useModules().find((one) => one.id === id);
  const { groups } = useFilters();
  if (module === undefined) return null;
  const route = groups?.find((group) => group.id === id)?.route;
  return (
    <SettingNote>
      {t('filters.ofModule.note', { module: module.name })}{' '}
      {route != null && (
        <a className={styles.filtersNoteLink} href={`#${route}`}>
          {t('filters.ofModule.open', { module: module.name })}
        </a>
      )}
    </SettingNote>
  );
}

/** The kinds that name a module's things. */
const NAMED_KINDS: readonly NamedKind[] = ['list_match', 'identity_match'];

/** "Add condition"'s value for a module's kind: the prefix, then the kind. */
const MODULE_KIND = 'module:';

/** The list conditions "Add condition" can show as their own cards. */
type ListKind = 'source' | 'kind';
const NO_LISTS: ReadonlySet<ListKind> = new Set();

/**
 * The filter editor, one page: the name as
 * the title with who sees it beside it and the preview's quiet line under it; then Where (the
 * cameras), What (the objects and every added condition, each its own card) and Then (Notify me,
 * Notify others, the rules), each a section of setting cards; one foot, Delete filter, Save as
 * copy and Save. No panels and no Done: everything is on the page, and the one Save writes the
 * conditions and my notifications. Edits not saved are a draft: the results follow the filter as
 * saved, and the preview follows the draft.
 */
export function FilterEditor({
  ref,
  filter: listed,
  notifyMe = false,
  cameras,
  search,
  onSavedAs,
  onTouched,
  onChanged,
  onDeleted,
  deleted: unlisted = false,
  place = 'fold',
}: FilterEditorProps) {
  const wide = place === 'column';
  const { t } = useTranslation('core');
  const api = useApi();
  const detecting = useDetectionShown();
  const { me, isAdmin } = usePermissions();
  // What the server said of the filter last: the answer to a Save, or the version read just before
  // one. It stands until the page's list brings another.
  const [answered, setAnswered] = useState<SavedFilter | null>(null);
  const [seen, setSeen] = useState(listed);
  const [held, setHeld] = useState(NOTHING_HELD);
  // Another version came while the person was changing the filter: theirs stays, and it is said until
  // they kept it, and then that it is still to be saved.
  const [elsewhere, setElsewhere] = useState<'said' | 'kept' | null>(null);
  // A Save found no filter to write to.
  const [missing, setMissing] = useState(false);
  const deleted = unlisted || missing;
  const [busy, setBusy] = useState(false);
  // Sources and Event types added with nothing ticked yet: shown until removed or put back.
  const [listsShown, setListsShown] = useState<ReadonlySet<ListKind>>(NO_LISTS);
  // Bumped when the draft is put back: the cards that keep a state of their own are drawn afresh.
  const [round, setRound] = useState(0);
  if (seen !== listed) {
    const was = answered ?? seen;
    setSeen(listed);
    if (versionOf(listed) !== versionOf(seen)) setAnswered(null);
    if (versionOf(listed) !== versionOf(seen) && versionOf(listed) !== versionOf(was)) {
      // What is put back while it is being saved is a change of what the server is about to say.
      const mine = busy ? held : stillMine(held, was);
      const keeps = listed.id === was.id ? stillMine(mine, listed) : NOTHING_HELD;
      setHeld(keeps);
      setElsewhere(holds(keeps) ? 'said' : null);
      if (!holds(keeps)) setListsShown(NO_LISTS);
      // The cards show their conditions, unless the person changed them.
      if (keeps.conditions === null) setRound(round + 1);
    }
  }
  const filter = answered ?? listed;
  const isNew = filter.id === NEW_FILTER_ID;
  const writable = !deleted && (isNew || mayWrite(filter, me, isAdmin));
  // A module's filter comes with a list: the list gives it its name and its end.
  const ofModule = filter.module ?? null;
  const saved = filter.conditions ?? NO_CONDITIONS;
  const { byId: zonesById, byCamera: zonesByCamera, complete: zonesRead } = useZones(cameras);
  // Conditions of another version or kind (the server reads them as null): shown as such, never edited.
  const unreadable = filter.conditions === null;
  // A filter cut to the cameras I may see: a copy would lose the rest and widen to "any camera".
  const cut =
    filter.hiddenCameras > 0 || (filter.conditions?.all ?? []).some((one) => (one.hidden ?? 0) > 0);
  // An older filter's zone condition (and its "moving" over those zones) is moved into
  // the cameras when the filter opens, once its zones are read; what it opens as is the editor's
  // base (Save off, no Discard), and the next Save of the filter writes it. Never for a filter cut
  // to what I may see, nor before every camera's zones are read: the zones I can't see, or a camera
  // whose zones failed to load, would drop out of a zone named by name.
  const opened = useMemo(() => {
    const moved = unreadable || cut || !zonesRead ? null : convertLegacy(saved.all, zonesById);
    return moved === null ? saved : { ...saved, all: moved };
  }, [saved, zonesById, zonesRead, unreadable, cut]);
  // The conditions as stored differ from what the editor opened them as: a Save writes them.
  const moved = opened !== saved;
  const draft = held.conditions ?? opened;
  const name = held.name ?? filter.name;
  const visibility = held.visibility ?? filter.visibility;
  const [errors, setErrors] = useState<Map<ErrorPlace, string>>(new Map());
  // The same 422s with their field inside each condition: a module's card says each at its row.
  const [fieldErrors, setFieldErrors] = useState<ReturnType<typeof conditionFieldErrors>>(
    new Map(),
  );
  // A refused save or delete is a mark on its button, never a red line (README rule 23).
  const refusals = useSaveFailures();
  // A delete the box refused: the link goes, so it is never offered again for a filter I may not delete.
  const [undeletable, setUndeletable] = useState(false);
  const [inUse, setInUse] = useState(false);
  const [savingAs, setSavingAs] = useState(false);
  const [previewOpen, setPreviewOpen] = useState(false);
  // A new filter made by a Save whose notifications were refused: the next Save goes on from it.
  const [created, setCreated] = useState<SavedFilter | null>(null);
  // Another page asked for while there is a draft ("Draw zones…", a card's "Open Face lists"): what
  // it opens, in words, and the way there.
  const [leaving, setLeaving] = useState<{ words: string; go: () => void } | null>(null);
  // Where the Save that is running leads once it has succeeded: asked for with Save and continue, or
  // by closing the editor meanwhile. Null while nobody leaves, and once the person chose to stay.
  const goingOn = useRef<(() => void) | null>(null);
  // A Save that outlives the editor leads nowhere.
  const gone = useRef(false);
  useEffect(() => {
    gone.current = false;
    return () => {
      gone.current = true;
      goingOn.current = null;
    };
  }, []);
  const edits = useEditCount();
  // The Cameras card's own state while it is what wrote the conditions: a camera put on "Some
  // zones…" with none picked yet is not stored, and must not fold back (`places.ts`).
  const [placesHeld, setPlacesHeld] = useState<{ base: string; places: Places } | null>(null);
  const cameraNameOf = (id: string) => cameras.find((camera) => camera.id === id)?.name ?? id;
  const then = useThen({
    filterId: isNew ? null : filter.id,
    made: created?.id ?? null,
    startsOn: isNew && notifyMe,
    others: isAdmin && writable && visibility === 'public',
    onEdit: edits.add,
  });

  const changed = !sameConditions(draft, opened);
  const renamed = name !== filter.name || visibility !== filter.visibility;
  const filterDirty = isNew || changed || renamed;
  // Anything to put back (Discard), and what Save may write: a filter I may not change is never
  // written (its edited conditions go only by Save as copy); my notifications always may be.
  // Notifications of a filter that is gone are nothing to keep.
  const thenDirty = then.dirty && !deleted;
  const dirty = filterDirty || thenDirty;
  // More conditions than the box takes (the members of OR groups count): Save is off, the reason on it.
  const tooMany = conditionCount(draft.all) > FILTER_CONDITIONS_MAX;
  const saveable = ((writable && filterDirty) || thenDirty) && !tooMany;
  const preview = useFilterPreview(filter.id, changed || isNew ? draft : null, true);
  const all = draft.all;
  /** Holds what the person changed; put back as it was it is no change, but for a Save on its way. */
  const change = (part: Partial<Held>): Held => {
    edits.add();
    const all = { ...held, ...part };
    const next = busy ? all : stillMine(all, { ...filter, conditions: opened });
    setHeld(next);
    return next;
  };
  /** The conditions as they are shown after it. */
  const set = (next: FilterCondition[]): FilterCondition[] =>
    // The object condition each camera's group carries follows the Objects card (`places.ts`).
    (change({ conditions: { ...draft, all: withPlacesSynced(next) } }).conditions ?? opened).all;
  const picks = useMemo(() => picksOf(all), [all]);
  const objectsOnly = all.some((condition) => condition.kind === 'label');
  const leastScore = leastScoreOf(all);
  const time = timeOf(all);
  const modes = modesOf(all);
  // The modules' kinds: each its module's card while it is on, kept as it is otherwise.
  const moduleConditions = useModuleConditions();
  const moduleWords = useModuleConditionWords();
  // A copy is mine: it takes no list, person or thing I am not shown, which the server would refuse
  // of a new filter.
  const copied = withSearch(draft, search);
  const copiedNames = {
    list_match: namedIn('list_match', copied.all),
    identity_match: namedIn('identity_match', copied.all),
  };
  const moduleThings = {
    list_match: useModuleThings(
      'list_match',
      asksFor('list_match', all) || copiedNames.list_match.length > 0,
    ),
    identity_match: useModuleThings(
      'identity_match',
      asksFor('identity_match', all) || copiedNames.identity_match.length > 0,
    ),
  };
  // The sentence under the name says them by name, so it waits until they are read (or refused).
  const askedKinds = NAMED_KINDS.filter((kind) => asksFor(kind, all));
  const namesUnread = askedKinds.some((kind) => moduleThings[kind].failed);
  const namesRead =
    namesUnread ||
    askedKinds.every((kind) => moduleThings[kind].hidden(namedIn(kind, all)) !== null);
  const thingNameOf = (id: string) => {
    for (const kind of askedKinds)
      for (const { read } of moduleThings[kind].modules) {
        const thing =
          read !== null && 'things' in read ? read.things.find((one) => one.id === id) : undefined;
        if (thing !== undefined) return thing.name;
      }
    return null;
  };
  const leftOut = NAMED_KINDS.map((kind) => ({
    kind,
    ids: copiedNames[kind].length === 0 ? [] : moduleThings[kind].hidden(copiedNames[kind]),
  }));
  const unreadKind = leftOut.find(({ ids }) => ids === null)?.kind;
  const copy =
    unreadKind === undefined
      ? withoutNamed(copied, new Set(leftOut.flatMap(({ ids }) => ids ?? [])))
      : null;
  const drawnKinds = new Map(moduleConditions.map((placed) => [placed.kind, placed.spec]));
  const kindName = (kind: FilterCondition['kind']) => moduleWords[kind]?.name ?? KIND_WORDS[kind];
  const kept = keptAsIs(all, new Set(drawnKinds.keys()));
  const read = placesOf(all);
  const places =
    placesHeld !== null && placesHeld.base === JSON.stringify(all)
      ? placesHeld.places
      : read.places;
  // A condition's zones are only those of the cameras picked (every camera's when none is).
  const pickedCameras = [...places.whole, ...Object.keys(places.zoned)];
  const zoneNames = [
    ...new Map(
      [...zonesByCamera.entries()]
        .filter(([cameraId]) => pickedCameras.length === 0 || pickedCameras.includes(cameraId))
        .flatMap(([, list]) => list.map((zone) => [zone.name.toLowerCase(), zone.name] as const)),
    ).values(),
  ].sort((one, other) => one.localeCompare(other));
  const kindOptions = useKindOptions(picks.kinds ?? NO_PICK);
  const listShown = (kind: ListKind) =>
    listsShown.has(kind) ||
    (kind === 'source' ? picks.sources !== undefined : picks.kinds !== undefined);
  const showList = (kind: ListKind, on: boolean) => {
    const next = new Set(listsShown);
    if (on) next.add(kind);
    else next.delete(kind);
    setListsShown(next);
  };

  const failed = (failure: unknown, control: 'save' | 'delete' = 'save') => {
    const fields = fieldErrorsOf(failure);
    if (fields.length > 0) {
      setErrors(errorsByPlace(fields));
      setFieldErrors(conditionFieldErrors(fields));
      refusals.fail(control, 'The filter', 'Some fields need a change.');
      return;
    }
    if (isFilterInUse(failure)) setInUse(true);
    else if (control === 'delete') {
      // Marked on the link for its time; refused for good, the link then goes.
      if (isRefusedForGood(failure)) setUndeletable(true);
      refusals.fail('delete', 'The filter', refusalWords(failure));
    } else refusals.fail('save', 'The filter', refusalWords(failure));
  };

  /** Writes the filter first, then my notifications (and who else it notifies). Whether all of it was saved. */
  const write = async (): Promise<boolean> => {
    const before = edits.now();
    setBusy(true);
    setErrors(new Map());
    setFieldErrors(new Map());
    refusals.succeed('save');
    setInUse(false);
    try {
      if (isNew) {
        // Made once: a refused notification keeps the editor on the new filter, its draft and the
        // mark on Save, and the next Save writes the rest to it (no second filter).
        let made = created;
        if (made === null)
          made = await api.createFilter({ name: name.trim(), visibility, conditions: draft });
        else if (
          made.name !== name.trim() ||
          made.visibility !== visibility ||
          made.conditions === null ||
          !sameConditions(draft, made.conditions)
        )
          // Changed since it was made: the filter first, or the change would be lost.
          made = await api.updateFilter(made.id, {
            name: name.trim(),
            ...(visibility !== made.visibility ? { visibility } : {}),
            conditions: draft,
          });
        if (made !== created) {
          setCreated(made);
          onChanged();
        }
        await then.save(made.id);
        // The page then shows the filter just made; not while the person leaves, nor over a change made
        // meanwhile, which the next Save writes to it.
        if (!gone.current && goingOn.current === null && edits.now() === before) onSavedAs(made);
        return true;
      }
      if (writable && filterDirty) {
        // Read first, as the server takes the last Save whatever was saved before it. Unread, the
        // Save itself says why.
        const now = await api
          .getFilter(filter.id)
          .catch((failure: unknown) => (isGone(failure) ? 'gone' : null));
        if (now === 'gone') {
          setMissing(true);
          onChanged();
          return false;
        }
        const newer = now !== null && versionOf(now) !== versionOf(filter) ? now : null;
        if (newer !== null && holds(stillMine(held, newer))) {
          setAnswered(newer);
          setElsewhere('said');
          setHeld((latest) => stillMine(latest, newer));
          if (stillMine(held, newer).conditions === null) setRound((was) => was + 1);
          onChanged();
          return false;
        }
        // A newer version that is what I made of it leaves nothing to write.
        const answer =
          newer ??
          (await api.updateFilter(filter.id, {
            name,
            ...(visibility !== filter.visibility ? { visibility } : {}),
            // Left out unless changed: the server keeps the stored ones, so a rename never
            // rewrites conditions this release cannot read, nor ones cut to what I may see. An older
            // filter's zones moved into the cameras when it opened go with any Save of the filter.
            ...((changed || moved) && !unreadable ? { conditions: draft } : {}),
          }));
        // The editor is on what was saved (Save off, no Discard), but for a change made meanwhile.
        setAnswered(answer);
        setHeld((latest) => (latest === held ? NOTHING_HELD : stillMine(latest, answer)));
        setElsewhere(null);
      }
      if (thenDirty) await then.save(filter.id);
      if (writable && filterDirty) onChanged();
      return true;
    } catch (failure) {
      if (failure instanceof ThenRefused)
        refusals.fail('save', 'The filter', 'Some fields need a change.');
      else failed(failure);
      return false;
    } finally {
      setBusy(false);
    }
  };

  const remove = () =>
    api.deleteFilter(filter.id).then(onDeleted, (failure: unknown) => {
      failed(failure, 'delete');
    });

  /** The filter as it is saved, in place of what the person changed of it. */
  const putBack = () => {
    setHeld(NOTHING_HELD);
    setElsewhere(null);
    setListsShown(NO_LISTS);
    setPlacesHeld(null);
    setErrors(new Map());
    setFieldErrors(new Map());
    // The cards' own state (Only or All except, a camera's "Some zones…") starts again too.
    setRound((was) => was + 1);
  };
  const discard = () => {
    putBack();
    then.discard();
  };

  // Conditions I may not write would be left behind by a Save of my notifications alone.
  const savesAll = writable || !filterDirty;
  /**
   * Asks about what is not saved. While all of it is being saved it goes on by itself once that
   * succeeded; asked again meanwhile (the browser's Back), the last way asked for is the one it takes.
   */
  const ask = (words: string, go: () => void) => {
    if (busy && savesAll) goingOn.current = go;
    setLeaving({ words, go });
  };

  /** Goes to another page, after a question while there is anything to save. */
  const leave = (words: string, go: () => void) => {
    if (dirty || busy) ask(words, go);
    else go();
  };
  // A new filter is all to be saved, yet nothing is lost with one that nobody touched. One whose
  // notifications were refused is made already, and they are still to be written.
  const touched = changed || renamed || (then.touched && !deleted) || created !== null;
  useEffect(() => {
    onTouched?.(touched);
    return () => onTouched?.(false);
  }, [touched, onTouched]);
  useImperativeHandle(ref, () => ({
    touched: () => touched || busy,
    leave: (way, go) => {
      if (touched || busy)
        ask(way === 'close' ? t('filters.leave.close') : t('filters.leave.page'), go);
      else go();
    },
  }));
  /** The one Save, and where it leads: on, once all of it is saved and nothing was changed since. */
  const save = async () => {
    const before = edits.now();
    const saved = await write();
    const go = goingOn.current;
    if (go === null) return;
    goingOn.current = null;
    // Changed since: what is not saved is asked about again.
    if (saved && edits.now() !== before) return;
    // Refused: the reason stands on Save, under the question.
    setLeaving(null);
    if (saved) go();
  };

  /** The 422s of the conditions a card holds, at its foot. */
  function conditionErrors(holds: (condition: FilterCondition) => boolean): ReactNode {
    const lines = all.flatMap((condition, index) => {
      const message = errors.get(index);
      return holds(condition) && message !== undefined ? [{ index, message }] : [];
    });
    return lines.length === 0
      ? undefined
      : lines.map((line) => (
          <p key={`error-${String(line.index)}`} role="alert" className={styles.filtersError}>
            {line.message}
          </p>
        ));
  }

  const putPick = (key: 'labels' | 'sources' | 'kinds', pick: RulePick) => {
    const next: FeedFilter = { ...picks, [key]: pick };
    set(withPicks(all, next, objectsOnly, ['label', 'source', 'kind']));
  };

  const removeCondition = (index: number) => {
    set(all.filter((_, at) => at !== index));
  };

  const zonePicker = (
    condition: Extract<FactCondition, { zones: unknown }>,
    put: (next: FactCondition) => void,
  ) => {
    const chosen = new Set(condition.zones.map((zone) => zone.name ?? zone.id ?? ''));
    return (
      <SettingRow kind="block" label="Zones" labelFor="group">
        {zoneNames.length === 0 ? (
          <EmptyState compact icon={Shapes}>
            No zones drawn
          </EmptyState>
        ) : (
          <CheckboxTree
            label={`${KIND_WORDS[condition.kind]}: zones`}
            items={zoneNames.map((zone) => ({ id: zone, label: zone, title: zone }))}
            checked={chosen}
            onChange={(next) => {
              const zones = [
                // Zones picked by id, or by a name no camera has now, stay as they were.
                ...condition.zones.filter(
                  (pick) => !zoneNames.includes(pick.name ?? pick.id ?? ''),
                ),
                ...zoneNames.filter((zone) => next.has(zone)).map((zone) => ({ name: zone })),
              ];
              put({ ...condition, zones });
            }}
          />
        )}
      </SettingRow>
    );
  };

  /** A stateful condition's own card: its rows, its (i) "Counted from when it was created." */
  const factGroup = (condition: FactCondition, index: number) => {
    const put = (next: FactCondition) => {
      set(all.map((one, at) => (at === index ? next : one)));
    };
    return (
      <SettingGroup
        key={`fact-${String(index)}`}
        title={KIND_WORDS[condition.kind]}
        info={
          condition.kind === 'first_step'
            ? `${FIRST_STEP_INFO} ${COUNTED_FROM_CREATION}`
            : COUNTED_FROM_CREATION
        }
        action={removeButton(KIND_WORDS[condition.kind], () => {
          removeCondition(index);
        })}
      >
        {condition.kind === 'dwell' && (
          <>
            {zonePicker(condition, put)}
            <SettingRow
              kind="choice"
              summary={formatDuration(condition.seconds)}
              label="Stays at least"
              labelFor="group"
            >
              <DurationField
                label="Stays at least"
                hideLabel
                min={1}
                max={DWELL_MAX_S}
                disabled={!writable}
                seconds={condition.seconds}
                onChange={(seconds) => {
                  put({ ...condition, seconds: seconds ?? 0 });
                }}
              />
            </SettingRow>
          </>
        )}
        {condition.kind === 'count' && (
          <>
            {zonePicker(condition, put)}
            <SettingRow label="At least">
              {(ids) => (
                <NumberField
                  id={ids.controlId}
                  externalLabel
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
              )}
            </SettingRow>
          </>
        )}
        {condition.kind === 'line' && (
          <>
            <SettingRow label="Lines, by name">
              {(ids) => (
                <TextInput
                  id={ids.controlId}
                  label="Lines, by name"
                  hideLabel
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
              )}
            </SettingRow>
            <SettingRow
              kind="choice"
              summary={
                DIRECTION_OPTIONS.find((option) => option.value === (condition.direction ?? ''))
                  ?.label ?? ''
              }
              label="Direction"
              info={DIRECTION_INFO}
            >
              {(ids) => (
                <Select
                  id={ids.controlId}
                  label="Direction"
                  hideLabel
                  options={DIRECTION_OPTIONS}
                  value={condition.direction ?? ''}
                  onChange={(event) => {
                    const next = { ...condition };
                    if (event.target.value === '') delete next.direction;
                    else next.direction = event.target.value as 'a_to_b' | 'b_to_a';
                    put(next);
                  }}
                />
              )}
            </SettingRow>
          </>
        )}
        {conditionErrors((one) => one === condition)}
      </SettingGroup>
    );
  };

  /** "Remove" on a card's title line: a text link, named with the card. */
  function removeButton(title: string, onRemove: () => void) {
    return writable ? (
      <Button variant="link" aria-label={`Remove ${title}`} onClick={onRemove}>
        Remove
      </Button>
    ) : undefined;
  }

  const used = new Set(all.map((condition) => condition.kind));
  const toAdd = [
    ...(listShown('source') ? [] : [{ value: 'source', label: 'Sources' }]),
    ...(listShown('kind') || kindOptions.length === 0
      ? []
      : [{ value: 'kind', label: 'Event types' }]),
    ...ADDABLE_FACTS.filter((kind) => !used.has(kind)).map((kind) => ({
      value: kind,
      label: KIND_WORDS[kind],
    })),
    ...(time === null ? [{ value: 'time', label: 'Schedule' }] : []),
    // A module's kinds may be added again (a top colour and a bottom colour), but for one a filter
    // takes once.
    ...moduleConditions
      .filter(
        (placed) => placed.spec.once !== true || !used.has(placed.kind as FilterCondition['kind']),
      )
      .map((placed) => ({
        value: `${MODULE_KIND}${placed.kind}`,
        label: kindName(placed.kind as FilterCondition['kind']),
      })),
  ];
  const add = (value: string) => {
    const moduleKind = value.startsWith(MODULE_KIND)
      ? drawnKinds.get(value.slice(MODULE_KIND.length))
      : undefined;
    if (moduleKind !== undefined) set([...all, moduleKind.create()]);
    else if (value === 'source' || value === 'kind') showList(value, true);
    else if (value === 'time') set(withTime(all, [...ALL_WEEK]));
    else set([...all, newFact(value as FactKind)]);
  };

  const putPlaces = (next: Places) => {
    setPlacesHeld({ base: JSON.stringify(set(withPlaces(all, next))), places: next });
  };
  const pickedCount = places.whole.length + Object.keys(places.zoned).length;
  const hiddenNotes = all.flatMap((condition, index) => {
    const words = hiddenWords(condition);
    return words === null ? [] : [{ index, text: `${KIND_WORDS[condition.kind]}: ${words}.` }];
  });

  const where = (
    <Section title="Where">
      <SettingGroup
        title="Cameras"
        info={CAMERAS_TIP}
        titleAfter={
          <span className={styles.filtersCombine}>
            {pickedCount === 0 ? 'Any' : 'Any of these'}
          </span>
        }
      >
        <CameraPlaces
          key={`places-${filter.id}-${String(round)}`}
          onDrawZones={(cameraId) => {
            leave(t('filters.leave.zones'), () => {
              drawZonesOn(cameraId);
            });
          }}
          cameras={cameras}
          zones={zonesByCamera}
          value={places}
          admin={isAdmin}
          onChange={putPlaces}
        />
        {/* While a PTZ camera is turned its zones count as its whole picture, unless this says so. */}
        {(Object.keys(places.zoned).length > 0 || places.silentWhileTurned === true) && (
          <SettingRow
            label={t('filterWhere.turnedSilent')}
            info={t('filterWhere.turnedSilentInfo')}
          >
            {(ids) => (
              <Switch
                id={ids.controlId}
                label={t('filterWhere.turnedSilent')}
                hideLabel
                checked={places.silentWhileTurned === true}
                onChange={(on) => {
                  putPlaces({ ...places, silentWhileTurned: on });
                }}
              />
            )}
          </SettingRow>
        )}
        {/* Groups saved without the object condition get it with an edit of Where: said once. */}
        {placesWithoutLabel(opened.all) && placesCarryLabel(all) && (
          <SettingNote>{t('filterWhere.sameObjectAdded')}</SettingNote>
        )}
        {hiddenNotes
          .filter((note) => {
            const one = all[note.index];
            return one !== undefined && (one.kind === 'camera' || isPlacesGroup(one));
          })
          .map((note) => (
            <SettingNote key={`hidden-${String(note.index)}`}>
              {note.text} They are kept.
            </SettingNote>
          ))}
        {conditionErrors(
          (condition) =>
            condition.kind === 'camera' || condition.kind === 'zone' || isPlacesGroup(condition),
        )}
      </SettingGroup>
    </Section>
  );

  // The list a module's filter was made with is its reason to be: its box is locked and its card
  // stays. Until it is known which one that is, none of the filter's lists can be taken off.
  const ownList = ofModule === null ? null : moduleThings.list_match.ownOf(filter.id);
  const ownOf = (condition: FilterCondition) =>
    ofModule !== null &&
    condition.kind === 'list_match' &&
    (ownList === null || condition.lists.includes(ownList))
      ? { id: ownList }
      : undefined;
  const scheduleAt = all.findIndex((condition) => condition.kind === 'time');
  const what = (
    <Section title="What">
      <ObjectsGroup
        key={`objects-${filter.id}-${String(round)}`}
        pick={picks.labels ?? NO_PICK}
        objectsOnly={objectsOnly}
        leastScore={leastScore}
        moving={places.moving}
        onMoving={(on) => {
          putPlaces({ ...places, moving: on });
        }}
        info={sameObjectHint(all) ?? undefined}
        onPick={(pick) => {
          const next: FeedFilter = { ...picks, labels: pick };
          const any = pick.include.length > 0 || pick.leaveOut.length > 0;
          set(withPicks(all, next, objectsOnly || any, ['label']));
        }}
        onObjectsOnly={(on) => {
          set(on ? withLeastScore(all, null) : all.filter((one) => one.kind !== 'label'));
        }}
        onLeastScore={(percent) => {
          set(withLeastScore(all, percent));
        }}
        error={conditionErrors((condition) => condition.kind === 'label')}
      />
      {listShown('source') && (
        <PickGroup
          key={`sources-${filter.id}-${String(round)}`}
          title="Sources"
          allWords="All sources"
          pick={picks.sources ?? NO_PICK}
          options={sourcesOffered(detecting, picks.sources ?? NO_PICK).map((source) => ({
            value: source,
            label: sourceName(t, source),
          }))}
          onChange={(pick) => {
            putPick('sources', pick);
          }}
          onRemove={
            writable
              ? () => {
                  showList('source', false);
                  putPick('sources', NO_PICK);
                }
              : undefined
          }
          error={conditionErrors((condition) => condition.kind === 'source')}
          note={
            !detecting && (picks.sources ?? NO_PICK).include.includes(DETECTOR_SOURCE)
              ? t('detectionModule.sourceOff')
              : undefined
          }
        />
      )}
      {listShown('kind') && (
        <PickGroup
          key={`kinds-${filter.id}-${String(round)}`}
          title="Event types"
          allWords="All event types"
          pick={picks.kinds ?? NO_PICK}
          options={kindOptions}
          onChange={(pick) => {
            putPick('kinds', pick);
          }}
          onRemove={
            writable
              ? () => {
                  showList('kind', false);
                  putPick('kinds', NO_PICK);
                }
              : undefined
          }
          error={conditionErrors((condition) => condition.kind === 'kind')}
        />
      )}
      {/* "Moving" is the Objects card's switch; one it cannot show is kept as it is. */}
      {all.map((condition, index) =>
        isFact(condition) && condition.kind !== 'moving' ? factGroup(condition, index) : null,
      )}
      {/* A module's cards draw in its own words, read as its catalog arrives. */}
      <Suspense fallback={null}>
        <ModuleThingsContext value={moduleThings}>
          {all.map((condition, index) => {
            const spec = drawnKinds.get(condition.kind);
            if (spec === undefined) return null;
            const { Card } = spec;
            const own = ownOf(condition);
            return (
              <Card
                key={`module-${String(index)}`}
                condition={condition}
                writable={writable}
                own={own}
                onChange={(next) => {
                  set(all.map((one, at) => (at === index ? next : one)));
                }}
                onLeave={(route) => {
                  leave(t('filters.leave.page'), () => {
                    navigate(route, { force: true });
                  });
                }}
                action={
                  own !== undefined
                    ? undefined
                    : removeButton(kindName(condition.kind), () => {
                        removeCondition(index);
                      })
                }
                error={fieldErrors.get(index)}
              />
            );
          })}
        </ModuleThingsContext>
      </Suspense>
      {time !== null && (
        <SettingGroup
          title="Schedule"
          info="Only events at these times count."
          action={removeButton('Schedule', () => {
            set(withTime(all, null));
          })}
        >
          <WeekScheduleField
            value={time}
            onChange={(days) => {
              set(withTime(all, days));
            }}
          />
          {scheduleAt >= 0 && conditionErrors((condition) => condition.kind === 'time')}
        </SettingGroup>
      )}
      <ModeGroup
        modes={modes}
        onChange={(next) => {
          set(withModes(all, next));
        }}
        error={conditionErrors((condition) => condition.kind === 'mode')}
      />
      {hiddenNotes
        .filter((note) => {
          const one = all[note.index];
          return one !== undefined && one.kind !== 'camera' && !isPlacesGroup(one);
        })
        .map((note) => (
          <SettingNote key={`hidden-${String(note.index)}`}>{note.text} They are kept.</SettingNote>
        ))}
      {kept.length > 0 && (
        <SettingNote>
          Kept as it is, saved unchanged:{' '}
          {kept.map((index) => kindName((all[index] as FilterCondition).kind)).join(', ')}
        </SettingNote>
      )}
      {errors.get('conditions') !== undefined && (
        <p role="alert" className={styles.filtersError}>
          {errors.get('conditions')}
        </p>
      )}
      {writable && toAdd.length > 0 && (
        <div className={styles.filtersAddRow}>
          <MenuButton
            text
            label="Add condition"
            menuLabel="Conditions to add"
            align="start"
            options={toAdd}
            onChoose={add}
          />
        </div>
      )}
    </Section>
  );

  const thenSection = (
    <Section title="Then">
      <NotifyMeGroup
        then={then}
        lists={asksFor('list_match', all)}
        names={asksFor('identity_match', all)}
        onLeave={(go) => {
          leave(t('filters.leave.page'), go);
        }}
      />
      {isAdmin && writable && visibility === 'public' && <NotifyOthersGroup then={then} />}
      {isAdmin && !isNew && filter.visibility === 'public' && filter.builtIn === null && (
        <FilterRules
          filter={filter}
          cameras={cameras}
          onUrgency={(urgency) => {
            then.mine.setUrgency(filter.id, urgency);
            onChanged();
          }}
        />
      )}
    </Section>
  );

  /** Save as copy: in the foot, and beside the words where it is the one way to keep the changes. */
  const copyButton = (variant: 'link' | 'secondary') => (
    <Button
      variant={variant}
      className={variant === 'link' ? undefined : styles.filtersCopyLink}
      disabled={busy || unreadable || cut || copy === null}
      onClick={() => {
        setSavingAs(true);
      }}
    >
      Save as copy
    </Button>
  );

  const visibilityWords = visibility === 'public' ? 'Everyone' : 'Only me';
  const head = (
    <div className={styles.filtersEditorHead}>
      {/* F5b: how the filter came to be, when it says something ("Rule limit removed: …"). */}
      {filter.note !== undefined && filter.note !== null && filter.note !== '' && (
        <SettingNote>{filter.note}</SettingNote>
      )}
      <div className={styles.filtersTitleRow}>
        {writable && ofModule === null ? (
          <TextInput
            label="Name"
            hideLabel
            className={styles.filtersTitleInput}
            value={name}
            maxLength={FILTER_NAME_MAX}
            error={errors.get('name')}
            onChange={(event) => {
              change({ name: event.target.value });
            }}
          />
        ) : (
          <h3 className={styles.filtersTitle}>{filter.name}</h3>
        )}
        {writable && isAdmin ? (
          // A property of the filter on its title line, quiet.
          <Select
            label="Who sees it"
            hideLabel
            variant="quiet"
            leadingIcon={visibility === 'public' ? Users : Lock}
            className={styles.filtersVisibility}
            invalid={errors.get('visibility') !== undefined}
            options={[
              // A public filter stays public: others may have placed it, subscribed or ruled on it.
              { value: 'private', label: 'Only me', disabled: filter.visibility === 'public' },
              { value: 'public', label: 'Everyone' },
            ]}
            value={visibility}
            onChange={(event) => {
              const next = event.target.value as FilterVisibility;
              if (filter.visibility === 'public' && next === 'private') return;
              change({ visibility: next });
            }}
          />
        ) : (
          <span className={styles.filtersVisibilityWords}>
            <Icon icon={visibility === 'public' ? Users : Lock} size="sm" />
            {visibilityWords}
          </span>
        )}
      </div>
      {errors.get('visibility') !== undefined && (
        <p role="alert" className={styles.filtersError}>
          {errors.get('visibility')}
        </p>
      )}
      <FilterSentence
        all={unreadable ? null : all}
        ready={namesRead && then.telling.read}
        notifies={then.telling.tells}
        cameraName={cameraNameOf}
        zoneName={(id) => zonesById.get(id)?.name ?? null}
        thingName={thingNameOf}
        unread={namesUnread}
        moduleWords={moduleWords}
        wide={wide}
      />
      <PreviewStrip
        state={preview}
        cameraName={cameraNameOf}
        compact
        onOpen={() => {
          setPreviewOpen(true);
        }}
      />
      {ofModule !== null && <ModuleFilterNote module={ofModule} />}
      {filter.builtIn !== null && (
        <Callout tone="info">
          A built-in list: it cannot be changed or deleted. Change the conditions and save them as a
          filter of your own.
        </Callout>
      )}
    </div>
  );

  return (
    <div
      className={styles.filtersEditor}
      aria-label={`${filter.name}: conditions`}
      role="region"
      data-wide={wide || undefined}
      data-place={place}
    >
      {head}
      {/* A column, not a settings page: each row's label at the left, its control at the right end. */}
      <CompactRows value>
        <Groups>
          {unreadable ? (
            <Callout tone="info">This filter uses conditions this screen can&apos;t edit.</Callout>
          ) : (
            <>
              {where}
              {what}
            </>
          )}
          {!deleted && thenSection}
        </Groups>
      </CompactRows>
      <div className={styles.filtersEditorFoot}>
        {cut && (
          <SettingNote>
            A copy can&apos;t take the cameras you can&apos;t see: ask an administrator.
          </SettingNote>
        )}
        {!isNew && !cut && unreadKind === undefined && copy === null && (
          <SettingNote>{t('filters.copy.none')}</SettingNote>
        )}
        {!isNew && !cut && unreadKind !== undefined && moduleThings[unreadKind].failed && (
          <SettingNote>
            {namedWords(t, unreadKind).copyUnread}{' '}
            <Button variant="link" onClick={moduleThings[unreadKind].readAgain}>
              {t('filters.tryAgain')}
            </Button>
          </SettingNote>
        )}
        {inUse && (
          <p role="status" className={styles.filtersNote}>
            <strong>{SWITCH_OVER_WORDS}.</strong> {SWITCH_OVER_DETAIL}
          </p>
        )}
        {refusals.announcer}
        {/* In the foot, which is always in sight: Save beside it is what it is about. */}
        <div role="status" className={styles.filtersElsewhere}>
          {deleted || (elsewhere !== null && !writable && filterDirty) ? (
            <Callout tone="warning" action={copyButton('link')}>
              {t(deleted ? 'filters.elsewhere.deleted' : 'filters.elsewhere.notMine')}
              {held.name !== null && ` ${t('filters.elsewhere.copyName', { name: held.name })}`}
            </Callout>
          ) : elsewhere === 'said' && filterDirty ? (
            <Callout
              tone="warning"
              action={
                <ActionLinks>
                  <Button
                    variant="link"
                    disabled={busy}
                    onClick={() => {
                      setElsewhere('kept');
                    }}
                  >
                    {t('filters.elsewhere.keep')}
                  </Button>
                  <Button variant="link" disabled={busy} onClick={putBack}>
                    {t('filters.elsewhere.take')}
                  </Button>
                </ActionLinks>
              }
            >
              {t('filters.elsewhere.words')}
            </Callout>
          ) : (
            elsewhere === 'kept' &&
            filterDirty && <SettingNote>{t('filters.elsewhere.kept')}</SettingNote>
          )}
        </div>
        <div
          className={styles.filtersFooter}
          role="group"
          aria-label="Save"
          // Save beside Discard: a phone has no room for Save as copy too until the edit is settled.
          // Where the conditions cannot be saved (a built-in), Save as copy is the way to keep them.
          data-saving={(dirty && (writable || !filterDirty)) || undefined}
        >
          {/* Only where I may delete it (a built-in and a module's never; a public filter an administrator's). */}
          {writable &&
            !isNew &&
            filter.builtIn === null &&
            ofModule === null &&
            (!undeletable || refusals.of('delete') !== null) && (
              <ConfirmAction
                label="Delete filter"
                title={`Delete ${filter.name}?`}
                confirmLabel="Delete"
                destructive
                layer={place}
                disabled={busy || undeletable}
                saveFailure={refusals.of('delete')}
                onConfirm={remove}
              >
                The filter goes, with its subscriptions and rules. The events stay.
              </ConfirmAction>
            )}
          <div className={styles.filtersFooterMain}>
            {dirty && !isNew && (
              <Button disabled={busy} onClick={discard}>
                Discard
              </Button>
            )}
            {!isNew && copyButton('secondary')}
            {/* Save states live on the button: off with nothing to save, busy
              while saving, never a status line. */}
            <Button
              variant="primary"
              disabled={!saveable}
              title={tooMany ? t('filterWhere.tooMany', { max: FILTER_CONDITIONS_MAX }) : undefined}
              busy={busy}
              saveFailure={refusals.of('save')}
              onClick={() => {
                void save();
              }}
            >
              Save
            </Button>
          </div>
        </div>
      </div>

      {previewOpen && (
        <Modal
          key={place}
          title="Matches in the last 24 h"
          onClose={() => {
            setPreviewOpen(false);
          }}
        >
          <PreviewStrip state={preview} cameraName={cameraNameOf} />
        </Modal>
      )}
      {/* A dialog over the editor opens anew with the editor's place: one left open would lie under the
          dialog the editor now stands in, out of reach. What it holds is kept here. */}
      {leaving !== null && (
        <LeaveFilter
          key={place}
          words={leaving.words}
          saving={busy}
          onSave={
            saveable && savesAll
              ? () => {
                  goingOn.current = leaving.go;
                  void save();
                }
              : null
          }
          onDiscard={() => {
            const { go } = leaving;
            goingOn.current = null;
            setLeaving(null);
            discard();
            go();
          }}
          onStay={() => {
            goingOn.current = null;
            setLeaving(null);
          }}
        />
      )}
      {savingAs && copy !== null && (
        <SaveAsDialog
          place={place}
          conditions={copy}
          // The name I typed for a filter I may no longer name, or the one a deleted filter had.
          name={held.name ?? (deleted ? filter.name : '')}
          leftOut={leftOut.map(({ kind, ids }) => ({ kind, count: ids?.length ?? 0 }))}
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
    </div>
  );
}

interface FoundZones {
  byId: ReadonlyMap<string, { name: string; cameraId: string }>;
  byCamera: ReadonlyMap<string, readonly Zone[]>;
  /** Every camera's zones were read: an older filter's zones are moved only then, never on a part. */
  complete: boolean;
}

/** Each camera's zones (drawn zones only), read once per list of cameras. */
export function useZones(cameras: readonly SheetCamera[]): FoundZones {
  const api = useApi();
  const [found, setFound] = useState<FoundZones>({
    byId: new Map(),
    byCamera: new Map(),
    complete: false,
  });
  const key = cameras.map((camera) => camera.id).join(',');
  useEffect(() => {
    let live = true;
    const ids = key === '' ? [] : key.split(',');
    void Promise.all(
      ids.map((id) =>
        api.getZones(id).then(
          (list) =>
            list.filter((zone) => zone.kind === 'zone').map((zone) => ({ ...zone, cameraId: id })),
          () => null,
        ),
      ),
    ).then((read) => {
      if (!live) return;
      const lists = read.map((list) => list ?? []);
      const byId = new Map<string, { name: string; cameraId: string }>();
      for (const zone of lists.flat())
        byId.set(zone.id, { name: zone.name, cameraId: zone.cameraId });
      const byCamera = new Map<string, Zone[]>();
      for (const zone of lists.flat())
        byCamera.set(zone.cameraId, [...(byCamera.get(zone.cameraId) ?? []), zone]);
      setFound({ byId, byCamera, complete: read.every((list) => list !== null) });
    });
    return () => {
      live = false;
    };
  }, [api, key]);
  return found;
}

/** "Save as copy": a name (and, for an administrator, who sees it); the 422s at their fields. */
function SaveAsDialog({
  place,
  conditions,
  name: startName,
  leftOut,
  admin,
  onCancel,
  onSaved,
}: {
  place: EditorPlaceName;
  conditions: FilterConditions;
  /** What the name field starts as. */
  name: string;
  /** How many lists, and people or things, I am not shown the copy goes without. */
  leftOut: readonly { kind: NamedKind; count: number }[];
  admin: boolean;
  onCancel: () => void;
  onSaved: (filter: SavedFilter) => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [name, setName] = useState(startName);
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
    <Modal key={place} title="Save as copy" onClose={onCancel} compact>
      <form onSubmit={submit} className={styles.filtersForm}>
        <SavingFields busy={saving}>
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
        </SavingFields>
        {[...errors]
          .filter(([place]) => place !== 'name')
          .map(([place, message]) => (
            <p key={String(place)} role="alert" className={styles.filtersError}>
              {message}
            </p>
          ))}
        {leftOut.map(({ kind, count }) =>
          count === 0 ? null : (
            <SettingNote key={kind}>{namedWords(t, kind).leftOut(count)}</SettingNote>
          ),
        )}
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
