import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { FaceSighting, FaceVerdict } from '../../api/types';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { useSaveFailures } from '../../components/saveFailure';
import { KeyValueList } from '../../components/SidePanel';
import type { ReadProps, ReadsModule } from '../searchFilters';
import { useFacesAccess } from './access';
import manifest from './manifest.json';
import { faceClaimWords, faceQualityWords, reasonOf, sampleRefusalWords } from './parts';
import { useSightingOf } from './sightingsOf';
import { WhoIsThisButton } from './WhoIsThis';
import styles from './faces.module.css';

/** The module's face events (`server_analytics.face`), and the labels whose tracks it reads. */
const OWN_EVENTS: ReadonlySet<string> = new Set(manifest.eventKinds);
const READ_LABELS: ReadonlySet<string> = new Set(manifest.tier2.labels);

/**
 * A manager's review of a face's claim (1h D10): Right person and Wrong person, each busy on
 * itself while Bullseye saves it and pressed once saved; a refusal is marked on the button that
 * asked. Reviews feed the calibration of the threshold.
 */
function Review({ sighting }: { sighting: FaceSighting }) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [saved, setSaved] = useState<FaceVerdict | null>(null);
  const [saving, setSaving] = useState<FaceVerdict | null>(null);
  const failures = useSaveFailures();

  async function review(verdict: FaceVerdict, label: string) {
    if (saving !== null) return;
    failures.succeed(verdict);
    setSaving(verdict);
    try {
      await api.setFaceVerdict(sighting.id, verdict);
      setSaved(verdict);
    } catch (refused) {
      failures.fail(verdict, label, reasonOf(refused));
    } finally {
      setSaving(null);
    }
  }

  const right = t('faces.rightPerson');
  const wrong = t('faces.wrongPerson');
  return (
    <div className={styles.review} role="group" aria-label={t('faces.review')}>
      <Button
        aria-pressed={saved === 'right'}
        busy={saving === 'right'}
        saveFailure={failures.of('right')}
        onClick={() => void review('right', right)}
      >
        {right}
      </Button>
      <Button
        aria-pressed={saved === 'wrong'}
        busy={saving === 'wrong'}
        saveFailure={failures.of('wrong')}
        onClick={() => void review('wrong', wrong)}
      >
        {wrong}
      </Button>
      {failures.announcer}
    </div>
  );
}

/**
 * What the faces module saw of an event's track, where a result, a review item or a feed row
 * shows it (design-system/components.md › Identity claims): the person a face named, in bold, with
 * its claim on the line under it ("face 82%, likely": the method, the whole percent and the word),
 * or **Unknown** (**Face unclear** for a face under the recognition floor), a middle-tier suggestion
 * on its own muted line, never in the name's place. In the event's details it is a list of facts
 * with the face's quality (and why it is unclear), the lists the person is on, a manager's Who is
 * this? (any face, named or not: the one picker, the person it names first) and Right person /
 * Wrong person for a face that names or suggests someone. Only for a user with the faces feature, and only a face Bullseye lets them see (its
 * camera's recordings); nothing for a track with no face.
 */
function FaceOfObject({ objectId, label, source, kind, place }: ReadProps) {
  const { t, i18n } = useTranslation('core');
  const { canView, canManage } = useFacesAccess();
  const ours = OWN_EVENTS.has(`${source}.${kind}`) || (label !== null && READ_LABELS.has(label));
  const { sighting, reload } = useSightingOf(ours && canView ? objectId : null);
  if (!sighting) return null;

  const words = faceClaimWords(sighting, t, i18n.language);
  const who = words.who;
  const lists = words.name === null ? [] : sighting.lists;

  if (place !== 'details') {
    return (
      <span className={styles.claimRead} data-place={place} data-testid="module-read">
        <span className={styles.who}>
          <span className="sr-only">{t('faces.person')} </span>
          {who}
        </span>
        {words.claim !== null && <span className={styles.claim}>{words.claim}</span>}
        {words.suggestion !== null && <span className={styles.meta}>{words.suggestion}</span>}
      </span>
    );
  }

  const reviewable = words.claim !== null || words.suggestion !== null;
  // Identify enrols the face: one Bullseye would refuse as a sample says why instead.
  const refusal = sampleRefusalWords(sighting.sample, t);
  return (
    <div className={styles.detailsRead} data-testid="module-read">
      <KeyValueList
        items={[
          {
            key: 'person',
            label: t('faces.person'),
            value: <span className={styles.who}>{who}</span>,
          },
          ...(words.claim === null
            ? []
            : [{ key: 'claim', label: t('faces.howSure'), value: words.claim }]),
          ...(words.suggestion === null
            ? []
            : [{ key: 'suggestion', label: t('faces.suggestionLabel'), value: words.suggestion }]),
          {
            key: 'quality',
            label: t('faces.qualityLabel'),
            value: faceQualityWords(sighting, t, i18n.language),
          },
          ...(lists.length === 0
            ? []
            : [
                {
                  key: 'lists',
                  label: t('faces.listsLabel'),
                  value: (
                    <span className={styles.on}>
                      {lists.map((list) => (
                        <Badge key={list.id} tone="neutral">
                          {list.name}
                        </Badge>
                      ))}
                    </span>
                  ),
                },
              ]),
        ]}
      />
      {/* An unclear face is never offered to identify or review: it names and suggests no one. */}
      {canManage && !words.unclear && (
        <>
          {reviewable && <Review sighting={sighting} />}
          <span className={styles.rowActions}>
            {refusal === null ? (
              <WhoIsThisButton
                className={styles.cardAction}
                target={{ kind: 'sighting', id: sighting.id }}
                looksLike={words.name === null ? null : sighting.identity}
                onDone={reload}
              />
            ) : (
              <span className={styles.meta}>{refusal}</span>
            )}
          </span>
        </>
      )}
    </div>
  );
}

export const READ: ReadsModule['READ'] = {
  Read: FaceOfObject,
  owns: (source, kind) => OWN_EVENTS.has(`${source}.${kind}`),
};
