import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { SmartSearchAttribute } from '../../api/types';
import { ActionLinks } from '../../components/ActionLinks';
import { KeyValueList } from '../../components/SidePanel';
import { eventsHref, LIST_AS_IS } from '../../screens/events/eventsAddress';
import type { ReadProps, ReadsModule } from '../searchFilters';
import manifest from './manifest.json';
import { attributeName, capital, strengthWord, valueName } from './words';
import styles from './smart_search.module.css';

/** The labels of the tracks Smart search describes. */
const READ_LABELS: ReadonlySet<string> = new Set(manifest.tier2.labels);

/** The way a track went comes from its path, not from a model: there is no "how sure" to say of it. */
const FROM_THE_PATH = 'box_path';

/**
 * What Smart search read of the event's object, in the event's details (its results
 * are on the object's own event, never a card of their own; design-system/patterns/events.md › One
 * event per track): each attribute's surest value at the camera's bar, with how sure in a word. It
 * is read from the object, so a track described before then says it too. Under it, "Find similar"
 * while the object has a vector of the model in use. Nothing elsewhere, for a track it does not
 * describe, or while it is asked.
 */
function DescriptionOfObject({ objectId, label, place }: ReadProps) {
  const { t, i18n } = useTranslation('smart_search');
  const api = useApi();
  const wanted = place === 'details' && label !== null && READ_LABELS.has(label);
  const [read, setRead] = useState<{
    objectId: string;
    attributes: readonly SmartSearchAttribute[];
    canFindSimilar: boolean;
  } | null>(null);

  useEffect(() => {
    if (!wanted) return;
    let live = true;
    api.getSmartSearchObject(objectId).then(
      (answer) => {
        if (live) {
          setRead({
            objectId,
            attributes: answer.attributes,
            canFindSimilar: answer.canFindSimilar === true,
          });
        }
      },
      () => {
        if (live) setRead(null);
      },
    );
    return () => {
      live = false;
    };
  }, [api, objectId, wanted]);

  if (!wanted || read?.objectId !== objectId) return null;

  // The box lists the surest first: the first of each attribute that earned a word is what it says.
  const shown = new Map<string, SmartSearchAttribute>();
  for (const attribute of read.attributes) {
    if (attribute.word !== null && !shown.has(attribute.attribute)) {
      shown.set(attribute.attribute, attribute);
    }
  }
  if (shown.size === 0 && !read.canFindSimilar) return null;

  return (
    <div className={styles.detailsRead} data-testid="module-read">
      {shown.size > 0 && (
        <KeyValueList
          items={[...shown.values()].map(({ attribute, value, word, model }) => {
            const said = capital(
              valueName(t, attribute, value) ?? value.replaceAll('_', ' '),
              i18n.language,
            );
            return {
              key: attribute,
              label: attributeName(t, attribute) ?? attribute.replaceAll('_', ' '),
              value:
                word === null || model === FROM_THE_PATH
                  ? said
                  : t('read.value', { value: said, word: strengthWord(t, word) }),
            };
          })}
        />
      )}
      {read.canFindSimilar && (
        <ActionLinks className={styles.detailsAction}>
          <a href={eventsHref('detections', { ...LIST_AS_IS, similar: objectId })}>
            {t('similar.action')}
          </a>
        </ActionLinks>
      )}
    </div>
  );
}

/**
 * Smart search's read slot. It owns no event: what it reads is added to the object's own detection
 * event, so nothing is folded and the detection stays the one item of its track.
 */
export const READ: ReadsModule['READ'] = {
  Read: DescriptionOfObject,
  owns: () => false,
};
