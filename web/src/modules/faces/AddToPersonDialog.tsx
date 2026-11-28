import { useEffect, useState } from 'react';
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
 * itself; never added silently.
 */
export function AddToPersonDialog({
  exclude,
  submit,
  onDone,
  onClose,
}: {
  /** A person not offered: the one whose sample this face already is. */
  exclude?: string;
  /** Adds to the person; `resolve` answers a face linked to someone else. */
  submit: (identityId: string, resolve?: FaceSampleResolve) => Promise<unknown>;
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
  const failures = useSaveFailures();
  const title = t('faces.addToPerson');

  useEffect(() => {
    let alive = true;
    api.listFaceIdentities().then(
      (found) => {
        if (!alive) return;
        const offered = found.filter((one) => one.id !== exclude);
        setPeople(offered);
        setPicked((was) => (offered.some((one) => one.id === was) ? was : (offered[0]?.id ?? '')));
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

  const addToLinked = linked === null ? '' : t('faces.addTo', { name: linked.name });
  const addAnyway = t('faces.addToAnyway', { name: pickedName });
  return (
    <Modal title={title} onClose={onClose} compact>
      <form
        className={styles.form}
        aria-label={title}
        onSubmit={(event) => {
          event.preventDefault();
          if (linked === null) void add('add', t('faces.add'), picked);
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
          ) : people.length === 0 ? (
            <EmptyState icon={KIND_ICONS.face} compact>
              {t('faces.noOneToAddTo')}
            </EmptyState>
          ) : (
            <Select
              label={t('faces.person')}
              options={people.map((one) => ({ value: one.id, label: one.name }))}
              value={picked}
              disabled={linked !== null}
              onChange={(event) => {
                setPicked(event.target.value);
              }}
            />
          ))}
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
