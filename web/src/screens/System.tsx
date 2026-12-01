import { Camera, SearchX } from 'lucide-react';
import { useCallback, useEffect, useMemo, useRef, useState, type JSX } from 'react';
import { useApi } from '../api/context';
import { usePermissions } from '../api/permissions';
import type { CodecFigures, MetricsRange } from '../api/types';
import { TABLET_QUERY } from '../breakpoints';
import { EmptyState } from '../components/EmptyState';
import { Chip } from '../components/Chip';
import { SegmentedControl } from '../components/SegmentedControl';
import { Skeleton, SkeletonGroup } from '../components/Skeleton';
import { StatusDot } from '../components/StatusDot';
import { ChartCrosshair } from '../components/TimeChart';
import { PHONE_QUERY, useMediaQuery } from '../components/useMediaQuery';
import { describeError } from './errors';
import { LoadFailure } from '../components/LoadFailure';
import { AiLoadView, useAiLoad } from './system/AiLoad';
import { CameraFiguresView } from './system/CameraFigures';
import { FaceCoverageView } from './system/FaceCoverage';
import { Charts } from './system/Charts';
import { CodecsCard, Hardware } from './system/Hardware';
import { HealthProblems } from './system/HealthProblems';
import { RecheckView } from './system/Recheck';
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
  const aiLoad = useAiLoad();
  const phone = useMediaQuery(PHONE_QUERY);
  const tablet = useMediaQuery(TABLET_QUERY);
  // The verdict whose cameras the table shows; its cameras are read from each new answer.
  const [filter, setFilter] = useState<VerdictName | null>(null);
  const camerasRef = useRef<HTMLDivElement>(null);

  const showCameras = useCallback((name: VerdictName) => {
    setFilter(name);
    const cameras = camerasRef.current;
    if (cameras) scrollToTop(cameras);
  }, []);

  const filterIds =
    data && filter ? (filter === 'Recording' ? data.recording : data.detection).cameraIds : null;
  const allCameras = data?.cameras;
  const shown = useMemo(() => {
    if (!allCameras) return [];
    if (!filterIds) return allCameras;
    return allCameras.filter((camera) => filterIds.includes(camera.id));
  }, [allCameras, filterIds]);
  const clearFilter = useCallback(() => {
    setFilter(null);
  }, []);

  const live = data !== null && error === null;

  return (
    <div className={styles.page}>
      <div className={styles.toolbar}>
        {/* Nothing while the first answer is on its way; "Not updating" only after a failed call. */}
        {(live || error !== null) && (
          <span className={styles.live}>
            <StatusDot tone={live ? 'success' : 'neutral'} />
            {live ? 'Live' : 'Not updating'}
          </span>
        )}
        <SegmentedControl label="Range" options={RANGES} value={range} onChange={setRange} />
      </div>
      {error !== null && (
        // The figures are read every 5 s: they come back by themselves when the box answers.
        <LoadFailure quiet={data !== null} error={error} onRetry={() => undefined}>
          <div role="alert" className={styles.error}>
            The figures could not be {data ? 'updated' : 'loaded'}. {describeError(error).title}.
          </div>
        </LoadFailure>
      )}
      {/* What is wrong now, and since when: read on its own, so a figures call that fails leaves it shown. */}
      <HealthProblems />
      {data === null ? (
        error === null && (
          <SkeletonGroup label="The figures">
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
                filter &&
                filterIds && (
                  <Chip label={`${filter}: ${camerasWords(shown.length)}`} onRemove={clearFilter} />
                )
              }
              empty={
                filter ? (
                  <EmptyState
                    icon={SearchX}
                    action={{ label: 'Show every camera', onClick: clearFilter }}
                  >
                    No camera matches this verdict now
                  </EmptyState>
                ) : (
                  <EmptyState icon={Camera}>No camera records yet</EmptyState>
                )
              }
            />
          </div>
          <AiLoadView
            data={aiLoad.data}
            error={aiLoad.error}
            layout={phone ? 'phone' : tablet ? 'tablet' : 'wide'}
          />
          <RecheckView
            recheck={aiLoad.data?.recheck}
            range={range}
            nowMs={aiLoad.data?.nowUnixMs ?? 0}
          />
          <FaceCoverageView cameras={data.cameras} />
          <Hardware hardware={data.hardware} cameras={data.cameras} version={data.version} />
        </ChartCrosshair>
      )}
    </div>
  );
}

/**
 * The System page: what the bottleneck is and what leads to bad recording or detection. Two
 * verdicts name it, charts over a shared range show the evidence, the cameras table shows where,
 * and the hardware cards what the box has. Administrators see it all; everyone else sees the Codecs
 * table alone.
 */
export function System(): JSX.Element {
  const { isAdmin } = usePermissions();
  return isAdmin ? <SystemPage /> : <CodecsPage />;
}

/** The System page of a user who is not an admin: what the box records and decodes. */
function CodecsPage(): JSX.Element {
  const api = useApi();
  const [codecs, setCodecs] = useState<CodecFigures[] | null>(null);
  const [failed, setFailed] = useState<{ error: unknown } | null>(null);
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let current = true;
    api.getSystemCodecs().then(
      (answer) => {
        if (!current) return;
        setCodecs(answer.codecs);
        setFailed(null);
      },
      (error: unknown) => {
        if (current) setFailed({ error });
      },
    );
    return () => {
      current = false;
    };
  }, [api, attempt]);
  return (
    <div className={styles.page}>
      {failed !== null ? (
        <LoadFailure
          error={failed.error}
          onRetry={() => {
            setAttempt((count) => count + 1);
          }}
        >
          <p role="alert">The codecs could not be loaded. {describeError(failed.error).title}.</p>
        </LoadFailure>
      ) : codecs === null ? (
        <SkeletonGroup label="Codecs">
          <Skeleton height={160} />
        </SkeletonGroup>
      ) : (
        <CodecsCard codecs={codecs} />
      )}
    </div>
  );
}
