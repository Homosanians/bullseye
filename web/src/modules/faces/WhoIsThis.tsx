import { ChevronDown, Plus } from 'lucide-react';
import {
  useCallback,
  useEffect,
  useId,
  useRef,
  useState,
  type KeyboardEvent,
  type ReactNode,
} from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import {
  PROBLEM_FACE_GROUP_LINKED,
  PROBLEM_FACE_NOT_PERSON,
  PROBLEM_FACE_SPLIT_FROM,
  type FaceIdentityRef,
  type FaceGroupResolve,
  type FaceIdentitySummary,
  type FaceSampleResolve,
} from '../../api/types';
import { BottomSheet } from '../../components/BottomSheet';
import { Button } from '../../components/Button';
import { cx } from '../../components/cx';
import { EmptyState } from '../../components/EmptyState';
import { ErrorBlock } from '../../components/ErrorBlock';
import { Icon } from '../../components/Icon';
import { LoadFailure } from '../../components/LoadFailure';
import { Popover } from '../../components/Popover';
import { useSaveFailures } from '../../components/saveFailure';
import { SearchField } from '../../components/SearchField';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { KIND_ICONS } from '../../events/EventGlyph';
import { ErrorAlert } from '../../screens/ErrorAlert';
import { describeError } from '../../screens/errors';
import { useDismiss } from '../../screens/useDismiss';
import { FacePicture, fieldRefusal, reasonOf } from './parts';
import styles from './whoIsThis.module.css';

/**
 * What is being named: a group of unknown faces, one face (a sighting, a sample cut from one), or
 * a sighting moved off the person `from` (Move to…). A move of a face that is one
 * of `from`'s own samples names them in `alsoRemovesFrom`: the move takes that sample off them too,
 * and the confirm says so.
 */
export type FaceTarget =
  | { kind: 'group'; id: string }
  | { kind: 'sighting'; id: string }
  | { kind: 'move'; id: string; from: string; alsoRemovesFrom?: string };

export interface WhoIsThisProps {
  target: FaceTarget;
  /**
   * The person Bullseye links the face to (a group's `linkedPerson`, a sighting's named person),
   * offered first under Looks like. Never a suggestion: the server never links on one.
   */
  looksLike?: FaceIdentityRef | null;
  /** A person not offered: the one whose sample this face already is. */
  exclude?: string;
  /** New person by the name typed, last (default). Off for a sample moved to someone else. */
  offersNew?: boolean;
  /**
   * Why Bullseye would refuse the face as a sample ("Too small: 70 px, needs 80"), when it would:
   * every add is disabled with this line, and no new person is offered.
   */
  blocked?: string | null;
  /** Bullseye took the answer: the picker is closed by its button. */
  onDone: () => void;
}

/** One row of the list: a person, or the new person named by the words typed. */
type Row =
  | { kind: 'person'; person: FaceIdentitySummary; section: 'looks' | 'people' }
  | { kind: 'new'; name: string };

const rowKey = (row: Row) => (row.kind === 'new' ? 'new' : row.person.id);

/** The add's questions already answered yes: split off earlier, said not to be them. */
interface Confirmed {
  split?: boolean;
  notPerson?: boolean;
}

/**
 * The calls each answer makes, byte for byte the old dialogs': a person picked
 * adds the faces to them (a group's agreeing faces, or a face as a sample), and a 409 for a face
 * linked to someone else is asked about first; a new person names the faces as a new person.
 */
function answers(api: ReturnType<typeof useApi>, target: FaceTarget) {
  return {
    add: (identityId: string, resolve?: FaceSampleResolve, confirmed: Confirmed = {}) => {
      const answered = {
        ...(resolve === undefined ? {} : { resolve }),
        ...(confirmed.split === true ? { confirmSplit: true } : {}),
        ...(confirmed.notPerson === true ? { confirmNotPerson: true } : {}),
      };
      switch (target.kind) {
        case 'group':
          return api.addFaceGroupToPerson(target.id, {
            identityId,
            ...(resolve === undefined ? {} : { resolve }),
          });
        case 'move':
          return api.moveFaceSighting(target.id, { from: target.from, identityId, ...answered });
        default:
          return api.addFaceSample(identityId, { sightingId: target.id, ...answered });
      }
    },
    /** Asked plain first; once Bullseye said whom the faces look like, with the answer. */
    create: (name: string, resolve?: FaceGroupResolve, identityId?: string) => {
      const request = {
        name,
        listIds: [],
        ...(resolve === undefined ? {} : { resolve }),
        ...(identityId === undefined ? {} : { identityId }),
      };
      switch (target.kind) {
        case 'group':
          return api.nameFaceGroup(target.id, request);
        case 'move':
          return api.moveFaceSighting(target.id, {
            from: target.from,
            name,
            ...(resolve === undefined ? {} : { resolve }),
            ...(identityId === undefined ? {} : { identityId }),
          });
        default:
          return api.addFaceToList(target.id, request);
      }
    },
  };
}

/**
 * "Identify": the one picker that names a face or a group of
 * unknown faces, wherever one is shown (Unknown faces, Recent sightings, an event's details, a
 * person's sample). A search field (a combobox) over the people: Looks like first, the person
 * Bullseye links the face to, then everyone with their face, and last "New person: <typed>". The
 * words highlight a person only on their whole name, else the new person (PR 546 review); the
 * arrows move the highlight and Enter picks it; a click picks any. A person picked asks once in
 * place, "Add to Person A?" with Back and Add, which adds the faces, busy on itself; when Bullseye says the face names someone else (409,
 * `linkedPerson`) it asks first: Add to them, or Add to the person picked anyway; a new person
 * whose faces look like someone asks too: Make a new person, or Add to them. A refusal is said
 * in Bullseye's words in the picker, which stays open; it closes on success.
 */
export function WhoIsThis({
  target,
  looksLike = null,
  exclude,
  offersNew = true,
  blocked = null,
  onDone,
}: WhoIsThisProps) {
  const { t } = useTranslation('core');
  const api = useApi();
  const listId = useId();
  const field = useRef<HTMLInputElement>(null);
  const [people, setPeople] = useState<FaceIdentitySummary[] | null>(null);
  const [failure, setFailure] = useState<{ error: unknown } | null>(null);
  const [round, setRound] = useState(0);
  const [query, setQuery] = useState('');
  // The row the arrows moved to; null: the one the words pick (the first, a whole name, else
  // the new person).
  const [active, setActive] = useState<number | null>(null);
  // Someone enrolled, picked: one short confirm before the faces are theirs (PR 546 review).
  const [confirming, setConfirming] = useState<FaceIdentitySummary | null>(null);
  const addButton = useRef<HTMLButtonElement>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [refusal, setRefusal] = useState<string | null>(null);
  const [linked, setLinked] = useState<{ asked: FaceIdentityRef; linked: FaceIdentityRef } | null>(
    null,
  );
  // A new person whose faces look like someone (409): asked to add to them or make a new person.
  const [naming, setNaming] = useState<{ name: string; linked: FaceIdentityRef } | null>(null);
  // A face split off from the person picked earlier (409), or said not to be them
  // (409, 2026-12-02, perhaps in another tab): asked once, with the answers given so far.
  const [split, setSplit] = useState<{
    asked: FaceIdentityRef;
    resolve: FaceSampleResolve | undefined;
    question: string;
    confirmed: Confirmed;
  } | null>(null);
  const failures = useSaveFailures();
  const calls = answers(api, target);

  useEffect(() => {
    let alive = true;
    api.listFaceIdentities().then(
      (found) => {
        if (!alive) return;
        setPeople(found.filter((one) => one.id !== exclude));
        setFailure(null);
      },
      (error: unknown) => {
        if (alive) setFailure({ error });
      },
    );
    return () => {
      alive = false;
    };
  }, [api, exclude, round]);

  // The field takes the focus once it can: a Popover is hidden until it is placed, and a hidden
  // field cannot take it, so it is tried again on the next frames.
  useEffect(() => {
    let frame = 0;
    let tries = 0;
    const take = () => {
      field.current?.focus();
      if (document.activeElement !== field.current && tries++ < 10) {
        frame = requestAnimationFrame(take);
      }
    };
    take();
    return () => {
      cancelAnimationFrame(frame);
    };
  }, []);

  const typed = query.trim();
  const rows: Row[] = [];
  if (people !== null) {
    const first = people.find((one) => one.id === looksLike?.id);
    if (typed === '') {
      if (first) rows.push({ kind: 'person', person: first, section: 'looks' });
      for (const one of people)
        if (one !== first) rows.push({ kind: 'person', person: one, section: 'people' });
    } else {
      const needle = typed.toLocaleLowerCase();
      const found = people.filter((one) => one.name.toLocaleLowerCase().includes(needle));
      const ordered =
        first && found.includes(first) ? [first, ...found.filter((one) => one !== first)] : found;
      for (const one of ordered) rows.push({ kind: 'person', person: one, section: 'people' });
      if (offersNew && blocked === null) rows.push({ kind: 'new', name: typed });
    }
  }
  // Words typed highlight a person only when they are that person's whole name (any case); else
  // the new person, so "Person" never adds a face to "Person A" (PR 546 review).
  const exact = rows.findIndex(
    (row) =>
      row.kind === 'person' && row.person.name.toLocaleLowerCase() === typed.toLocaleLowerCase(),
  );
  const fresh = rows.findIndex((row) => row.kind === 'new');
  const picked = typed === '' ? 0 : exact >= 0 ? exact : fresh >= 0 ? fresh : 0;
  const highlighted = Math.min(active ?? picked, Math.max(rows.length - 1, 0));

  // The confirm takes the focus on Add; Back gives it to the field again.
  useEffect(() => {
    if (confirming === null) field.current?.focus();
    else addButton.current?.focus();
  }, [confirming]);

  /** A person picked: the faces added to them; a face linked to someone else asks first. */
  async function add(
    key: string,
    label: string,
    person: FaceIdentityRef,
    resolve?: FaceSampleResolve,
    confirmed: Confirmed = {},
  ) {
    if (busy !== null) return;
    setRefusal(null);
    failures.succeed(key);
    setBusy(key);
    try {
      await calls.add(person.id, resolve, confirmed);
      onDone();
    } catch (refused) {
      setBusy(null);
      setConfirming(null);
      const other =
        refused instanceof ApiError && refused.problem.type === PROBLEM_FACE_GROUP_LINKED
          ? refused.problem.linkedPerson
          : undefined;
      if (other !== undefined && resolve === undefined && linked === null) {
        setLinked({ asked: person, linked: other });
        return;
      }
      // Asked once each, the answers given before kept: split off earlier, said not to be them.
      const problem = refused instanceof ApiError ? refused.problem : undefined;
      const question =
        problem?.type === PROBLEM_FACE_SPLIT_FROM &&
        problem.splitFrom !== undefined &&
        confirmed.split !== true
          ? {
              question: t('faces.splitFromAsk', { name: problem.splitFrom.name }),
              confirmed: { ...confirmed, split: true },
            }
          : problem?.type === PROBLEM_FACE_NOT_PERSON &&
              problem.notPerson !== undefined &&
              confirmed.notPerson !== true
            ? {
                question: t('faces.notPersonAsk', { name: problem.notPerson.name }),
                confirmed: { ...confirmed, notPerson: true },
              }
            : undefined;
      if (question !== undefined) {
        setLinked(null);
        setSplit({ asked: person, resolve, ...question });
        return;
      }
      const reason =
        fieldRefusal(refused, 'sightingId') ??
        fieldRefusal(refused, 'identityId') ??
        reasonOf(refused);
      if (linked === null && split === null) setRefusal(reason);
      else failures.fail(key, label, reason);
    }
  }

  /**
   * The new person named by the words typed; a refused name is said in the picker. Faces that look
   * like someone enrolled are never named silently (409, PR 469): the picker asks.
   */
  async function create(name: string) {
    if (busy !== null) return;
    setRefusal(null);
    setBusy('new');
    try {
      await calls.create(name);
      onDone();
    } catch (refused) {
      setBusy(null);
      const other =
        refused instanceof ApiError && refused.problem.type === PROBLEM_FACE_GROUP_LINKED
          ? refused.problem.linkedPerson
          : undefined;
      if (other !== undefined) setNaming({ name, linked: other });
      else setRefusal(fieldRefusal(refused, 'name') ?? reasonOf(refused));
    }
  }

  /** The answer to a naming Bullseye asked about: the person confirmed goes with it (PR 532 review). */
  async function resolveNaming(how: FaceGroupResolve, label: string) {
    if (naming === null || busy !== null) return;
    failures.succeed(how);
    setBusy(how);
    try {
      await calls.create(naming.name, how, how === 'addToExisting' ? naming.linked.id : undefined);
      onDone();
    } catch (refused) {
      setBusy(null);
      failures.fail(how, label, reasonOf(refused));
    }
  }

  function choose(row: Row | undefined) {
    if (row === undefined) return;
    if (row.kind === 'new') void create(row.name);
    else setConfirming(row.person);
  }

  function onKeyDown(event: KeyboardEvent<HTMLInputElement>) {
    if (rows.length === 0) return;
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      const step = event.key === 'ArrowDown' ? 1 : -1;
      setActive((highlighted + step + rows.length) % rows.length);
    } else if (event.key === 'Enter') {
      event.preventDefault();
      choose(rows[highlighted]);
    }
  }

  if (split !== null) {
    return (
      <div className={styles.picker}>
        <p className={styles.ask}>{split.question}</p>
        {failures.announcer}
        <div className={styles.answers}>
          <Button
            onClick={() => {
              setSplit(null);
            }}
          >
            {t('faces.goBack')}
          </Button>
          <Button
            variant="primary"
            busy={busy === 'split'}
            saveFailure={failures.of('split')}
            onClick={() =>
              void add('split', t('faces.addAnyway'), split.asked, split.resolve, split.confirmed)
            }
          >
            {t('faces.addAnyway')}
          </Button>
        </div>
      </div>
    );
  }

  if (linked !== null) {
    const addToLinked = t('faces.addTo', { name: linked.linked.name });
    const anyway = t('faces.addToAnyway', { name: linked.asked.name });
    return (
      <div className={styles.picker}>
        <p className={styles.hint}>{t('faces.looksLike', { name: linked.linked.name })}</p>
        {blocked !== null && <p className={styles.hint}>{blocked}</p>}
        {failures.announcer}
        <div className={styles.answers}>
          <Button
            disabled={blocked !== null}
            busy={busy === 'anyway'}
            saveFailure={failures.of('anyway')}
            onClick={() => void add('anyway', anyway, linked.asked, 'addAnyway')}
          >
            {anyway}
          </Button>
          <Button
            variant="primary"
            disabled={blocked !== null}
            busy={busy === 'linked'}
            saveFailure={failures.of('linked')}
            onClick={() => void add('linked', addToLinked, linked.linked)}
          >
            {addToLinked}
          </Button>
        </div>
      </div>
    );
  }

  if (naming !== null) {
    const addTo = t('faces.addTo', { name: naming.linked.name });
    return (
      <div className={styles.picker}>
        <p className={styles.hint}>{t('faces.looksLike', { name: naming.linked.name })}</p>
        {failures.announcer}
        <div className={styles.answers}>
          <Button
            busy={busy === 'newPerson'}
            saveFailure={failures.of('newPerson')}
            onClick={() => void resolveNaming('newPerson', t('faces.makeNew'))}
          >
            {t('faces.makeNew')}
          </Button>
          <Button
            variant="primary"
            busy={busy === 'addToExisting'}
            saveFailure={failures.of('addToExisting')}
            onClick={() => void resolveNaming('addToExisting', addTo)}
          >
            {addTo}
          </Button>
        </div>
      </div>
    );
  }

  if (confirming !== null) {
    return (
      <div className={styles.picker}>
        <p className={styles.ask}>{t('faces.addToAsk', { name: confirming.name })}</p>
        {target.kind === 'move' && target.alsoRemovesFrom !== undefined && (
          <p className={styles.hint}>
            {t('faces.moveAlsoRemoves', { name: target.alsoRemovesFrom })}
          </p>
        )}
        {blocked !== null && <p className={styles.hint}>{blocked}</p>}
        <div className={styles.answers}>
          <Button
            onClick={() => {
              setConfirming(null);
            }}
          >
            {t('faces.goBack')}
          </Button>
          <Button
            ref={addButton}
            variant="primary"
            disabled={blocked !== null}
            busy={busy === 'confirm'}
            onClick={() => void add('confirm', t('faces.add'), confirming)}
          >
            {t('faces.add')}
          </Button>
        </div>
      </div>
    );
  }

  const optionId = (row: Row) => `${listId}-${rowKey(row)}`;
  const looks = rows.filter((row) => row.kind === 'person' && row.section === 'looks');
  const rest = rows.filter((row) => !looks.includes(row));
  const option = (row: Row) => {
    const index = rows.indexOf(row);
    const name =
      row.kind === 'new' ? t('faces.newPersonNamed', { name: row.name }) : row.person.name;
    const key = rowKey(row);
    return (
      // The field keeps the focus and names the row it highlights (aria-activedescendant); a
      // press picks the row, as Enter does.
      // eslint-disable-next-line jsx-a11y/click-events-have-key-events
      <li
        key={key}
        id={optionId(row)}
        role="option"
        aria-label={name}
        aria-selected={index === highlighted}
        aria-busy={busy === key || undefined}
        className={cx(styles.option, index === highlighted && styles.active)}
        onMouseEnter={() => {
          setActive(index);
        }}
        onClick={() => {
          choose(row);
        }}
      >
        {row.kind === 'new' ? (
          <span className={styles.plus} aria-hidden="true">
            <Icon icon={Plus} size="sm" />
          </span>
        ) : (
          <span className={styles.avatar} aria-hidden="true">
            <FacePicture url={row.person.cropUrl} who={row.person.name} when="" />
          </span>
        )}
        <span className={styles.name}>
          {row.kind === 'new' ? (
            <>
              {t('faces.newPersonNamed', { name: '' })}
              <b>{row.name}</b>
            </>
          ) : (
            row.person.name
          )}
        </span>
        {row.kind === 'person' && typed !== '' && (
          <span className={styles.meta}>
            {t('faces.samples', { count: row.person.sampleCount })}
          </span>
        )}
        {busy === key && <span className={styles.spinner} aria-hidden="true" />}
      </li>
    );
  };

  let body: ReactNode;
  if (failure !== null) {
    body = (
      <LoadFailure
        inline
        error={failure.error}
        onRetry={() => {
          setFailure(null);
          setRound((was) => was + 1);
        }}
      >
        <ErrorAlert>{describeError(failure.error).title}</ErrorAlert>
      </LoadFailure>
    );
  } else if (people === null) {
    body = (
      <SkeletonGroup label={t('faces.peopleTab')}>
        <Skeleton width="60%" />
        <Skeleton width="40%" />
      </SkeletonGroup>
    );
  } else if (rows.length === 0 && typed === '') {
    body = (
      <EmptyState icon={KIND_ICONS.face} compact>
        {t('faces.noOneToAddTo')}
      </EmptyState>
    );
  } else {
    body = (
      <ul id={listId} role="listbox" aria-label={t('faces.peopleTab')} className={styles.list}>
        {looks.length > 0 && (
          <li role="group" aria-label={t('faces.looksLikeGroup')} className={styles.group}>
            <span className={styles.section} aria-hidden="true">
              {t('faces.looksLikeGroup')}
            </span>
            <ul role="presentation" className={styles.list}>
              {looks.map(option)}
            </ul>
          </li>
        )}
        {rest.length > 0 && (
          <li role="group" aria-label={t('faces.peopleTab')} className={styles.group}>
            {typed === '' && (
              <span className={styles.section} aria-hidden="true">
                {t('faces.peopleTab')}
              </span>
            )}
            <ul role="presentation" className={styles.list}>
              {rest.map(option)}
            </ul>
          </li>
        )}
      </ul>
    );
  }

  const current = rows[highlighted];
  return (
    <div className={styles.picker}>
      <SearchField
        ref={field}
        className={styles.field}
        role="combobox"
        label={t('faces.name')}
        placeholder={t('faces.pickerHint')}
        value={query}
        maxLength={64}
        aria-expanded={rows.length > 0}
        aria-controls={listId}
        aria-autocomplete="list"
        aria-activedescendant={current === undefined ? undefined : optionId(current)}
        onChange={(event) => {
          setQuery(event.target.value);
          setActive(null);
          setRefusal(null);
        }}
        onKeyDown={onKeyDown}
      />
      {refusal !== null && <ErrorBlock title={t('faces.notAdded')} detail={refusal} />}
      {body}
    </div>
  );
}

/**
 * The "Identify" link that opens the picker: a `Popover` beside it on a wider screen, a
 * `BottomSheet` on a phone. It closes on Escape, a press outside, and once Bullseye took the
 * answer. `look`: a `link` in a row (default); `primary`, the whole width, the one action of an
 * opened group; `onPicture`, a chip over a group's face in the grid. Both but the link end in a
 * down chevron, as the picker opens under them.
 */
export function WhoIsThisButton({
  className,
  look = 'link',
  ...picker
}: WhoIsThisProps & { className?: string; look?: 'link' | 'primary' | 'onPicture' }) {
  const { t } = useTranslation('core');
  const phone = useMediaQuery(PHONE_QUERY);
  const panelId = useId();
  const root = useRef<HTMLSpanElement>(null);
  const [trigger, setTrigger] = useState<HTMLButtonElement | null>(null);
  const [open, setOpen] = useState(false);
  const close = useCallback(
    (byKeyboard: boolean) => {
      setOpen(false);
      if (byKeyboard) trigger?.focus();
    },
    [trigger],
  );
  useDismiss(open && !phone, root, close);
  const title = t('faces.whoIsThis');

  return (
    <span
      ref={root}
      className={cx(styles.root, look === 'primary' && styles.pickerWide, className)}
    >
      <Button
        ref={setTrigger}
        variant={look === 'primary' ? 'primary' : look === 'onPicture' ? 'text' : 'link'}
        block={look === 'primary'}
        className={look === 'onPicture' ? styles.pickerOnPicture : undefined}
        aria-expanded={open}
        aria-haspopup="dialog"
        aria-controls={open && !phone ? panelId : undefined}
        onClick={() => {
          setOpen((was) => !was);
        }}
      >
        {title}
        {look !== 'link' && <Icon icon={ChevronDown} size="sm" />}
      </Button>
      {open && (
        <WhoIsThisPanel
          {...picker}
          anchor={trigger}
          id={panelId}
          onClose={close}
          onDone={() => {
            setOpen(false);
            picker.onDone();
          }}
        />
      )}
    </span>
  );
}

/**
 * The picker opened by something other than its own button (Move to…, a command of a face's "⋯",
 * ): a `Popover` under `anchor` on a wider screen, a `BottomSheet` on a phone. The
 * host closes it on Escape and a press outside (`useDismiss` on its own root); it closes itself on
 * Tab out and once Bullseye took the answer.
 */
export function WhoIsThisPanel({
  anchor,
  id,
  onClose,
  ...picker
}: WhoIsThisProps & {
  anchor: HTMLElement | null;
  /** The panel's id, for the opener's `aria-controls`. */
  id: string;
  onClose: (byKeyboard: boolean) => void;
}) {
  const { t } = useTranslation('core');
  const phone = useMediaQuery(PHONE_QUERY);
  const title = t('faces.whoIsThis');
  const content = <WhoIsThis {...picker} />;
  return phone ? (
    <BottomSheet
      title={title}
      onClose={() => {
        onClose(true);
      }}
    >
      {content}
    </BottomSheet>
  ) : (
    <Popover
      anchor={anchor}
      id={id}
      placement="bottom-start"
      role="dialog"
      aria-label={title}
      className={styles.popover}
      onTabOut={() => {
        onClose(true);
      }}
    >
      {content}
    </Popover>
  );
}
