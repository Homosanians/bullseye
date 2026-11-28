import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { FaceSighting, Me } from '../../api/types';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { EmptyState } from '../../components/EmptyState';
import { InfoTip } from '../../components/InfoTip';
import { LoadFailure } from '../../components/LoadFailure';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { KIND_ICONS } from '../../events/EventGlyph';
import { leadInOf, playFromMs } from '../../events/playFrom';
import { ErrorAlert } from '../../screens/ErrorAlert';
import { describeError } from '../../screens/errors';
import { liveHref } from '../../screens/liveAddress';
import { useCameraNames } from '../../screens/settings/useCameraNames';
import { formatDateTime } from '../../time/boxTime';
import { useFacesAccess } from './access';
import { AddToPersonDialog } from './AddToPersonDialog';
import { faceClaimWords, FacePicture } from './parts';
import styles from './faces.module.css';

/**
 * One face of the Recent sightings list (design-system/components.md › Face sightings): the face,
 * the person it names or Unknown, how it was named and how sure ("face 82%, likely"), a middle-tier
 * suggestion on its own muted line (never in the name's place), the camera and the time, and the
 * lists the person is on. The row is a link that plays its moment from Bullseye's lead-in, as a
 * plate read's does; a manager's Add to person sits after it, outside the link.
 */
function SightingRow({
  sighting,
  cameraName,
  me,
  onAddToPerson,
}: {
  sighting: FaceSighting;
  cameraName: string;
  me: Me | null;
  /** A manager's Add to person; none for a viewer. */
  onAddToPerson?: () => void;
}) {
  const { t, i18n } = useTranslation('core');
  const atMs = Date.parse(sighting.at);
  const time = formatDateTime(atMs);
  const words = faceClaimWords(sighting, t, i18n.language);
  const lists = words.name === null ? [] : sighting.lists;

  return (
    <li className={styles.sighting} data-testid={`sighting-${sighting.id}`}>
      <a className={styles.open} href={liveHref(sighting.camera, playFromMs(atMs, leadInOf(me)))}>
        <FacePicture
          className={styles.sightingFace}
          url={sighting.cropUrl}
          who={t('faces.faceOn', { camera: cameraName })}
          when={time}
        />
        <span className={styles.what}>
          <span className={styles.who}>{words.name ?? t('faces.unknown')}</span>
          {words.claim !== null && <span className={styles.claim}>{words.claim}</span>}
          {words.suggestion !== null && <span className={styles.meta}>{words.suggestion}</span>}
          <span className={styles.meta}>{t('faces.where', { camera: cameraName, time })}</span>
        </span>
      </a>
      {lists.length > 0 && (
        <span className={styles.on}>
          {lists.map((list) => (
            <Badge key={list.id} tone="neutral">
              {list.name}
            </Badge>
          ))}
        </span>
      )}
      {onAddToPerson !== undefined && (
        <Button variant="link" onClick={onAddToPerson}>
          {t('faces.addToPerson')}
        </Button>
      )}
    </li>
  );
}

/**
 * The Recent sightings tab (the faces feature at view): the newest faces first, a page at a time,
 * only from the cameras whose recordings the user may watch (Bullseye decides). A press plays the
 * face's moment.
 */
export function FaceSightings() {
  const { t } = useTranslation('core');
  const api = useApi();
  const { me } = usePermissions();
  const { canManage } = useFacesAccess();
  const names = useCameraNames(true);
  const [adding, setAdding] = useState<FaceSighting | null>(null);
  const [sightings, setSightings] = useState<FaceSighting[] | null>(null);
  const [next, setNext] = useState<string | null>(null);
  const [more, setMore] = useState(false);
  const [failure, setFailure] = useState<{ error: unknown } | null>(null);
  const [round, setRound] = useState(0);

  useEffect(() => {
    let alive = true;
    api.listFaceSightings().then(
      (page) => {
        if (!alive) return;
        setSightings(page.items);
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
  }, [api, round]);

  const showMore = useCallback(async () => {
    if (next === null) return;
    setMore(true);
    try {
      const page = await api.listFaceSightings({ cursor: next });
      setSightings((was) => [...(was ?? []), ...page.items]);
      setNext(page.next);
    } catch (error) {
      setFailure({ error });
    } finally {
      setMore(false);
    }
  }, [api, next]);

  return (
    <>
      <div className={styles.head}>
        <InfoTip about={t('faces.sightingsTab')}>{t('faces.sightingsKept')}</InfoTip>
      </div>
      {failure !== null && (
        <LoadFailure
          quiet={sightings !== null && sightings.length > 0}
          error={failure.error}
          onRetry={() => {
            setFailure(null);
            setRound((count) => count + 1);
          }}
        >
          <ErrorAlert>{describeError(failure.error).title}</ErrorAlert>
        </LoadFailure>
      )}
      {sightings === null && failure === null && (
        <SkeletonGroup label={t('faces.sightingsTab')}>
          {[0, 1, 2].map((bone) => (
            <Skeleton key={bone} shape="block" height={72} className={styles.bone} />
          ))}
        </SkeletonGroup>
      )}
      {sightings !== null &&
        (sightings.length === 0 ? (
          <EmptyState icon={KIND_ICONS.face}>{t('faces.noSightings')}</EmptyState>
        ) : (
          <ul className={styles.sightings} aria-label={t('faces.sightingsTab')}>
            {sightings.map((sighting) => (
              <SightingRow
                key={sighting.id}
                sighting={sighting}
                cameraName={names.get(sighting.camera) ?? sighting.camera}
                me={me}
                {...(canManage
                  ? {
                      onAddToPerson: () => {
                        setAdding(sighting);
                      },
                    }
                  : {})}
              />
            ))}
          </ul>
        ))}
      {next !== null && sightings !== null && (
        <Button className={styles.more} busy={more} onClick={() => void showMore()}>
          {t('faces.showMore')}
        </Button>
      )}
      {adding !== null && (
        <AddToPersonDialog
          submit={(identityId, resolve) =>
            api.addFaceSample(identityId, {
              sightingId: adding.id,
              ...(resolve === undefined ? {} : { resolve }),
            })
          }
          create={(name) =>
            api.addFaceToList(adding.id, { name, listIds: [], resolve: 'newPerson' })
          }
          onDone={() => {
            setAdding(null);
            setRound((count) => count + 1);
          }}
          onClose={() => {
            setAdding(null);
          }}
        />
      )}
    </>
  );
}
