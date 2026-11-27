import { Plus } from 'lucide-react';
import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type {
  FaceIdentity,
  FaceIdentitySummary,
  FacePhotoCheck,
  FaceSample,
} from '../../api/types';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { Card } from '../../components/Card';
import { ConfirmAction } from '../../components/ConfirmDialog';
import { EmptyState } from '../../components/EmptyState';
import { Icon } from '../../components/Icon';
import { Modal, ModalActions } from '../../components/Modal';
import { useSaveFailures } from '../../components/saveFailure';
import { Select } from '../../components/Select';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { KIND_ICONS } from '../../events/EventGlyph';
import { ErrorAlert } from '../../screens/ErrorAlert';
import { useFacesAccess } from './access';
import { AddToPersonDialog } from './AddToPersonDialog';
import { FacePhotoDialog, FacePhotoPicker } from './FacePhoto';
import { FacePicture, NameDialog, reasonOf } from './parts';
import styles from './faces.module.css';

/** The most samples one person keeps (1h D8); a merge past it drops the lowest quality. */
const MOST_SAMPLES = 20;

/**
 * "Merge into…" (1h Task 16b): the person is merged into one picked from the other people the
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

/**
 * One person: their samples (each its own face, never averaged), the lists they are on, and a
 * faces manager's Rename, Upload a photo, Merge into, Delete, and a sample's Remove and Add to
 * person (a sample cut from a sighting, added to someone else). Merge and Delete ask first and say
 * everything that goes with them; each button is busy while Bullseye answers and carries its
 * refusal.
 */
function PersonCard({
  person,
  others,
  onChanged,
}: {
  person: FaceIdentitySummary;
  others: FaceIdentitySummary[];
  onChanged: () => void;
}) {
  const { t, i18n } = useTranslation('core');
  const api = useApi();
  const { canManage } = useFacesAccess();
  const [detail, setDetail] = useState<FaceIdentity | null>(null);
  const [renaming, setRenaming] = useState(false);
  const [uploading, setUploading] = useState(false);
  const [moving, setMoving] = useState<FaceSample | null>(null);
  const [merging, setMerging] = useState(false);
  const [removing, setRemoving] = useState<string | null>(null);
  const [round, setRound] = useState(0);
  const failures = useSaveFailures();
  const day = new Intl.DateTimeFormat(i18n.language, { dateStyle: 'medium' });

  useEffect(() => {
    let alive = true;
    api.getFaceIdentity(person.id).then(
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
  }, [api, person.id, person.sampleCount, round]);

  async function removeSample(sampleId: string) {
    setRemoving(sampleId);
    failures.succeed(sampleId);
    try {
      await api.removeFaceSample(person.id, sampleId);
      setRound((was) => was + 1);
      onChanged();
    } catch (refused) {
      failures.fail(sampleId, t('faces.removeSample'), reasonOf(refused));
    } finally {
      setRemoving(null);
    }
  }

  return (
    <Card
      title={person.name}
      action={
        canManage && (
          <span className={styles.actions}>
            <Button
              variant="link"
              onClick={() => {
                setRenaming(true);
              }}
            >
              {t('faces.rename')}
            </Button>
            <Button
              variant="link"
              onClick={() => {
                setUploading(true);
              }}
            >
              {t('faces.uploadPhoto')}
            </Button>
            <Button
              variant="link"
              onClick={() => {
                setMerging(true);
              }}
            >
              {t('faces.mergeInto')}
            </Button>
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
                  onChanged();
                } catch (refused) {
                  failures.fail('delete', t('faces.delete'), reasonOf(refused));
                }
              }}
            >
              {t('faces.deletePerson', { name: person.name, count: person.sampleCount })}
            </ConfirmAction>
          </span>
        )
      }
    >
      <p className={styles.facts}>
        <span>{t('faces.samples', { count: person.sampleCount })}</span>
        {person.lists.map((list) => (
          <Badge key={list.id} tone="neutral">
            {list.name}
          </Badge>
        ))}
      </p>
      {person.sampleCount === 0 && <p className={styles.hint}>{t('faces.noSamplesHint')}</p>}
      {person.sampleCount > 0 &&
        (detail === null ? (
          <SkeletonGroup label={t('faces.samplesOf', { name: person.name })}>
            <Skeleton shape="block" height={72} width="72px" />
          </SkeletonGroup>
        ) : (
          <ul className={styles.samples} aria-label={t('faces.samplesOf', { name: person.name })}>
            {detail.samples.map((sample) => (
              <li key={sample.id} className={styles.sample}>
                <FacePicture
                  className={styles.face}
                  url={sample.cropUrl}
                  who={t('faces.sampleOf', { name: person.name })}
                  when={t('faces.addedAt', { time: day.format(new Date(sample.addedAt)) })}
                />
                {canManage && (
                  <Button
                    variant="link"
                    busy={removing === sample.id}
                    saveFailure={failures.of(sample.id)}
                    aria-label={t('faces.removeSampleNamed', { name: person.name })}
                    onClick={() => void removeSample(sample.id)}
                  >
                    {t('faces.removeSample')}
                  </Button>
                )}
                {canManage && sample.sightingId !== null && (
                  <Button
                    variant="link"
                    aria-label={t('faces.addSampleToPerson', { name: person.name })}
                    onClick={() => {
                      setMoving(sample);
                    }}
                  >
                    {t('faces.addToPerson')}
                  </Button>
                )}
              </li>
            ))}
          </ul>
        ))}
      {failures.announcer}
      {uploading && (
        <FacePhotoDialog
          person={person}
          onDone={() => {
            setUploading(false);
            setRound((was) => was + 1);
            onChanged();
          }}
          onClose={() => {
            setUploading(false);
          }}
        />
      )}
      {moving?.sightingId != null && (
        <AddToPersonDialog
          exclude={person.id}
          submit={(identityId, resolve) =>
            api.addFaceSample(identityId, {
              sightingId: moving.sightingId ?? '',
              ...(resolve === undefined ? {} : { resolve }),
            })
          }
          onDone={() => {
            setMoving(null);
            onChanged();
          }}
          onClose={() => {
            setMoving(null);
          }}
        />
      )}
      {renaming && (
        <NameDialog
          title={t('faces.renameNamed', { name: person.name })}
          initial={person.name}
          action={t('faces.save')}
          onSave={async (name) => {
            await api.saveFaceIdentity(person.id, { name });
            setRenaming(false);
            onChanged();
          }}
          onClose={() => {
            setRenaming(false);
          }}
        />
      )}
      {merging && (
        <MergeDialog
          person={person}
          others={others}
          onMerged={() => {
            setMerging(false);
            onChanged();
          }}
          onClose={() => {
            setMerging(false);
          }}
        />
      )}
    </Card>
  );
}

/**
 * The People tab (the faces feature: view reads, manage changes): everyone enrolled, each with
 * their samples and lists. A person is made here by name, from a photo or not (1h Q6); their
 * samples come from faces Bullseye saw (Add to list or Add to person on a face or a group) and
 * from uploaded photos.
 */
export function FacePeople() {
  const { t } = useTranslation('core');
  const api = useApi();
  const { canManage } = useFacesAccess();
  const [people, setPeople] = useState<FaceIdentitySummary[] | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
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
        if (alive) setFailure(reasonOf(error));
      },
    );
    return () => {
      alive = false;
    };
  }, [api, round]);

  return (
    <>
      {canManage && (
        <div className={styles.head}>
          <Button
            variant="primary"
            onClick={() => {
              setMaking(true);
            }}
          >
            <Icon icon={Plus} size="sm" /> {t('faces.newPerson')}
          </Button>
        </div>
      )}
      {failure !== null && <ErrorAlert>{failure}</ErrorAlert>}
      {people === null && failure === null && (
        <SkeletonGroup label={t('faces.peopleTab')}>
          <Skeleton shape="block" height={96} />
        </SkeletonGroup>
      )}
      {people !== null &&
        (people.length === 0 ? (
          <EmptyState icon={KIND_ICONS.face}>{t('faces.noPeople')}</EmptyState>
        ) : (
          <div className={styles.cards}>
            {people.map((person) => (
              <PersonCard
                key={person.id}
                person={person}
                others={people.filter((one) => one.id !== person.id)}
                onChanged={changed}
              />
            ))}
          </div>
        ))}
      {making && (
        <NameDialog
          title={t('faces.newPerson')}
          action={t('faces.create')}
          placeholder={t('faces.nameHint')}
          onSave={async (name) => {
            // With a photo whose face was shown, the person is made from it (1h Q6); else by name alone.
            if (photo === null) await api.createFaceIdentity({ name });
            else await api.enrolFacePhoto({ token: photo.token, name });
            setMaking(false);
            setPhoto(null);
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
