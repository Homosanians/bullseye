import { useTranslation } from 'react-i18next';
import type { EventHit, SmartSearchItem } from '../../api/types';
import { Badge } from '../../components/Badge';
import { ResultCard } from '../../screens/search/ResultCard';
import { ResultRow } from '../../screens/search/ResultRow';
import { formatClock } from '../../time/boxTime';
import { ReasonLine } from './ReasonLine';

/**
 * A scene result (1g D7, Task 13): the whole picture of a camera over a span ("14:05 to 16:30", a
 * parked car's still scene), drawn as any result with "Scene" as a `Badge` and its span before its
 * reason. A press opens the player at its start.
 */
export function SceneCard({
  item,
  hit,
  view,
  cameraName,
  selected,
  onOpen,
}: {
  item: SmartSearchItem;
  hit: EventHit;
  view: 'list' | 'grid';
  cameraName: string;
  selected: boolean;
  onOpen: (hit: EventHit) => void;
}) {
  const { t } = useTranslation('core');
  const reason = (
    <>
      <Badge tone="neutral">{t('rankedSearch.scene')}</Badge>
      <span>
        {t('rankedSearch.span', { from: formatClock(item.from), to: formatClock(item.to) })}
      </span>
      <ReasonLine item={item} />
    </>
  );
  const Result = view === 'grid' ? ResultCard : ResultRow;
  return (
    <Result
      hit={hit}
      cameraName={cameraName}
      onOpen={onOpen}
      tag={null}
      selected={selected}
      reason={reason}
    />
  );
}
