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
import { useSaveFailures } from '../../components/saveFailure';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { KIND_ICONS } from '../../events/EventGlyph';
import { ErrorAlert } from '../../screens/ErrorAlert';
import { useFacesAccess } from './access';
import { AddToPersonDialog } from './AddToPersonDialog';
import { FacePhotoDialog, FacePhotoPicker } from './FacePhoto';
import { FacePicture, NameDialog, reasonOf } from './parts';
import styles from './faces.module.css';

/**
 * One person: their samples (each its own face, never averaged), the lists they are on, and a
 * faces manager's Upload a photo, Rename, Delete, and a sample's Remove and Add to person (a sample
 * cut from a sighting, added to someone else). Delete asks first and says everything that goes with
 * them; each button is busy while Bullseye answers and carries its refusal.
 */
function PersonCard({ person, onChanged }: { person: FaceIdentitySummary; onChanged: () => void }) {
  const { t, i18n } = useTranslation('core');
  const api = useApi();
  const { canManage } = useFacesAccess();
  const [detail, setDetail] = useState<FaceIdentity | null>(null);
  const [renaming, setRenaming] = useState(false);
  const [uploading, setUploading] = useState(false);
  const [moving, setMoving] = useState<FaceSample | null>(null);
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
                setUploading(true);
              }}
            >
              {t('faces.uploadPhoto')}
            </Button>
            <Button
              variant="link"
              onClick={() => {
                setRenaming(true);
              }}
            >
              {t('faces.rename')}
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
              <PersonCard key={person.id} person={person} onChanged={changed} />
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
