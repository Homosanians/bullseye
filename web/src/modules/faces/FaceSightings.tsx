import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { FaceSighting, FaceSightingsQuery, Me } from '../../api/types';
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
import { FaceActions, putBackRow, sightingNow } from './corrections';
import { faceClaimWords, FacePicture, sampleRefusalWords } from './parts';
import { WhoIsThisButton } from './WhoIsThis';
import pageStyles from './facesPage.module.css';
import styles from './faces.module.css';

/**
 * One face of the Recent sightings list (design-system/components.md › Face sightings): the face,
 * the person it names or Unknown, how it was named and how sure ("face 82%, likely"), a middle-tier
 * suggestion on its own muted line (never in the name's place), the camera and the time, and the
 * lists the person is on. The row is a link that plays its moment from Bullseye's lead-in, as a
 * plate read's does; a manager's Identify sits after it, outside the link, the person the face
 * names offered first. A face Bullseye may not keep as a sample (under 80 px, marked small, not
 * sharp or frontal) offers no Identify, whose every answer enrols it: a muted line says why. A face
 * too unclear to recognise reads "Face unclear" in the name's place and offers nothing; its quality
 * and why are in the event's details, never on the row. A named face shows the person's sample its
 * name matched beside the claim, and a manager's "⋯" offers Not <name> and Move to…
 * in Identify's place; the row is then put back as Bullseye says it is now.
 */
function SightingRow({
  sighting,
  cameraName,
  me,
  failed = null,
  onNamed,
}: {
  sighting: FaceSighting;
  cameraName: string;
  me: Me | null;
  /** A part of the last correction that did not take (a matched sample not removed), in words. */
  failed?: string | null;
  /**
   * A manager's Identify, Not and Move, and what follows: the row as it is now (`answer`), or
   * undefined to ask for it, and what did not take. None for a viewer.
   */
  onNamed?: (answer?: FaceSighting | null, failed?: string) => void;
}) {
  const { t, i18n } = useTranslation('core');
  const atMs = Date.parse(sighting.at);
  const time = formatDateTime(atMs);
  const words = faceClaimWords(sighting, t, i18n.language);
  const lists = words.name === null ? [] : sighting.lists;
  // Every answer of Identify on a face enrols it: a face Bullseye would refuse says why instead.
  const refusal = sampleRefusalWords(sighting.sample, t);

  return (
    <li className={styles.sighting} data-testid={`sighting-${sighting.id}`}>
      <a className={styles.open} href={liveHref(sighting.camera, playFromMs(atMs, leadInOf(me)))}>
        <FacePicture
          className={pageStyles.sightingFace}
          url={sighting.cropUrl}
          who={t('faces.faceOn', { camera: cameraName })}
          when={time}
        />
        <span className={styles.what}>
          <span className={styles.who}>{words.who}</span>
          {words.claim !== null && (
            <span className={pageStyles.claimLine}>
              <span className={styles.claim}>{words.claim}</span>
              {words.name !== null && sighting.matchedSample !== null && (
                <span
                  className={pageStyles.matched}
                  role="img"
                  aria-label={t('faces.matchedSampleOf', { name: words.name })}
                >
                  <FacePicture url={sighting.matchedSample.cropUrl} who={words.name} when="" />
                </span>
              )}
            </span>
          )}
          {words.suggestion !== null && <span className={styles.meta}>{words.suggestion}</span>}
          <span className={styles.meta}>{t('faces.where', { camera: cameraName, time })}</span>
        </span>
      </a>
      {failed !== null && (
        <span className={pageStyles.failed} role="alert">
          {failed}
        </span>
      )}
      {lists.length > 0 && (
        <span className={styles.on}>
          {lists.map((list) => (
            <Badge key={list.id} tone="neutral">
              {list.name}
            </Badge>
          ))}
        </span>
      )}
      {/* An unclear face is never offered to identify; its name already says why. */}
      {onNamed !== undefined && words.name !== null && sighting.identity !== null ? (
        <>
          {refusal !== null && <span className={styles.meta}>{refusal}</span>}
          <FaceActions
            id={sighting.id}
            person={sighting.identity}
            matched={sighting.matchedSample}
            heldAsSample={sighting.heldAsSample}
            blocked={refusal}
            onChanged={onNamed}
          />
        </>
      ) : (
        onNamed !== undefined &&
        !words.unclear &&
        (refusal === null ? (
          <WhoIsThisButton
            target={{ kind: 'sighting', id: sighting.id }}
            onDone={() => {
              onNamed();
            }}
          />
        ) : (
          <span className={styles.meta}>{refusal}</span>
        ))
      )}
    </li>
  );
}

/** No filter: every face. One object, so the list is not read again on every draw. */
const NO_FILTER: FaceSightingsQuery = {};

/**
 * The Recent sightings tab (the faces feature at view): the newest faces first, a page at a time,
 * only from the cameras whose recordings the user may watch (Bullseye decides). A press plays the
 * face's moment. `query` filters the list (none: every face); a row edited so the filter no longer
 * finds it leaves the list in place.
 */
export function FaceSightings({ query = NO_FILTER }: { query?: FaceSightingsQuery }) {
  const { t } = useTranslation('core');
  const api = useApi();
  const { me } = usePermissions();
  const { canManage } = useFacesAccess();
  const names = useCameraNames(true);
  const [sightings, setSightings] = useState<FaceSighting[] | null>(null);
  const [next, setNext] = useState<string | null>(null);
  const [more, setMore] = useState(false);
  const [failure, setFailure] = useState<{ error: unknown } | null>(null);
  const [round, setRound] = useState(0);
  const [failedOn, setFailedOn] = useState<Readonly<Record<string, string>>>({});

  useEffect(() => {
    let alive = true;
    api.listFaceSightings(query).then(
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
  }, [api, query, round]);

  // An edit on a row puts that row back as Bullseye says it is now, or takes it out once the filter
  // no longer finds it: the pages read and the place in the list stay (never
  // reload and jump to the top).
  const putBack = useCallback(
    async (sighting: FaceSighting, answer?: FaceSighting | null, failed?: string) => {
      // What did not take is said on the row until its next correction.
      setFailedOn((was) => {
        const rest = Object.fromEntries(Object.entries(was).filter(([id]) => id !== sighting.id));
        return failed === undefined ? rest : { ...rest, [sighting.id]: failed };
      });
      try {
        const now = answer === undefined ? await sightingNow(api, sighting) : answer;
        setSightings((was) => was && putBackRow(was, sighting, now, query));
      } catch (error) {
        setFailure({ error });
      }
    },
    [api, query],
  );

  const showMore = useCallback(async () => {
    if (next === null) return;
    setMore(true);
    try {
      const page = await api.listFaceSightings({ ...query, cursor: next });
      setSightings((was) => [...(was ?? []), ...page.items]);
      setNext(page.next);
    } catch (error) {
      setFailure({ error });
    } finally {
      setMore(false);
    }
  }, [api, next, query]);

  return (
    <>
      <div className={pageStyles.head}>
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
            <Skeleton key={bone} shape="block" height={72} className={pageStyles.bone} />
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
                failed={failedOn[sighting.id] ?? null}
                {...(canManage
                  ? {
                      onNamed: (answer?: FaceSighting | null, failed?: string) => {
                        void putBack(sighting, answer, failed);
                      },
                    }
                  : {})}
              />
            ))}
          </ul>
        ))}
      {next !== null && sightings !== null && (
        <Button className={pageStyles.more} busy={more} onClick={() => void showMore()}>
          {t('faces.showMore')}
        </Button>
      )}
    </>
  );
}
