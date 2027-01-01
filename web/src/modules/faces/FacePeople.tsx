import { ChevronLeft, Plus, Upload } from 'lucide-react';
import { useCallback, useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError, type ApiClient } from '../../api/client';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import {
  PROBLEM_FACE_NOT_PERSON,
  PROBLEM_FACE_SPLIT_FROM,
  type FaceIdentity,
  type FaceIdentitySummary,
  type FaceList,
  type FacePhotoCheck,
  type FaceSeen,
  type FaceSighting,
  type FaceSightingsQuery,
} from '../../api/types';
import { ActionLinks } from '../../components/ActionLinks';
import { Button } from '../../components/Button';
import { Checkbox } from '../../components/Checkbox';
import { CheckboxTree } from '../../components/CheckboxTree';
import { ConfirmAction } from '../../components/ConfirmDialog';
import { CountBars } from '../../components/CountBars';
import { EmptyState } from '../../components/EmptyState';
import { Icon } from '../../components/Icon';
import { InfoTip } from '../../components/InfoTip';
import { LoadFailure } from '../../components/LoadFailure';
import { MenuButton } from '../../components/MenuButton';
import { Modal, ModalActions } from '../../components/Modal';
import { useSaveFailures } from '../../components/saveFailure';
import { SavingFields } from '../../components/SavingFields';
import { SearchField } from '../../components/SearchField';
import { Select } from '../../components/Select';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { TextInput } from '../../components/TextInput';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { KIND_ICONS } from '../../events/EventGlyph';
import { leadInOf, playFromMs } from '../../events/playFrom';
import { NamedFilterAction } from '../../filters/NamedFilterAction';
import { ErrorAlert } from '../../screens/ErrorAlert';
import { describeError } from '../../screens/errors';
import { liveHref } from '../../screens/liveAddress';
import { useCameraNames } from '../../screens/settings/useCameraNames';
import { formatClock, formatDate, formatDateTime } from '../../time/boxTime';
import { useFacesAccess } from './access';
import { FacePhotoDialog, FacePhotoPicker } from './FacePhoto';
import { FaceActions, putBackRow, sightingNow } from './corrections';
import {
  FacePicture,
  fieldRefusal,
  NameDialog,
  reasonOf,
  sampleRefusalWords,
  unfitWords,
} from './parts';
import { useSightingOf } from './sightingsOf';
import { WhoIsThisButton } from './WhoIsThis';
import styles from './people.module.css';

/** The most samples one person keeps; a merge past it drops the lowest quality. */
const MOST_SAMPLES = 20;
/** The hours of the activity strip. */
const DAY_HOURS = 24;
const HOUR_MS = 3_600_000;
/** The most pages one read follows: a person filter is applied after Bullseye's bounded scan, so a page may come back short. */
const MOST_PAGES = 10;
/** The sightings a person's grid shows before Show more. */
const GRID_PAGE = 24;

/**
 * "Merge into…": the person is merged into one picked from the other people the
 * user is shown, and goes. People of the same name are told apart by their samples; once one is
 * picked the dialog names both and says what happens. Merge is busy on itself, carries a refusal and
 * closes the dialog on success.
 */
function MergeDialog({
  person,
  others,
  onMerged,
  onClose,
}: {
  person: FaceIdentitySummary;
  others: FaceIdentitySummary[];
  onMerged: () => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [picked, setPicked] = useState(others[0]?.id ?? '');
  const [busy, setBusy] = useState(false);
  const failures = useSaveFailures();
  const title = t('faces.mergeTitle', { name: person.name });
  const into = others.find((one) => one.id === picked);

  async function merge() {
    if (busy || !into) return;
    failures.succeed('merge');
    setBusy(true);
    try {
      await api.mergeFaceIdentity(into.id, { from: person.id, confirm: person.name || person.id });
      onMerged();
    } catch (refused) {
      setBusy(false);
      failures.fail('merge', t('faces.merge'), reasonOf(refused));
    }
  }

  return (
    <Modal title={title} onClose={onClose} compact>
      <form
        className={styles.form}
        aria-label={title}
        onSubmit={(event) => {
          event.preventDefault();
          void merge();
        }}
      >
        <SavingFields busy={busy}>
          {others.length === 0 ? (
            <p className={styles.hint}>{t('faces.noOneToMerge')}</p>
          ) : (
            <>
              <Select
                label={t('faces.person')}
                options={others.map((one) => ({
                  value: one.id,
                  label: t('faces.mergeOption', { name: one.name, count: one.sampleCount }),
                }))}
                value={picked}
                onChange={(event) => {
                  setPicked(event.target.value);
                }}
              />
              {into && (
                <p className={styles.hint}>
                  {t('faces.mergeWhat', {
                    from: person.name,
                    fromCount: person.sampleCount,
                    into: into.name,
                    intoCount: into.sampleCount,
                  })}{' '}
                  {person.sampleCount + into.sampleCount > MOST_SAMPLES &&
                    `${t('faces.mergeDropped', {
                      most: MOST_SAMPLES,
                      count: person.sampleCount + into.sampleCount - MOST_SAMPLES,
                    })} `}
                  {t('faces.mergeUndo')}
                </p>
              )}
            </>
          )}
        </SavingFields>
        {failures.announcer}
        <ModalActions>
          <Button block onClick={onClose}>
            {t('faces.cancel')}
          </Button>
          <Button
            block
            variant="destructive"
            type="submit"
            disabled={!into}
            busy={busy}
            saveFailure={failures.of('merge')}
          >
            {t('faces.merge')}
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

/** Every sighting a query finds, page by page up to `most` items or `MOST_PAGES` pages, and the cursor left. */
async function readSightings(
  api: ApiClient,
  query: FaceSightingsQuery,
  most: number,
): Promise<{ items: FaceSighting[]; next: string | null }> {
  const items: FaceSighting[] = [];
  let cursor: string | undefined = query.cursor;
  for (let page = 0; page < MOST_PAGES; page++) {
    const found = await api.listFaceSightings({
      ...query,
      ...(cursor === undefined ? {} : { cursor }),
    });
    items.push(...found.items);
    if (found.next === null) return { items, next: null };
    cursor = found.next;
    if (items.length >= most) break;
  }
  return { items, next: cursor ?? null };
}

/** When a person was last seen, short: the time today, else the day. */
function lastSeenWords(at: string): string {
  const when = new Date(at);
  return when.toDateString() === new Date().toDateString() ? formatClock(when) : formatDate(when);
}

/** A person's last day: the count of each hour, oldest first, and when the first hour starts. */
interface LastDay {
  counts: number[];
  start: number;
}

/**
 * The person's last 24 hours (owner's mockup): the faces that named them, counted an hour a bar,
 * from their sightings; null while read. A read that fails draws nothing, the card says the rest.
 */
function useLastDay(identityId: string, round: number): LastDay | null {
  const api = useApi();
  const [hours, setHours] = useState<LastDay | null>(null);
  useEffect(() => {
    let alive = true;
    const end = Date.now();
    const start = end - DAY_HOURS * HOUR_MS;
    readSightings(
      api,
      { identity: identityId, from: new Date(start).toISOString() },
      Number.POSITIVE_INFINITY,
    ).then(
      ({ items }) => {
        if (!alive) return;
        const counts = Array.from({ length: DAY_HOURS }, () => 0);
        for (const one of items) {
          const hour = Math.floor((Date.parse(one.at) - start) / HOUR_MS);
          if (hour >= 0 && hour < DAY_HOURS) counts[hour] = (counts[hour] ?? 0) + 1;
        }
        setHours({ counts, start });
      },
      () => {
        if (alive) setHours(null);
      },
    );
    return () => {
      alive = false;
    };
  }, [api, identityId, round]);
  return hours;
}

/**
 * The open person with their samples, read again after every change; null while read or when the
 * read fails. Shared by the card (the samples) and Seen N times (which sightings are samples).
 */
function usePersonDetail(
  person: FaceIdentitySummary | undefined,
  round: number,
): FaceIdentity | null {
  const api = useApi();
  const [detail, setDetail] = useState<FaceIdentity | null>(null);
  const id = person?.id;
  const sampleCount = person?.sampleCount;
  useEffect(() => {
    if (id === undefined) return;
    let alive = true;
    api.getFaceIdentity(id).then(
      (found) => {
        if (alive) setDetail(found);
      },
      () => {
        if (alive) setDetail(null);
      },
    );
    return () => {
      alive = false;
    };
  }, [api, id, sampleCount, round]);
  return detail?.id === id ? detail : null;
}

/**
 * The People tab's list: a dense row per person, their best face, the
 * name, how often they were seen and when last, on the cameras the user may watch; the person open
 * is marked. Search narrows it by name.
 */
function PeopleList({
  people,
  seen,
  open,
  onOpen,
}: {
  people: FaceIdentitySummary[];
  seen: ReadonlyMap<string, FaceSeen>;
  open: string | null;
  onOpen: (id: string) => void;
}) {
  const { t } = useTranslation('core');
  return (
    <div className={styles.table}>
      <div className={styles.columns} aria-hidden="true">
        <span />
        <span>{t('faces.name')}</span>
        <span className={styles.number}>{t('faces.seenColumn')}</span>
        <span>{t('faces.lastSeenColumn')}</span>
      </div>
      <ul className={styles.rows} aria-label={t('faces.peopleTab')}>
        {people.map((person) => {
          const one = seen.get(person.id);
          return (
            <li key={person.id}>
              <button
                type="button"
                className={styles.row}
                aria-current={person.id === open || undefined}
                onClick={() => {
                  onOpen(person.id);
                }}
              >
                <span className={styles.avatar} aria-hidden="true">
                  <FacePicture url={person.cropUrl} who={person.name} when="" />
                </span>
                <span className={styles.rowName}>{person.name}</span>
                <span className={styles.number}>{one?.count ?? 0}</span>
                <span className={styles.muted}>
                  {one === undefined ? t('faces.notSeen') : lastSeenWords(one.lastAt)}
                </span>
              </button>
            </li>
          );
        })}
      </ul>
    </div>
  );
}

/**
 * A manager's Add as sample on one tile of "Can be a sample": over the face
 * under the pointer or the keyboard, and in the tile's "⋯" (`FaceActions`). No confirm, it is the
 * same person; busy on the button while Bullseye answers, a refusal marked on it in Bullseye's
 * words. A face that is a sample already has the action disabled and a muted line that says so.
 */
function useAddAsSample(
  person: FaceIdentitySummary,
  sighting: FaceSighting,
  refusal: string | null,
  onAdded: () => void,
) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [busy, setBusy] = useState(false);
  // Bullseye's question before the add, as the picker asks it (a face split off from the person
  // earlier, or said not to be them, perhaps in another tab), with the answers given so far.
  const [question, setQuestion] = useState<{
    text: string;
    confirmed: { confirmSplit?: true; confirmNotPerson?: true };
  } | null>(null);
  const failures = useSaveFailures();
  const label = t('faces.addAsSample');

  async function add(confirmed: { confirmSplit?: true; confirmNotPerson?: true } = {}) {
    if (busy || refusal !== null) return;
    setBusy(true);
    failures.succeed('add');
    try {
      await api.addFaceSample(person.id, { sightingId: sighting.id, ...confirmed });
      setQuestion(null);
      onAdded();
    } catch (refused) {
      const problem = refused instanceof ApiError ? refused.problem : undefined;
      if (problem?.type === PROBLEM_FACE_SPLIT_FROM && confirmed.confirmSplit !== true) {
        setQuestion({
          text: t('faces.splitFromAsk', { name: problem.splitFrom?.name ?? person.name }),
          confirmed: { ...confirmed, confirmSplit: true },
        });
      } else if (problem?.type === PROBLEM_FACE_NOT_PERSON && confirmed.confirmNotPerson !== true) {
        setQuestion({
          text: t('faces.notPersonAsk', { name: problem.notPerson?.name ?? person.name }),
          confirmed: { ...confirmed, confirmNotPerson: true },
        });
      } else {
        failures.fail('add', label, reasonOf(refused));
      }
    } finally {
      setBusy(false);
    }
  }

  const asking =
    question === null ? null : (
      <Modal
        title={label}
        onClose={() => {
          setQuestion(null);
        }}
        compact
      >
        <p className={styles.hint}>{question.text}</p>
        <ModalActions>
          <Button
            block
            onClick={() => {
              setQuestion(null);
            }}
          >
            {t('faces.goBack')}
          </Button>
          <Button
            block
            variant="primary"
            busy={busy}
            saveFailure={failures.of('add')}
            onClick={() => void add(question.confirmed)}
          >
            {t('faces.addAnyway')}
          </Button>
        </ModalActions>
      </Modal>
    );

  return {
    add: () => add(),
    busy,
    label,
    failure: failures.of('add'),
    announcer: failures.announcer,
    asking,
  };
}

/**
 * One tile of Seen N times: the face, a link that plays its moment, the camera and the time. In
 * "Can be a sample" a manager's Add as sample sits over the face; in "Too small or unclear" an
 * (i) says why it cannot be one ("Too small: 70 px", "Turned away", "Face unclear"). A manager's
 * "⋯" holds Add as sample (where it can be one), Not <name> and Move to….
 */
function SightingTile({
  person,
  sighting,
  fit,
  sampled,
  onAdded,
  onChanged,
}: {
  person: FaceIdentitySummary;
  sighting: FaceSighting;
  /** In "Can be a sample". */
  fit: boolean;
  /** Whether it is one of the person's samples already; null while read. */
  sampled: boolean | null;
  onAdded: () => void;
  onChanged: (answer?: FaceSighting | null, failed?: string) => void;
}) {
  const { t } = useTranslation('core');
  const { me } = usePermissions();
  const { canManage } = useFacesAccess();
  const names = useCameraNames(true);
  const atMs = Date.parse(sighting.at);
  const cameraName = names.get(sighting.camera) ?? sighting.camera;
  const time = formatDateTime(atMs);
  const refusal = sampled === true ? t('faces.alreadySample') : null;
  const adding = useAddAsSample(person, sighting, refusal, onAdded);
  const why = fit ? null : unfitWords(sighting, t);
  // The (i) and the "⋯" sit on the words line under the face, never over it: what they open drops
  // below the tile.
  const foot = (why === null ? 0 : 1) + (canManage ? 1 : 0);
  return (
    <li className={styles.tileItem} data-foot={foot > 0 ? foot : undefined}>
      <a className={styles.tile} href={liveHref(sighting.camera, playFromMs(atMs, leadInOf(me)))}>
        <FacePicture
          url={sighting.cropUrl}
          who={t('faces.faceOn', { camera: cameraName })}
          when={time}
        />
        <span className={styles.tileWords}>
          <span className={styles.tileCamera}>{cameraName}</span>
          <span className={styles.muted}>{lastSeenWords(sighting.at)}</span>
        </span>
      </a>
      {canManage && fit && sampled !== null && (
        <span
          className={styles.tileAction}
          data-shown={adding.busy || adding.failure !== null || undefined}
        >
          <Button
            busy={adding.busy}
            disabled={refusal !== null}
            saveFailure={adding.failure}
            onClick={() => void adding.add()}
          >
            {adding.label}
          </Button>
        </span>
      )}
      {foot > 0 && (
        <span className={styles.tileFoot}>
          {why !== null && (
            <InfoTip about={why} buttonLabel={t('faces.whyNotSample')} placement="bottom">
              {why}
            </InfoTip>
          )}
          {canManage && (
            <FaceActions
              id={sighting.id}
              person={{ id: person.id, name: person.name }}
              matched={sighting.matchedSample}
              heldAsSample={sighting.heldAsSample}
              blocked={sampleRefusalWords(sighting.sample, t)}
              extra={
                fit && sampled !== null
                  ? [{ value: 'add', label: adding.label, disabled: refusal !== null }]
                  : []
              }
              onExtra={() => void adding.add()}
              onChanged={onChanged}
            />
          )}
        </span>
      )}
      {refusal !== null && <span className={styles.tileReason}>{refusal}</span>}
      {adding.announcer}
      {adding.asking}
    </li>
  );
}

/**
 * Where a person was seen (owner's mockup): "Seen N times" on the cameras the user may watch, a
 * camera filter, and their sightings as two grids of faces with the camera and the time:
 * **Can be a sample**, the faces that pass the sample rule, each with Add as sample;
 * and **Too small or unclear**, the rest, each saying why. A face plays its moment, as a Recent
 * sightings row does. An edit on a tile puts that tile back as Bullseye says it is now, or takes it
 * away once it no longer names the person: the pages read and the place stay.
 */
function PersonSightings({
  person,
  seen,
  sampled,
  onAdded,
}: {
  person: FaceIdentitySummary;
  seen: FaceSeen | undefined;
  /** The sightings that are this person's samples already; null while read. */
  sampled: ReadonlySet<string> | null;
  /** A sighting became a sample or was corrected: the card reads the person again. */
  onAdded: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const names = useCameraNames(true);
  const [camera, setCamera] = useState('');
  const [found, setFound] = useState<FaceSighting[] | null>(null);
  const [next, setNext] = useState<string | null>(null);
  const [more, setMore] = useState(false);
  const [failedNote, setFailedNote] = useState<string | null>(null);
  const [failure, setFailure] = useState<{ error: unknown } | null>(null);
  const [again, setAgain] = useState(0);
  const query = useMemo<FaceSightingsQuery>(
    () => ({ identity: person.id, ...(camera === '' ? {} : { camera }) }),
    [person.id, camera],
  );

  useEffect(() => {
    let alive = true;
    readSightings(api, query, GRID_PAGE).then(
      (page) => {
        if (!alive) return;
        setFound(page.items);
        setNext(page.next);
        setFailure(null);
      },
      (error: unknown) => {
        if (alive) setFailure({ error });
      },
    );
    return () => {
      alive = false;
    };
  }, [api, query, again]);

  async function showMore() {
    if (next === null) return;
    setMore(true);
    try {
      const page = await readSightings(api, { ...query, cursor: next }, GRID_PAGE);
      setFound((was) => [...(was ?? []), ...page.items]);
      setNext(page.next);
    } catch (error) {
      setFailure({ error });
    } finally {
      setMore(false);
    }
  }

  /**
   * A tile corrected: put back as it is now, or taken away once it no longer names the person.
   * What did not take is said under the title: the tile it was about may have left the grid.
   */
  async function putBack(sighting: FaceSighting, answer?: FaceSighting | null, failed?: string) {
    setFailedNote(failed ?? null);
    try {
      const now = answer === undefined ? await sightingNow(api, sighting) : answer;
      setFound((was) => was && putBackRow(was, sighting, now, query));
    } catch (error) {
      setFailure({ error });
    }
    onAdded();
  }

  const fit = (found ?? []).filter((one) => one.sample.eligible);
  const rest = (found ?? []).filter((one) => !one.sample.eligible);
  const grid = (items: FaceSighting[], label: string, eligible: boolean) =>
    items.length > 0 && (
      <div className={styles.foundPart}>
        <h4 className={styles.foundPartTitle} aria-hidden="true">
          {label}
        </h4>
        <ul className={styles.foundGrid} aria-label={label}>
          {items.map((one) => (
            <SightingTile
              key={one.id}
              person={person}
              sighting={one}
              fit={eligible}
              sampled={sampled === null ? null : sampled.has(one.id)}
              onAdded={onAdded}
              onChanged={(answer, failed) => void putBack(one, answer, failed)}
            />
          ))}
        </ul>
      </div>
    );

  return (
    <section className={styles.found} aria-label={t('faces.sightingsOf', { name: person.name })}>
      <div className={styles.foundHead}>
        <h3 className={styles.title}>{t('faces.seen', { count: seen?.count ?? 0 })}</h3>
        <Select
          label={t('faces.camera')}
          hideLabel
          variant="quiet"
          options={[
            { value: '', label: t('faces.allCameras') },
            ...[...names].map(([id, name]) => ({ value: id, label: name })),
          ]}
          value={camera}
          onChange={(event) => {
            setCamera(event.target.value);
            setFound(null);
          }}
        />
      </div>
      {failedNote !== null && (
        <p className={styles.failed} role="alert">
          {failedNote}
        </p>
      )}
      {failure !== null && (
        <LoadFailure
          inline
          error={failure.error}
          onRetry={() => {
            setFailure(null);
            setAgain((was) => was + 1);
          }}
        >
          <ErrorAlert>{describeError(failure.error).title}</ErrorAlert>
        </LoadFailure>
      )}
      {found === null && failure === null && (
        <SkeletonGroup label={t('faces.sightingsOf', { name: person.name })}>
          <Skeleton shape="block" height={96} />
        </SkeletonGroup>
      )}
      {found !== null &&
        (found.length === 0 ? (
          <EmptyState icon={KIND_ICONS.face} compact>
            {t('faces.notSeenYet')}
          </EmptyState>
        ) : (
          <>
            {grid(fit, t('faces.canBeSample'), true)}
            {grid(rest, t('faces.tooSmallOrUnclear'), false)}
          </>
        ))}
      {next !== null && found !== null && (
        // eslint-disable-next-line bullseye/saving-fields -- It reads more; the camera chosen stays.
        <Button busy={more} onClick={() => void showMore()}>
          {t('faces.showMore')}
        </Button>
      )}
    </section>
  );
}

/**
 * One person, one column: their best face large with a manager's
 * Upload photo; the name, renamed in place; "…" with Merge into…; when they were added; their
 * last 24 hours as an hourly bar each; their samples, each its own face (never averaged), Remove on hover or, on touch,
 * Select and Remove several, and Identify for a face cut from a sighting; the lists they are in
 * with Change. The footer: Delete on the left, Cancel and Save on the right; Save is disabled until
 * there is an edit and busy while Bullseye answers, and the card closes on its success (`onSaved`).
 */
function PersonCard({
  person,
  detail,
  others,
  lists,
  phone,
  round,
  onBack,
  onChanged,
  onSaved,
  onGone,
}: {
  person: FaceIdentitySummary;
  /** The person with their samples; null while read. */
  detail: FaceIdentity | null;
  others: FaceIdentitySummary[];
  lists: FaceList[] | null;
  phone: boolean;
  round: number;
  onBack: () => void;
  onChanged: () => void;
  onSaved: () => void;
  onGone: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const { canManage } = useFacesAccess();
  const [name, setName] = useState(person.name);
  const [nameError, setNameError] = useState<string | null>(null);
  const initialLists = useMemo(() => new Set(person.lists.map((list) => list.id)), [person.lists]);
  const [ticked, setTicked] = useState<ReadonlySet<string>>(initialLists);
  const [changingLists, setChangingLists] = useState(false);
  const [saving, setSaving] = useState(false);
  const [uploading, setUploading] = useState(false);
  const [merging, setMerging] = useState(false);
  const [selecting, setSelecting] = useState(false);
  const [picked, setPicked] = useState<ReadonlySet<string>>(new Set());
  const [removing, setRemoving] = useState<string | null>(null);
  const failures = useSaveFailures();
  const lastDay = useLastDay(person.id, round);

  const listsEdited =
    ticked.size !== initialLists.size || [...ticked].some((id) => !initialLists.has(id));
  const edited = name.trim() !== person.name || listsEdited;

  function reset() {
    setName(person.name);
    setNameError(null);
    setTicked(initialLists);
    setChangingLists(false);
  }

  async function save() {
    if (saving || !edited) return;
    if (name.trim() === '') {
      setNameError(t('faces.nameIt'));
      return;
    }
    setNameError(null);
    failures.succeed('save');
    setSaving(true);
    try {
      if (name.trim() !== person.name) await api.saveFaceIdentity(person.id, { name: name.trim() });
      for (const id of ticked) {
        if (!initialLists.has(id)) await api.addFaceListMember(id, { identityId: person.id });
      }
      for (const id of initialLists) {
        if (!ticked.has(id)) await api.removeFaceListMember(id, person.id);
      }
      setSaving(false);
      setChangingLists(false);
      onSaved();
    } catch (refused) {
      setSaving(false);
      const field = fieldRefusal(refused, 'name');
      if (field !== null) setNameError(field);
      else failures.fail('save', t('faces.save'), reasonOf(refused));
      onChanged();
    }
  }

  /** One sample's Remove, at once: busy on itself, a refusal marked on it. */
  async function remove(sampleId: string) {
    setRemoving(sampleId);
    failures.succeed(sampleId);
    try {
      await api.removeFaceSample(person.id, sampleId);
    } catch (refused) {
      failures.fail(sampleId, t('faces.removeSample'), reasonOf(refused));
    } finally {
      setRemoving(null);
      onChanged();
    }
  }

  /**
   * The samples picked, once confirmed, one by one: those refused stay picked, and Remove says how
   * many were not removed and why (PR 546 review).
   */
  async function removePicked() {
    const ids = [...picked];
    setRemoving('several');
    failures.succeed('several');
    const failed: string[] = [];
    let reason = '';
    for (const id of ids) {
      try {
        await api.removeFaceSample(person.id, id);
      } catch (refused) {
        failed.push(id);
        reason = reasonOf(refused);
      }
    }
    setRemoving(null);
    setPicked(new Set(failed));
    if (failed.length === 0) setSelecting(false);
    else
      failures.fail(
        'several',
        t('faces.removeCount', { count: failed.length }),
        t('faces.notRemoved', { count: failed.length, reason }),
      );
    onChanged();
  }

  const listNames = person.lists.map((list) => list.name);
  const pickedOne =
    picked.size === 1 ? detail?.samples.find((sample) => picked.has(sample.id)) : undefined;
  // A sample moved to someone else is enrolled from its sighting again, by today's rule: its
  // sighting says whether Bullseye would still take it (a camera's faces.min_size raised since).
  const { sighting: pickedFace } = useSightingOf(pickedOne?.sightingId ?? null);
  const total = lastDay?.counts.reduce((sum, count) => sum + count, 0) ?? 0;

  return (
    <section className={styles.card} aria-label={person.name}>
      <div className={styles.cardBody}>
        {phone && (
          <span className={styles.backToList}>
            <Button variant="link" onClick={onBack}>
              <Icon icon={ChevronLeft} size="sm" />
              {t('faces.back')}
            </Button>
          </span>
        )}
        <div className={styles.hero}>
          <FacePicture
            className={styles.heroFace}
            url={person.cropUrl}
            who={t('faces.sampleOf', { name: person.name })}
            when=""
          />
          {canManage && (
            <span className={styles.heroAction}>
              <Button
                onClick={() => {
                  setUploading(true);
                }}
              >
                <Icon icon={Upload} size="sm" />
                {t('faces.uploadPhoto')}
              </Button>
            </span>
          )}
        </div>
        <div className={styles.nameRow}>
          {canManage ? (
            <SavingFields busy={saving}>
              <TextInput
                className={styles.nameField}
                label={t('faces.name')}
                hideLabel
                value={name}
                maxLength={64}
                error={nameError ?? undefined}
                onChange={(event) => {
                  setName(event.target.value);
                }}
                onKeyDown={(event) => {
                  if (event.key === 'Enter') void save();
                }}
              />
            </SavingFields>
          ) : (
            <h2 className={styles.name}>{person.name}</h2>
          )}
          {canManage && (
            <MenuButton
              label={t('faces.more')}
              menuLabel={t('faces.more')}
              align="end"
              options={[{ value: 'merge', label: t('faces.mergeInto') }]}
              onChoose={() => {
                setMerging(true);
              }}
            />
          )}
        </div>
        {detail !== null && (
          <p className={styles.sub}>
            {t('faces.addedOn', { date: formatDate(new Date(detail.createdAt)) })}
          </p>
        )}
        <NamedFilterAction id={person.id} name={person.name} />

        <div className={styles.block}>
          <div className={styles.blockHead}>
            <h3 className={styles.title}>{t('faces.last24')}</h3>
            {lastDay !== null && <span className={styles.muted}>{total}</span>}
          </div>
          {lastDay === null ? (
            <Skeleton height={40} />
          ) : (
            <CountBars
              label={t('faces.last24')}
              summary={t('faces.last24Summary', { count: total })}
              values={lastDay.counts}
              axis={[0, 6, 12, 18]
                .map((hour) => formatClock(lastDay.start + hour * HOUR_MS))
                .concat(t('faces.now'))}
            />
          )}
        </div>

        <div className={styles.block}>
          <div className={styles.blockHead}>
            <h3 className={styles.title}>{t('faces.samples', { count: person.sampleCount })}</h3>
            {canManage && person.sampleCount > 0 && (
              <ActionLinks>
                <Button
                  variant="link"
                  aria-pressed={selecting}
                  onClick={() => {
                    setSelecting((was) => !was);
                    setPicked(new Set());
                  }}
                >
                  {t('faces.select')}
                </Button>
              </ActionLinks>
            )}
          </div>
          {person.sampleCount === 0 && <p className={styles.hint}>{t('faces.noSamplesHint')}</p>}
          {person.sampleCount > 0 &&
            (detail === null ? (
              <SkeletonGroup label={t('faces.samplesOf', { name: person.name })}>
                <Skeleton shape="block" height={72} width="72px" />
              </SkeletonGroup>
            ) : (
              <ul
                className={styles.samples}
                aria-label={t('faces.samplesOf', { name: person.name })}
              >
                {detail.samples.map((sample) => {
                  const added = t('faces.addedAt', {
                    time: formatDate(new Date(sample.addedAt)),
                  });
                  return (
                    <li
                      key={sample.id}
                      className={styles.sample}
                      data-picked={picked.has(sample.id) || undefined}
                    >
                      <FacePicture
                        url={sample.cropUrl}
                        who={t('faces.sampleOf', { name: person.name })}
                        when={added}
                      />
                      {canManage && selecting && (
                        <span className={styles.tick}>
                          <Checkbox
                            label={
                              <span className="sr-only">
                                {t('faces.sampleOf', { name: person.name })}, {added}
                              </span>
                            }
                            checked={picked.has(sample.id)}
                            onChange={(event) => {
                              const next = new Set(picked);
                              if (event.target.checked) next.add(sample.id);
                              else next.delete(sample.id);
                              setPicked(next);
                            }}
                          />
                        </span>
                      )}
                      {canManage && !selecting && (
                        <span className={styles.sampleAction}>
                          {/* eslint-disable-next-line bullseye/saving-fields -- Ticked samples are no part of this. */}
                          <Button
                            busy={removing === sample.id}
                            saveFailure={failures.of(sample.id)}
                            aria-label={t('faces.removeSampleNamed', { name: person.name })}
                            onClick={() => void remove(sample.id)}
                          >
                            {t('faces.removeSample')}
                          </Button>
                        </span>
                      )}
                    </li>
                  );
                })}
              </ul>
            ))}
          {canManage && selecting && (
            <div className={styles.selectBar}>
              {pickedOne?.sightingId != null && (
                <WhoIsThisButton
                  target={{ kind: 'sighting', id: pickedOne.sightingId }}
                  exclude={person.id}
                  offersNew={false}
                  blocked={pickedFace ? sampleRefusalWords(pickedFace.sample, t) : null}
                  onDone={() => {
                    setPicked(new Set());
                    setSelecting(false);
                    onChanged();
                  }}
                />
              )}
              <span className={styles.spacer} />
              <Button
                onClick={() => {
                  setSelecting(false);
                  setPicked(new Set());
                }}
              >
                {t('faces.cancel')}
              </Button>
              <ActionLinks>
                <ConfirmAction
                  label={t('faces.removeCount', { count: picked.size })}
                  title={t('faces.removeSeveralTitle', { count: picked.size, name: person.name })}
                  confirmLabel={t('faces.removeSample')}
                  destructive
                  disabled={picked.size === 0 || removing === 'several'}
                  saveFailure={failures.of('several')}
                  onConfirm={removePicked}
                >
                  {t('faces.removeSeveralBody', { count: picked.size, name: person.name })}
                </ConfirmAction>
              </ActionLinks>
            </div>
          )}
        </div>

        <div className={styles.block}>
          <div className={styles.blockHead}>
            <span>
              {listNames.length === 0
                ? t('faces.inListsNone')
                : t('faces.inLists', { lists: listNames.join(', ') })}
            </span>
            {canManage && lists !== null && lists.length > 0 && (
              <ActionLinks>
                <Button
                  variant="link"
                  aria-expanded={changingLists}
                  onClick={() => {
                    setChangingLists((was) => !was);
                  }}
                >
                  {t('faces.change')}
                </Button>
              </ActionLinks>
            )}
          </div>
          {changingLists && lists !== null && (
            <SavingFields busy={saving}>
              <CheckboxTree
                label={t('faces.listsLabel')}
                items={lists.map((list) => ({ id: list.id, label: list.name }))}
                checked={ticked}
                onChange={setTicked}
              />
            </SavingFields>
          )}
        </div>
      </div>
      {failures.announcer}
      {canManage && (
        <div className={styles.footer}>
          <ActionLinks>
            <ConfirmAction
              label={t('faces.delete')}
              title={t('faces.deleteNamed', { name: person.name })}
              confirmLabel={t('faces.delete')}
              destructive
              saveFailure={failures.of('delete')}
              onConfirm={async () => {
                failures.succeed('delete');
                try {
                  await api.deleteFaceIdentity(person.id);
                  onGone();
                } catch (refused) {
                  failures.fail('delete', t('faces.delete'), reasonOf(refused));
                }
              }}
            >
              {t('faces.deletePerson', { name: person.name, count: person.sampleCount })}{' '}
              {t('filters.namedStay', { name: person.name })}
            </ConfirmAction>
          </ActionLinks>
          <span className={styles.spacer} />
          <Button
            onClick={() => {
              reset();
              if (phone) onBack();
            }}
          >
            {t('faces.cancel')}
          </Button>
          <Button
            variant="primary"
            disabled={!edited}
            busy={saving}
            saveFailure={failures.of('save')}
            onClick={() => void save()}
          >
            {t('faces.save')}
          </Button>
        </div>
      )}
      {uploading && (
        <FacePhotoDialog
          person={person}
          onDone={() => {
            setUploading(false);
            onChanged();
          }}
          onClose={() => {
            setUploading(false);
          }}
        />
      )}
      {merging && (
        <MergeDialog
          person={person}
          others={others}
          onMerged={() => {
            setMerging(false);
            onGone();
          }}
          onClose={() => {
            setMerging(false);
          }}
        />
      )}
    </section>
  );
}

/**
 * The People tab (the faces feature: view reads, manage changes): the
 * list of everyone enrolled with how often and when last each was seen, a search and a manager's
 * New person (by name, from a photo or not); one person's card beside it and where they
 * were seen beside that. On a phone the list is one view and a person another, with a back arrow.
 * A person's samples come from faces Bullseye saw (Identify on a face or a group) and from
 * uploaded photos.
 */
export function FacePeople() {
  const { t } = useTranslation('core');
  const api = useApi();
  const { canManage } = useFacesAccess();
  const phone = useMediaQuery(PHONE_QUERY);
  const [people, setPeople] = useState<FaceIdentitySummary[] | null>(null);
  const [seen, setSeen] = useState<ReadonlyMap<string, FaceSeen>>(new Map());
  const [lists, setLists] = useState<FaceList[] | null>(null);
  const [failure, setFailure] = useState<{ error: unknown } | null>(null);
  const [query, setQuery] = useState('');
  // The person open: undefined until one is picked (wider than a phone the first then is), null once closed.
  const [open, setOpen] = useState<string | null | undefined>(undefined);
  const [making, setMaking] = useState(false);
  const [photo, setPhoto] = useState<FacePhotoCheck | null>(null);
  const [round, setRound] = useState(0);
  const changed = useCallback(() => {
    setRound((was) => was + 1);
  }, []);

  useEffect(() => {
    let alive = true;
    api.listFaceIdentities().then(
      (found) => {
        if (!alive) return;
        setPeople(found);
        setFailure(null);
      },
      (error: unknown) => {
        if (alive) setFailure({ error });
      },
    );
    // How often each was seen, and the lists to put them on: a failed read leaves them out quietly.
    api.listFacesSeen().then(
      (found) => {
        if (alive) setSeen(new Map(found.map((one) => [one.identityId, one])));
      },
      () => undefined,
    );
    api.listFaceLists().then(
      (found) => {
        if (alive) setLists(found);
      },
      () => undefined,
    );
    return () => {
      alive = false;
    };
  }, [api, round]);

  const shown = useMemo(() => {
    const needle = query.trim().toLocaleLowerCase();
    return (people ?? []).filter((one) => one.name.toLocaleLowerCase().includes(needle));
  }, [people, query]);
  // Wider than a phone, the first person is open until one is picked or a card is closed.
  const current =
    people?.find((one) => one.id === open) ??
    (phone || open !== undefined ? undefined : (shown[0] ?? people?.[0]));
  const showList = !phone || current === undefined;
  const detail = usePersonDetail(current, round);
  const sampled = useMemo(
    () =>
      detail === null ? null : new Set(detail.samples.flatMap((sample) => sample.sightingId ?? [])),
    [detail],
  );

  return (
    <>
      {failure !== null && (
        <LoadFailure
          quiet={people !== null && people.length > 0}
          error={failure.error}
          onRetry={() => {
            setFailure(null);
            changed();
          }}
        >
          <ErrorAlert>{describeError(failure.error).title}</ErrorAlert>
        </LoadFailure>
      )}
      {people === null && failure === null && (
        <SkeletonGroup label={t('faces.peopleTab')}>
          <Skeleton shape="block" height={96} />
        </SkeletonGroup>
      )}
      {people !== null && (
        <div className={styles.people} data-phone={phone || undefined}>
          {showList && (
            <div className={styles.listColumn}>
              <div className={styles.listHead}>
                <SearchField
                  className={styles.search}
                  label={t('faces.searchPeople')}
                  placeholder={t('faces.searchPeople')}
                  value={query}
                  onChange={(event) => {
                    setQuery(event.target.value);
                  }}
                />
                {canManage && (
                  <Button
                    onClick={() => {
                      setMaking(true);
                    }}
                  >
                    <Icon icon={Plus} size="sm" />
                    {t('faces.newPerson')}
                  </Button>
                )}
              </div>
              {people.length === 0 ? (
                <EmptyState icon={KIND_ICONS.face}>{t('faces.noPeople')}</EmptyState>
              ) : (
                <PeopleList
                  people={shown}
                  seen={seen}
                  open={current?.id ?? null}
                  onOpen={setOpen}
                />
              )}
            </div>
          )}
          {current !== undefined && (
            <>
              <PersonCard
                key={`${current.id}:${current.name}:${current.lists.map((one) => one.id).join(',')}`}
                person={current}
                detail={detail}
                others={people.filter((one) => one.id !== current.id)}
                lists={lists}
                phone={phone}
                round={round}
                onBack={() => {
                  setOpen(null);
                }}
                onChanged={changed}
                onSaved={() => {
                  // Saved: the card closes (owner's rule, components.md); on a phone, back to the list.
                  setOpen(null);
                  changed();
                }}
                onGone={() => {
                  setOpen(null);
                  changed();
                }}
              />
              <PersonSightings
                key={current.id}
                person={current}
                seen={seen.get(current.id)}
                sampled={sampled}
                onAdded={changed}
              />
            </>
          )}
        </div>
      )}
      {making && (
        <NameDialog
          title={t('faces.newPerson')}
          action={t('faces.create')}
          placeholder={t('faces.nameHint')}
          onSave={async (name) => {
            // With a photo whose face was shown, the person is made from it; else by name alone.
            const made =
              photo === null
                ? await api.createFaceIdentity({ name })
                : await api.enrolFacePhoto({ token: photo.token, name });
            setMaking(false);
            setPhoto(null);
            setOpen(made.id);
            changed();
          }}
          onClose={() => {
            setMaking(false);
            setPhoto(null);
          }}
        >
          <FacePhotoPicker checked={photo} onChecked={setPhoto} />
        </NameDialog>
      )}
    </>
  );
}
