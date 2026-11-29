import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import {
  PROBLEM_FACE_GROUP_LINKED,
  type FaceIdentitySummary,
  type FaceSampleResolve,
} from '../../api/types';
import { Button } from '../../components/Button';
import { EmptyState } from '../../components/EmptyState';
import { LoadFailure } from '../../components/LoadFailure';
import { Modal, ModalActions } from '../../components/Modal';
import { useSaveFailures } from '../../components/saveFailure';
import { Select } from '../../components/Select';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { TextInput } from '../../components/TextInput';
import { KIND_ICONS } from '../../events/EventGlyph';
import { ErrorAlert } from '../../screens/ErrorAlert';
import { describeError } from '../../screens/errors';
import { fieldRefusal, reasonOf } from './parts';
import styles from './faces.module.css';

/**
 * Add to person (the faces docs' first gap): a face, or a group of unknown faces, added as samples
 * of a person the manager picks from the people Bullseye shows them (a `Select`, the first one
 * picked), through the samples API; the 20-sample cap and its lowest-quality rule are Bullseye's.
 * Add is busy on itself and the dialog closes on success; a refusal is marked on it. When Bullseye
 * answers that the face names someone else (409, `linkedPerson`), the dialog says so in a muted line
 * and asks: Add to them (primary) or Add to the person picked anyway, each busy and refused on
 * itself; never added silently. With `create`, New person is the first choice (its own group, a
 * hairline before the people): picked, a Name field shows and Add makes that person from the faces
 * through the naming endpoint, as a new person even when they look like someone (owner,
 * 2026-11-29); with no one enrolled it is picked at once.
 */
export function AddToPersonDialog({
  exclude,
  submit,
  create,
  onDone,
  onClose,
}: {
  /** A person not offered: the one whose sample this face already is. */
  exclude?: string;
  /** Adds to the person; `resolve` answers a face linked to someone else. */
  submit: (identityId: string, resolve?: FaceSampleResolve) => Promise<unknown>;
  /** Makes a new person named so from the faces; offered as New person when given. */
  create?: (name: string) => Promise<unknown>;
  onDone: () => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [people, setPeople] = useState<FaceIdentitySummary[] | null>(null);
  const [failure, setFailure] = useState<{ error: unknown } | null>(null);
  const [round, setRound] = useState(0);
  const [picked, setPicked] = useState('');
  const [busy, setBusy] = useState<string | null>(null);
  const [linked, setLinked] = useState<{ id: string; name: string } | null>(null);
  const [name, setName] = useState('');
  const [nameError, setNameError] = useState<string | null>(null);
  const offersNew = create !== undefined;
  const nameField = useRef<HTMLInputElement>(null);
  const failures = useSaveFailures();
  const title = t('faces.addToPerson');

  useEffect(() => {
    let alive = true;
    api.listFaceIdentities().then(
      (found) => {
        if (!alive) return;
        const offered = found.filter((one) => one.id !== exclude);
        setPeople(offered);
        setPicked((was) =>
          offered.some((one) => one.id === was) || (offersNew && was === NEW_PERSON)
            ? was
            : (offered[0]?.id ?? (offersNew ? NEW_PERSON : '')),
        );
        setFailure(null);
      },
      (error: unknown) => {
        if (alive) setFailure({ error });
      },
    );
    return () => {
      alive = false;
    };
  }, [api, exclude, round, offersNew]);

  const pickedName = people?.find((one) => one.id === picked)?.name ?? '';

  /** One answer, busy and refused on its own button (`key`). */
  async function add(key: string, label: string, identityId: string, resolve?: FaceSampleResolve) {
    if (busy !== null || identityId === '') return;
    failures.succeed(key);
    setBusy(key);
    try {
      await submit(identityId, resolve);
      onDone();
    } catch (refused) {
      setBusy(null);
      const person =
        refused instanceof ApiError && refused.problem.type === PROBLEM_FACE_GROUP_LINKED
          ? refused.problem.linkedPerson
          : undefined;
      if (person !== undefined && resolve === undefined) {
        setLinked(person);
        return;
      }
      failures.fail(
        key,
        label,
        fieldRefusal(refused, 'sightingId') ??
          fieldRefusal(refused, 'identityId') ??
          reasonOf(refused),
      );
    }
  }

  /** New person: a name first, then the faces made that person; a refused name is said under it. */
  async function makeNew() {
    if (busy !== null || create === undefined) return;
    if (name.trim() === '') {
      setNameError(t('faces.nameIt'));
      return;
    }
    setNameError(null);
    failures.succeed('add');
    setBusy('add');
    try {
      await create(name.trim());
      onDone();
    } catch (refused) {
      setBusy(null);
      const field = fieldRefusal(refused, 'name');
      if (field !== null) setNameError(field);
      else failures.fail('add', t('faces.add'), reasonOf(refused));
    }
  }

  const making = picked === NEW_PERSON;
  // New person asks a name next: the focus moves to it once it shows.
  const [named, setNamed] = useState(false);
  useEffect(() => {
    if (making && named) nameField.current?.focus();
  }, [making, named]);
  const options = [
    ...(offersNew ? [{ value: NEW_PERSON, label: t('faces.newPerson'), group: 'new' }] : []),
    ...(people ?? []).map((one) => ({ value: one.id, label: one.name, group: 'people' })),
  ];
  const addToLinked = linked === null ? '' : t('faces.addTo', { name: linked.name });
  const addAnyway = t('faces.addToAnyway', { name: pickedName });
  return (
    <Modal title={title} onClose={onClose} compact>
      <form
        className={styles.form}
        aria-label={title}
        onSubmit={(event) => {
          event.preventDefault();
          if (linked !== null) return;
          if (making) void makeNew();
          else void add('add', t('faces.add'), picked);
        }}
      >
        {failure !== null && (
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
        )}
        {failure === null &&
          (people === null ? (
            <SkeletonGroup label={t('faces.person')}>
              <Skeleton width="60%" />
            </SkeletonGroup>
          ) : options.length === 0 ? (
            <EmptyState icon={KIND_ICONS.face} compact>
              {t('faces.noOneToAddTo')}
            </EmptyState>
          ) : (
            <Select
              label={t('faces.person')}
              options={options}
              value={picked}
              disabled={linked !== null}
              onChange={(event) => {
                setPicked(event.target.value);
                setNamed(event.target.value === NEW_PERSON);
                setNameError(null);
              }}
            />
          ))}
        {failure === null && making && (
          <TextInput
            ref={nameField}
            label={t('faces.name')}
            value={name}
            maxLength={64}
            placeholder={t('faces.nameHint')}
            error={nameError ?? undefined}
            onChange={(event) => {
              setName(event.target.value);
            }}
          />
        )}
        {linked !== null && (
          <p className={styles.hint}>{t('faces.looksLike', { name: linked.name })}</p>
        )}
        {failures.announcer}
        <ModalActions>
          {linked === null ? (
            <>
              <Button block onClick={onClose}>
                {t('faces.cancel')}
              </Button>
              <Button
                block
                variant="primary"
                type="submit"
                disabled={picked === ''}
                busy={busy === 'add'}
                saveFailure={failures.of('add')}
              >
                {t('faces.add')}
              </Button>
            </>
          ) : (
            <>
              <Button
                block
                busy={busy === 'anyway'}
                saveFailure={failures.of('anyway')}
                onClick={() => void add('anyway', addAnyway, picked, 'addAnyway')}
              >
                {addAnyway}
              </Button>
              <Button
                block
                variant="primary"
                busy={busy === 'linked'}
                saveFailure={failures.of('linked')}
                onClick={() => void add('linked', addToLinked, linked.id)}
              >
                {addToLinked}
              </Button>
            </>
          )}
        </ModalActions>
      </form>
    </Modal>
  );
}

/** The Select's value for New person: never a person's id (ids are 32 hex characters). */
const NEW_PERSON = 'new-person';
