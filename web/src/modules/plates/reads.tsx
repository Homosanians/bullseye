import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { KeyValueList } from '../../components/SidePanel';
import type { ReadProps, ReadsModule } from '../searchFilters';
import { regionNames } from './regionNames';
import manifest from './manifest.json';
import { matchWords, MatchedPlate } from './matchedPlate';
import { formatWords } from './readWords';
import { useReadOf } from './readsOf';
import { useAddToList } from './useAddToList';
import readStyles from './plateReads.module.css';

/** The module's read events (`server_analytics.plate`), and the labels whose tracks it reads. */
const OWN_EVENTS: ReadonlySet<string> = new Set(manifest.eventKinds);
const READ_LABELS: ReadonlySet<string> = new Set(manifest.tier2.labels);

/**
 * What the plates module read of an event's object, where a result or a feed row shows it
 * (design-system/patterns/events.md › A module's read): the plate as read in the mono face, its
 * format in words on a muted line, and the confidence in a word (`Unsure` marked, `Sure` plain),
 * never a percentage. In a card, a row and the feed it is words inside the result's own press; in
 * the event's details it is a list of facts with the lists it is on and an administrator's Add to
 * list. Nothing for a track it did not read, nor while it is asked.
 */
function PlateOfObject({ objectId, label, source, kind, place, searched }: ReadProps) {
  const { t, i18n } = useTranslation('core');
  const regions = useMemo(() => regionNames(i18n.language), [i18n.language]);
  const ours = OWN_EVENTS.has(`${source}.${kind}`) || (label !== null && READ_LABELS.has(label));
  // A search result's read is the one its text found, with how (a part, a near match), as the Plates list says it.
  const text = searched?.text !== undefined && searched.text !== '' ? searched.text : undefined;
  const { read, reload } = useReadOf(ours ? objectId : null, text);
  const adding = useAddToList(reload);
  if (!read) return null;

  const format = formatWords(read, t, regions);
  const match = matchWords(read, t);
  const sure =
    read.low === true ? (
      <Badge tone="warning">{t('plates.unsure')}</Badge>
    ) : (
      <span className={readStyles.meta}>{t('plates.sure')}</span>
    );

  if (place !== 'details') {
    return (
      <span className={readStyles.resultRead} data-place={place} data-testid="module-read">
        <span className={readStyles.resultPlate}>
          <span className="sr-only">{t('plates.plate')} </span>
          <MatchedPlate read={read} />
        </span>
        <span className={readStyles.resultFacts}>
          {match !== null && <span className={readStyles.meta}>{match}</span>}
          {format !== null && <span className={readStyles.meta}>{format}</span>}
          {sure}
        </span>
      </span>
    );
  }

  return (
    <div className={readStyles.detailsRead} data-testid="module-read">
      <KeyValueList
        items={[
          {
            key: 'plate',
            label: t('plates.plate'),
            value: (
              <span className={readStyles.resultPlate}>
                <MatchedPlate read={read} />
              </span>
            ),
          },
          ...(match === null ? [] : [{ key: 'match', label: t('plates.match'), value: match }]),
          ...(format === null ? [] : [{ key: 'format', label: t('plates.format'), value: format }]),
          { key: 'sure', label: t('plates.confidence'), value: sure },
          ...(read.lists.length === 0
            ? []
            : [
                {
                  key: 'lists',
                  label: t('plates.lists'),
                  value: (
                    <span className={readStyles.on}>
                      {read.lists.map((list) => (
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
      {adding.may && (
        <Button
          variant="link"
          className={readStyles.addToList}
          onClick={() => {
            adding.open(read);
          }}
        >
          {t('plates.addToList')}
        </Button>
      )}
      {adding.dialog}
    </div>
  );
}

export const READ: ReadsModule['READ'] = {
  Read: PlateOfObject,
  owns: (source, kind) => OWN_EVENTS.has(`${source}.${kind}`),
};
