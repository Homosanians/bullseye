import { useState } from 'react';
import type { StorageHealth } from '../../api/types';
import { SegmentedControl } from '../../components/SegmentedControl';
import { UsageBar } from '../../components/UsageBar';
import { formatLastEvent } from '../format';
import { oldestFootage, storageSegments, type StorageView } from './storageSegments';
import styles from './settings.module.css';
import { useCameraNames } from './useCameraNames';

const VIEW_KEY = 'bullseye.storage-view';

function readView(): StorageView {
  try {
    return window.localStorage.getItem(VIEW_KEY) === 'camera' ? 'camera' : 'quality';
  } catch {
    return 'quality';
  }
}

function rememberView(view: StorageView) {
  try {
    window.localStorage.setItem(VIEW_KEY, view);
  } catch {
    // Storage blocked: the choice lasts until the page is left.
  }
}

const VIEWS = [
  { value: 'quality', label: 'By quality' },
  { value: 'camera', label: 'By camera' },
];

/**
 * The storage overview: one thin bar of the volume, coloured by quality or by camera (the choice
 * is remembered in this browser), a legend with the sizes, and the age of the oldest recording.
 * The Retention page and the Storage tab both draw it, so that they match.
 */
export function StorageOverview({
  storage,
  format,
  label = 'Recordings volume',
  detailed = false,
  marker,
}: {
  storage: StorageHealth;
  format: (bytes: number) => string;
  label?: string;
  /** The Storage tab's reading, with the space beyond the limit. */
  detailed?: boolean;
  marker?: { value: number; label: string };
}) {
  const [view, setView] = useState<StorageView>(readView);
  // The time the age is counted from: when the bar was drawn first.
  const [now] = useState(() => Date.now());
  const hasStreams = storage.streams.length > 0;
  const names = useCameraNames(hasStreams && view === 'camera');
  const oldest = oldestFootage(storage.streams);
  return (
    <div className={styles.overview}>
      {hasStreams && (
        <div className={styles.overviewHead}>
          <SegmentedControl
            label="Colour the storage bar"
            variant="track"
            options={VIEWS}
            value={view}
            onChange={(next) => {
              setView(next as StorageView);
              rememberView(next as StorageView);
            }}
          />
        </div>
      )}
      <UsageBar
        label={label}
        format={format}
        segments={storageSegments(storage, { view, names, format, detailed })}
        marker={marker}
        legendEnd={oldest ? `Oldest recording: ${formatLastEvent(oldest, now)}` : undefined}
      />
    </div>
  );
}
