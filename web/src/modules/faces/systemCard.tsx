import type { TFunction } from 'i18next';
import { useEffect, useState, type JSX } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { FaceCoverageCamera, FaceCoverageReport, FaceRereadCamera } from '../../api/types';
import { Button } from '../../components/Button';
import { Card } from '../../components/Card';
import { CellStack } from '../../components/CellStack';
import { Table, type TableColumn } from '../../components/Table';
import { formatDateTime } from '../../time/boxTime';
import { describeError } from '../../screens/errors';
import { formatPercent } from '../../screens/format';
import { figure } from '../../screens/system/systemWords';
import styles from '../../screens/system/system.module.css';

/** While its dense re-read still reads, the measurement is asked again this often. */
export const FACE_COVERAGE_POLL_MS = 30_000;

type Latest =
  | { state: 'loading' }
  | { state: 'none' }
  | { state: 'failed'; reason: string }
  | { state: 'shown'; report: FaceCoverageReport };

const running = (report: FaceCoverageReport) =>
  report.state === 'planning' || report.state === 'reading';

/**
 * The latest face coverage measurement, asked again while it plans or its re-read still reads, and
 * the start of a new one. `starting` holds from the click until Bullseye answers; `refusal` is why
 * it refused (a 409 while one still reads), kept until the next start.
 */
function useFaceCoverage(enabled: boolean): {
  latest: Latest;
  start: () => void;
  starting: boolean;
  refusal: string | null;
} {
  const api = useApi();
  const [latest, setLatest] = useState<Latest>({ state: 'loading' });
  const [starting, setStarting] = useState(false);
  const [refusal, setRefusal] = useState<string | null>(null);
  const polling = latest.state === 'shown' && running(latest.report);
  useEffect(() => {
    if (!enabled) return;
    let current = true;
    api.getFaceCoverage().then(
      (report) => {
        if (current) setLatest({ state: 'shown', report });
      },
      (error: unknown) => {
        if (!current) return;
        setLatest(
          error instanceof ApiError && error.status === 404
            ? { state: 'none' }
            : { state: 'failed', reason: describeError(error).title },
        );
      },
    );
    return () => {
      current = false;
    };
  }, [api, enabled]);
  useEffect(() => {
    if (!polling) return;
    let current = true;
    const timer = setTimeout(() => {
      api.getFaceCoverage().then(
        (report) => {
          if (current) setLatest({ state: 'shown', report });
        },
        () => undefined,
      );
    }, FACE_COVERAGE_POLL_MS);
    return () => {
      current = false;
      clearTimeout(timer);
    };
  }, [api, polling, latest]);
  const start = () => {
    setStarting(true);
    setRefusal(null);
    api.startFaceCoverage({}).then(
      (report) => {
        setLatest({ state: 'shown', report });
        setStarting(false);
      },
      (error: unknown) => {
        const said = describeError(error);
        setRefusal(said.detail ?? said.title);
        setStarting(false);
      },
    );
  };
  return { latest, start, starting, refusal };
}

/** A count of tracks as its share of `whole`, the count under it: "30%", "12 of 40". */
function share(t: TFunction, part: number, whole: number): JSX.Element {
  return (
    <CellStack
      value={whole === 0 ? '0%' : formatPercent(part / whole)}
      detail={t('faceCoverage.ofTracks', { part: figure(part), whole: figure(whole) })}
    />
  );
}

/** A median in pixels, or a dash for none. */
function pixels(t: TFunction, value: number | null): string {
  return value === null ? '-' : t('faceCoverage.px', { value: figure(Math.round(value)) });
}

function quality(value: number | null): string {
  return value === null ? '-' : value.toFixed(2);
}

function analysisColumns(
  t: TFunction,
  name: (cameraId: string) => string,
): TableColumn<FaceCoverageCamera>[] {
  return [
    {
      key: 'camera',
      header: t('faceCoverage.camera'),
      minWidth: 120,
      render: (row) => name(row.cameraId),
    },
    { key: 'tracks', header: t('faceCoverage.tracks'), render: (row) => figure(row.tracks) },
    {
      key: 'withFace',
      header: t('faceCoverage.withFace'),
      render: (row) => share(t, row.withFace, row.tracks),
    },
    {
      key: 'height',
      header: t('faceCoverage.faceHeight'),
      render: (row) => pixels(t, row.height.median),
    },
    {
      key: 'quality',
      header: t('faceCoverage.quality'),
      render: (row) => quality(row.quality.median),
    },
    {
      key: 'face80',
      header: t('faceCoverage.face80'),
      render: (row) => share(t, row.face80, row.tracks),
    },
    {
      key: 'cut',
      header: t('faceCoverage.nearestCut'),
      info: t('faceCoverage.nearestCutInfo'),
      render: (row) => share(t, row.cutNearest, row.tracks),
    },
    {
      key: 'skipped',
      header: t('faceCoverage.secondSkipped'),
      info: t('faceCoverage.secondSkippedInfo'),
      render: (row) => share(t, row.secondSkipped, row.tracks),
    },
    {
      key: 'head',
      header: t('faceCoverage.headSize'),
      info: t('faceCoverage.headSizeInfo'),
      render: (row) => pixels(t, row.headMedian),
    },
    {
      key: 'lost',
      header: t('faceCoverage.lost'),
      info: t('faceCoverage.lostInfo'),
      render: (row) => share(t, row.lostNotRead, row.tracks),
    },
  ];
}

function rereadColumns(
  t: TFunction,
  name: (cameraId: string) => string,
): TableColumn<FaceRereadCamera>[] {
  return [
    {
      key: 'camera',
      header: t('faceCoverage.camera'),
      minWidth: 120,
      render: (row) => name(row.cameraId),
    },
    {
      key: 'read',
      header: t('faceCoverage.done'),
      render: (row) => share(t, row.settled, row.tracks),
    },
    {
      key: 'best',
      header: t('faceCoverage.bestFace'),
      render: (row) => pixels(t, row.bestHeightMedian),
    },
    {
      key: 'normal',
      header: t('faceCoverage.normalFace'),
      render: (row) => pixels(t, row.normalHeightMedian),
    },
    {
      key: 'bestQuality',
      header: t('faceCoverage.bestQuality'),
      render: (row) => quality(row.bestQualityMedian),
    },
    {
      key: 'best80',
      header: t('faceCoverage.best80'),
      render: (row) => share(t, row.best80, row.tracks),
    },
    {
      key: 'normal80',
      header: t('faceCoverage.normal80'),
      render: (row) => share(t, row.normal80, row.tracks),
    },
    {
      key: 'gained',
      header: t('faceCoverage.gained'),
      info: t('faceCoverage.gainedInfo'),
      render: (row) => share(t, row.gained, row.tracks),
    },
    {
      key: 'where',
      header: t('faceCoverage.bestAt'),
      info: t('faceCoverage.bestAtInfo'),
      render: (row) => (row.whereMedian === null ? '-' : formatPercent(row.whereMedian)),
    },
    {
      key: 'bestCut',
      header: t('faceCoverage.bestCut'),
      render: (row) => share(t, row.bestCut, row.tracks),
    },
  ];
}

/**
 * The System page's face coverage card: the latest measurement of where good
 * faces are lost, per camera, read only. Numbers alone: no face, name or picture. Drawn for an admin
 * (the System page's card slot draws it only while face recognition is on), with or without a result: before the first it says so and offers
 * Run; after, Run again. The button carries the wait (busy while Bullseye answers and while the
 * measurement runs); the server's own days and sample are used.
 */
export function SystemCard({
  cameras,
}: {
  cameras: readonly { id: string; name: string }[];
}): JSX.Element | null {
  const { t } = useTranslation('core');
  const { isAdmin } = usePermissions();
  const shown = isAdmin;
  const { latest, start, starting, refusal } = useFaceCoverage(shown);
  if (!shown || latest.state === 'loading') return null;
  const names = new Map(cameras.map((camera) => [camera.id, camera.name]));
  const name = (cameraId: string) => names.get(cameraId) ?? cameraId;
  const busy = starting || (latest.state === 'shown' && running(latest.report));
  return (
    <Card
      title={t('faceCoverage.title')}
      action={
        <Button variant="secondary" busy={busy} onClick={start}>
          {latest.state === 'shown' ? t('faceCoverage.runAgain') : t('faceCoverage.run')}
        </Button>
      }
    >
      <div className={styles.details}>
        {refusal !== null && (
          <p role="alert" className={styles.error}>
            {refusal}
          </p>
        )}
        {latest.state === 'none' && <p className={styles.quiet}>{t('faceCoverage.none')}</p>}
        {latest.state === 'failed' && (
          <p role="alert" className={styles.error}>
            {t('faceCoverage.failed', { reason: latest.reason })}
          </p>
        )}
        {latest.state === 'shown' && latest.report.state === 'planning' && (
          <p className={styles.quiet}>{t('faceCoverage.planning')}</p>
        )}
        {latest.state === 'shown' && latest.report.state === 'failed' && (
          <p role="alert" className={styles.error}>
            {t('faceCoverage.planFailed')}
          </p>
        )}
        {latest.state === 'shown' &&
          (latest.report.state === 'reading' || latest.report.state === 'done') && (
            <>
              <p className={styles.quiet}>
                {t('faceCoverage.window', {
                  from: formatDateTime(latest.report.from),
                  to: formatDateTime(latest.report.to),
                  floor: figure(latest.report.floorPx),
                })}
              </p>
              <Table
                label={t('faceCoverage.title')}
                columns={analysisColumns(t, name)}
                rows={latest.report.cameras}
                rowKey={(row) => row.cameraId}
                stickyFirstColumn
                empty={t('faceCoverage.noTracks')}
              />
              {latest.report.sampled > 0 && (
                <>
                  <p className={styles.quiet}>
                    {latest.report.pending > 0
                      ? t('faceCoverage.rereading', { count: latest.report.pending })
                      : t('faceCoverage.rereadDone', { count: latest.report.sampled })}
                  </p>
                  <Table
                    label={t('faceCoverage.rereadTitle')}
                    columns={rereadColumns(t, name)}
                    rows={latest.report.reread}
                    rowKey={(row) => row.cameraId}
                    stickyFirstColumn
                  />
                </>
              )}
            </>
          )}
      </div>
    </Card>
  );
}
