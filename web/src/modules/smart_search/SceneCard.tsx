import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import type { EventHit, SmartSearchItem } from '../../api/types';
import { ResultCard } from '../../screens/search/ResultCard';
import { ResultRow } from '../../screens/search/ResultRow';
import { formatClock } from '../../time/boxTime';
import { ReasonLine } from './ReasonLine';

/** "Scene, 4:24 AM to 6:53 AM": what a scene is, in the player's header and its details. */
export function useSceneWhat(): (item: SmartSearchItem) => string {
  const { t } = useTranslation('smart_search');
  return useCallback(
    (item: SmartSearchItem) =>
      t('search.sceneWhat', { from: formatClock(item.from), to: formatClock(item.to) }),
    [t],
  );
}

/**
 * A scene result (1g D7, Task 13): the whole picture of a camera over a span ("4:24 AM to 6:53 AM",
 * a parked car's still scene), drawn as any result, a card or a phone's row, its kind "Scene" once
 * (the result's own kind word), then its span and its reason. A press opens the player at its start.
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
  const { t } = useTranslation('smart_search');
  const reason = (
    <>
      <span>{t('search.span', { from: formatClock(item.from), to: formatClock(item.to) })}</span>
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
