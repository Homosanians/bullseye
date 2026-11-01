import { useCallback, useMemo, useRef, useState, type JSX } from 'react';
import { usePermissions } from '../api/permissions';
import type { MetricsRange } from '../api/types';
import { TABLET_QUERY } from '../breakpoints';
import { Chip } from '../components/Chip';
import { SegmentedControl } from '../components/SegmentedControl';
import { Skeleton, SkeletonGroup } from '../components/Skeleton';
import { StatusDot } from '../components/StatusDot';
import { ChartCrosshair } from '../components/TimeChart';
import { PHONE_QUERY, useMediaQuery } from '../components/useMediaQuery';
import { describeError } from './errors';
import { CameraFiguresView } from './system/CameraFigures';
import { Charts } from './system/Charts';
import { Hardware } from './system/Hardware';
import { useSystemMetrics } from './system/useSystemMetrics';
import { Verdicts, type VerdictName } from './system/Verdicts';
import { cameras as camerasWords } from './system/systemWords';
import styles from './system/system.module.css';

const RANGES: readonly { value: MetricsRange; label: string }[] = [
  { value: '1h', label: '1 h' },
  { value: '6h', label: '6 h' },
  { value: '24h', label: '24 h' },
  { value: '7d', label: '7 d' },
];

interface CameraFilter {
  name: VerdictName;
  ids: readonly string[];
}

function scrollBehaviour(): ScrollBehavior {
  return typeof window.matchMedia === 'function' &&
    window.matchMedia('(prefers-reduced-motion: reduce)').matches
    ? 'auto'
    : 'smooth';
}

/**
 * Scrolls the screen's own scrolling box (the shell's main area) so `element` is at its top.
 * Only that box moves: `scrollIntoView` would also scroll the shell and push the top bar away.
 */
function scrollToTop(element: HTMLElement): void {
  let box = element.parentElement;
  while (box && !/(auto|scroll)/.test(getComputedStyle(box).overflowY)) box = box.parentElement;
  // jsdom has no scrolling.
  if (!box || typeof box.scrollTo !== 'function') return;
  const offset = element.getBoundingClientRect().top - box.getBoundingClientRect().top;
  const margin = parseFloat(getComputedStyle(element).scrollMarginTop) || 0;
  box.scrollTo({ top: box.scrollTop + offset - margin, behavior: scrollBehaviour() });
}

/** The page once allowed: verdicts, charts, cameras and hardware, refreshed every 5 s. */
function SystemPage(): JSX.Element {
  const [range, setRange] = useState<MetricsRange>('1h');
  const { data, error } = useSystemMetrics(range);
  const phone = useMediaQuery(PHONE_QUERY);
  const tablet = useMediaQuery(TABLET_QUERY);
  const [filter, setFilter] = useState<CameraFilter | null>(null);
  const camerasRef = useRef<HTMLDivElement>(null);

  const showCameras = useCallback((name: VerdictName, ids: readonly string[]) => {
    setFilter({ name, ids });
    const cameras = camerasRef.current;
    if (cameras) scrollToTop(cameras);
  }, []);

  const allCameras = data?.cameras;
  const shown = useMemo(() => {
    if (!allCameras) return [];
    if (!filter) return allCameras;
    return allCameras.filter((camera) => filter.ids.includes(camera.id));
  }, [allCameras, filter]);

  const live = data !== null && error === null;

  return (
    <div className={styles.page}>
      <div className={styles.toolbar}>
        <span className={styles.live}>
          <StatusDot tone={live ? 'success' : 'neutral'} />
          {live ? 'Live' : 'Not updating'}
        </span>
        <SegmentedControl
          label="Range"
          variant="track"
          options={RANGES}
          value={range}
          onChange={setRange}
        />
      </div>
      {error !== null && (
        <div role="alert" className={styles.error}>
          The figures could not be {data ? 'updated' : 'loaded'}. {describeError(error).title}.
        </div>
      )}
      {data === null ? (
        error === null && (
          <SkeletonGroup label="Loading the figures">
            <div className={styles.verdicts}>
              <Skeleton shape="block" height={96} />
              <Skeleton shape="block" height={96} />
            </div>
          </SkeletonGroup>
        )
      ) : (
        <ChartCrosshair>
          <Verdicts
            recording={data.recording}
            detection={data.detection}
            onShowCameras={showCameras}
          />
          <Charts series={data.series} hardware={data.hardware} cameras={data.cameras} />
          <div ref={camerasRef} className={styles.anchor}>
            <CameraFiguresView
              cameras={shown}
              series={data.series}
              layout={phone ? 'phone' : tablet ? 'tablet' : 'wide'}
              filter={
                filter && (
                  <Chip
                    label={`${filter.name}: ${camerasWords(filter.ids.length)}`}
                    onRemove={() => {
                      setFilter(null);
                    }}
                  />
                )
              }
            />
          </div>
          <Hardware hardware={data.hardware} cameras={data.cameras} nowMs={data.nowUnixMs} />
        </ChartCrosshair>
      )}
    </div>
  );
}

/**
 * The System page: what the bottleneck is and what leads to bad recording or detection. Two
 * verdicts name it, charts over a shared range show the evidence, the cameras table shows where,
 * and the hardware cards what the box has. Administrators only.
 */
export function System(): JSX.Element {
  const { isAdmin } = usePermissions();
  if (!isAdmin) {
    return (
      <div className={styles.page}>
        <p className={styles.quiet}>The System page is for administrators.</p>
      </div>
    );
  }
  return <SystemPage />;
}
