import type { TFunction } from 'i18next';
import { useEffect, useState, type JSX } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import type { FaceCoverageCamera, FaceCoverageReport, FaceRereadCamera } from '../../api/types';
import { Card } from '../../components/Card';
import { CellStack } from '../../components/CellStack';
import { Table, type TableColumn } from '../../components/Table';
import { formatDateTime } from '../../time/boxTime';
import { describeError } from '../errors';
import { formatPercent } from '../format';
import { figure } from './systemWords';
import styles from './system.module.css';

/** While its dense re-read still reads, the measurement is asked again this often. */
export const FACE_COVERAGE_POLL_MS = 30_000;

type Latest =
  | { state: 'loading' }
  | { state: 'none' }
  | { state: 'failed'; reason: string }
  | { state: 'shown'; report: FaceCoverageReport };

/** The latest face coverage measurement, asked again while its re-read still reads. */
function useFaceCoverage(): Latest {
  const api = useApi();
  const [latest, setLatest] = useState<Latest>({ state: 'loading' });
  useEffect(() => {
    let current = true;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const ask = () => {
      api.getFaceCoverage().then(
        (report) => {
          if (!current) return;
          setLatest({ state: 'shown', report });
          if (report.state === 'planning' || report.state === 'reading')
            timer = setTimeout(ask, FACE_COVERAGE_POLL_MS);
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
    };
    ask();
    return () => {
      current = false;
      if (timer !== undefined) clearTimeout(timer);
    };
  }, [api]);
  return latest;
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
 * faces are lost, per camera, read only. Numbers alone: no face, name or picture. An admin starts a
 * measurement through the API; the docs' Face coverage page says how. Nothing is drawn before the
 * first measurement (the faces module's UI only once it is used).
 */
export function FaceCoverageView({
  cameras,
}: {
  cameras: readonly { id: string; name: string }[];
}): JSX.Element | null {
  const { t } = useTranslation('core');
  const latest = useFaceCoverage();
  if (latest.state === 'loading' || latest.state === 'none') return null;
  const names = new Map(cameras.map((camera) => [camera.id, camera.name]));
  const name = (cameraId: string) => names.get(cameraId) ?? cameraId;
  return (
    <Card title={t('faceCoverage.title')}>
      <div className={styles.details}>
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
