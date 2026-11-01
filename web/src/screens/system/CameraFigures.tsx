import { useMemo, useState, type JSX, type ReactNode } from 'react';
import type { CameraFigures as Camera, MetricsSeries } from '../../api/types';
import { Card } from '../../components/Card';
import { FlowPath, type FlowStage } from '../../components/FlowPath';
import { KeyValueList } from '../../components/SidePanel';
import { StatusDot, type StatusTone } from '../../components/StatusDot';
import { Table, type TableColumn } from '../../components/Table';
import { TimeChart, type ChartSeries } from '../../components/TimeChart';
import {
  align,
  bitsPerSecond,
  byKey,
  decodeWords,
  fps,
  ms,
  NOT_MEASURED,
  orNotMeasured,
  percent,
} from './systemWords';
import styles from './system.module.css';

/** The words of the Skipped column's (i) tip (spec, "Words on screen"; call 1: the last hour). */
export const SKIPPED_TIP =
  'Frames the detector was handed but did not analyse, over the last hour: it was still working on an earlier frame. Recording is not affected; detection looks at fewer moments.';

/** The cause of a skipped frame, as the loss cell writes it. */
const SKIPPED_CAUSE = 'detector busy';
/** A camera that skips more than this share of its frames skips most of them: a problem. */
const SKIPPED_MOST = 50;

/** A loss in a table cell, one line: a dot for the colour, the share, the cause in regular words. */
export function Loss({
  value,
  cause,
  tone,
}: {
  value: number | null;
  cause: string | null;
  tone: StatusTone;
}): JSX.Element {
  if (value === null) return <span className={styles.quiet}>{NOT_MEASURED}</span>;
  return (
    <span className={styles.loss}>
      <StatusDot tone={tone} />
      <span>{percent(value)}</span>
      {cause && value > 0 && <span className={styles.cause}>{cause}</span>}
    </span>
  );
}

function recordingTone(lost: number | null): StatusTone {
  if (lost === null) return 'neutral';
  return lost > 0 ? 'danger' : 'success';
}

function skippedTone(skipped: number | null): StatusTone {
  if (skipped === null) return 'neutral';
  if (skipped > SKIPPED_MOST) return 'danger';
  return skipped > 0 ? 'warning' : 'success';
}

function RecordingLoss({ camera }: { camera: Camera }): JSX.Element {
  return (
    <Loss
      value={camera.lostPercent}
      cause={camera.lostCause}
      tone={recordingTone(camera.lostPercent)}
    />
  );
}

function SkippedLoss({ camera }: { camera: Camera }): JSX.Element {
  if (!camera.detecting) return <span className={styles.quiet}>off</span>;
  return (
    <Loss
      value={camera.skippedPercent}
      cause={SKIPPED_CAUSE}
      tone={skippedTone(camera.skippedPercent)}
    />
  );
}

/** A detection figure: "off" for a camera without detection. */
function detectionCell(camera: Camera, value: number | null, format: (v: number) => string) {
  if (!camera.detecting) return <span className={styles.quiet}>off</span>;
  return orNotMeasured(value, format);
}

/**
 * A figure column's width: "Not measured yet" on one line (106 px of text and the cell's 16 px
 * of padding), which every figure cell reads while the media core or the AI host is away. The
 * table is then wider than a laptop's card and scrolls in its own box.
 */
const NOT_MEASURED_COLUMN = 128;

const COLUMN: Readonly<Record<string, TableColumn<Camera>>> = {
  name: { key: 'name', header: 'Camera', width: 160, render: (c) => c.name },
  in: {
    key: 'in',
    header: 'In',
    group: 'Recording',
    width: NOT_MEASURED_COLUMN,
    render: (c) => orNotMeasured(c.inBitsPerSecond, bitsPerSecond),
  },
  received: {
    key: 'received',
    header: 'Received',
    group: 'Recording',
    width: NOT_MEASURED_COLUMN,
    render: (c) => orNotMeasured(c.receivedFps, fps),
  },
  written: {
    key: 'written',
    header: 'Written',
    group: 'Recording',
    width: NOT_MEASURED_COLUMN,
    render: (c) => orNotMeasured(c.writtenFps, fps),
  },
  lost: {
    key: 'lost',
    header: 'Lost',
    group: 'Recording',
    width: 200,
    render: (c) => <RecordingLoss camera={c} />,
  },
  decoded: {
    key: 'decoded',
    header: 'Decoded',
    group: 'Detection',
    width: NOT_MEASURED_COLUMN,
    render: (c) => detectionCell(c, c.decodedFps, fps),
  },
  analysed: {
    key: 'analysed',
    header: 'Analysed',
    group: 'Detection',
    width: NOT_MEASURED_COLUMN,
    render: (c) => detectionCell(c, c.analysedFps, fps),
  },
  detect: {
    key: 'detect',
    header: 'Detect',
    group: 'Detection',
    width: NOT_MEASURED_COLUMN,
    render: (c) => detectionCell(c, c.detectMs, ms),
  },
  skipped: {
    key: 'skipped',
    header: 'Skipped',
    group: 'Detection',
    width: 200,
    info: SKIPPED_TIP,
    render: (c) => <SkippedLoss camera={c} />,
  },
};

const pick = (keys: readonly string[]) =>
  keys.map((key) => COLUMN[key]).filter((c): c is TableColumn<Camera> => c !== undefined);

/** The laptop's columns: the two groups in the order a frame passes. */
const WIDE_COLUMNS = pick([
  'name',
  'in',
  'received',
  'written',
  'lost',
  'decoded',
  'analysed',
  'detect',
  'skipped',
]);

/**
 * The tablet's: Camera, Received, Lost, Analysed and Skipped first; the rest scroll in the table's
 * box. Out of their order the columns have no group headers: a group shows only where its columns
 * stand together.
 */
const TABLET_COLUMNS = pick([
  'name',
  'received',
  'lost',
  'analysed',
  'skipped',
  'in',
  'written',
  'decoded',
  'detect',
]).map((column) => ({ ...column, group: undefined }));

/** Per stream: "main 13 fps, sub 15 fps". */
function perStream(camera: Camera, read: (s: Camera['streams'][number]) => number | null) {
  const parts = camera.streams
    .map((s) => ({ role: s.role, value: read(s) }))
    .filter((p): p is { role: string; value: number } => p.value !== null);
  return parts.length === 0
    ? NOT_MEASURED
    : parts.map((p) => `${p.role} ${fps(p.value)}`).join(', ');
}

function recordingStages(camera: Camera): { stages: FlowStage[]; max: number } {
  const received = camera.receivedFps ?? 0;
  const written = camera.writtenFps ?? 0;
  const lost = camera.lostPercent ?? 0;
  return {
    max: received,
    stages: [
      {
        label: 'Camera',
        value: orNotMeasured(camera.inBitsPerSecond, bitsPerSecond),
        detail:
          camera.streams.length === 1 ? '1 stream' : `${String(camera.streams.length)} streams`,
        rate: received,
        state: 'none',
      },
      {
        label: 'Received',
        value: orNotMeasured(camera.receivedFps, fps),
        detail: perStream(camera, (s) => s.receivedFps),
        rate: received,
        state: camera.receivedFps === null ? 'none' : 'ok',
      },
      {
        label: 'Recorded',
        value: orNotMeasured(camera.writtenFps, fps),
        detail: perStream(camera, (s) => s.writtenFps),
        rate: written,
        state: camera.lostPercent === null ? 'none' : lost > 0 ? 'problem' : 'ok',
        ...(lost > 0
          ? {
              lost: {
                rate: Math.max(0, received - written),
                label: `${percent(lost)} dropped${camera.lostCause ? `, ${camera.lostCause}` : ''}`,
              },
            }
          : {}),
      },
    ],
  };
}

function detectionStages(camera: Camera): { stages: FlowStage[]; max: number } {
  const decoded = camera.decodedFps ?? 0;
  const analysed = camera.analysedFps ?? 0;
  const skipped = camera.skippedPercent ?? 0;
  const decodeDetail = [
    camera.decodeMs === null ? null : `${ms(camera.decodeMs)} a frame`,
    camera.decodePath === null ? null : decodeWords(camera.decodePath),
  ]
    .filter((part): part is string => part !== null)
    .join(', ');
  return {
    max: decoded,
    stages: [
      {
        label: 'Camera',
        value: orNotMeasured(camera.receivedFps, fps),
        detail: 'the stream detection reads',
        rate: decoded,
        state: 'none',
      },
      {
        label: 'Decoded',
        value: orNotMeasured(camera.decodedFps, fps),
        detail: decodeDetail === '' ? NOT_MEASURED : decodeDetail,
        rate: decoded,
        state: camera.decodedFps === null ? 'none' : 'ok',
      },
      {
        label: 'Analysed',
        value: orNotMeasured(camera.analysedFps, fps),
        detail: camera.detectMs === null ? NOT_MEASURED : `${ms(camera.detectMs)} a frame`,
        rate: analysed,
        state:
          camera.skippedPercent === null
            ? 'none'
            : skipped > SKIPPED_MOST
              ? 'problem'
              : skipped > 0
                ? 'warning'
                : 'ok',
        ...(skipped > 0
          ? {
              lost: {
                rate: Math.max(0, decoded - analysed),
                label: `${percent(skipped)} skipped, ${SKIPPED_CAUSE}`,
              },
            }
          : {}),
      },
    ],
  };
}

/** One camera's two flow paths; detection's says it is off for a camera without it. */
function FlowPaths({ camera }: { camera: Camera }): JSX.Element {
  const recording = recordingStages(camera);
  const detection = detectionStages(camera);
  return (
    <div className={styles.flows}>
      <Card>
        <FlowPath title="Recording path" stages={recording.stages} max={recording.max} />
      </Card>
      <Card>
        {camera.detecting ? (
          <FlowPath title="Detection path" stages={detection.stages} max={detection.max} />
        ) : (
          <div className={styles.flowOff}>
            <span className={styles.figureLabel}>Detection path</span>
            <span>Detection is off for this camera.</span>
          </div>
        )}
      </Card>
    </div>
  );
}

interface MiniCharts {
  bitrate: { startMs: number; stepMs: number; areas: ChartSeries[] };
  analysed: { startMs: number; stepMs: number; areas: ChartSeries[] };
  skipped: { startMs: number; stepMs: number; areas: ChartSeries[] };
}

function miniChartsOf(id: string, series: Map<string, MetricsSeries>): MiniCharts {
  const get = (figure: string) => series.get(`cam.${id}.${figure}`);
  const bitrate = align([get('in')], [1e6]);
  const analysed = align([get('decoded'), get('analysed')]);
  const skipped = align([get('skipped')]);
  return {
    bitrate: {
      startMs: bitrate.startMs,
      stepMs: bitrate.stepMs,
      areas: [{ key: 'in', label: 'Bitrate in', color: 1, values: bitrate.values[0] ?? [] }],
    },
    analysed: {
      startMs: analysed.startMs,
      stepMs: analysed.stepMs,
      areas: [
        { key: 'decoded', label: 'Decoded', color: 3, values: analysed.values[0] ?? [] },
        { key: 'analysed', label: 'Analysed', color: 2, values: analysed.values[1] ?? [] },
      ],
    },
    skipped: {
      startMs: skipped.startMs,
      stepMs: skipped.stepMs,
      areas: [{ key: 'skipped', label: 'Skipped', color: 2, values: skipped.values[0] ?? [] }],
    },
  };
}

/** An open row: the two flow paths, then bitrate in, analysed of decoded and skipped frames. */
function CameraDetails({
  camera,
  series,
}: {
  camera: Camera;
  series: Map<string, MetricsSeries>;
}): JSX.Element {
  const mini = useMemo(() => miniChartsOf(camera.id, series), [camera.id, series]);
  return (
    <div className={styles.details}>
      <FlowPaths camera={camera} />
      <div className={styles.miniCharts}>
        <Card title="Bitrate in">
          <TimeChart
            label={`Bitrate in, ${camera.name}`}
            startMs={mini.bitrate.startMs}
            stepMs={mini.bitrate.stepMs}
            areas={mini.bitrate.areas}
            leftUnit="Mb/s"
          />
        </Card>
        <Card title="Analysed of decoded">
          <TimeChart
            label={`Analysed of decoded, ${camera.name}`}
            startMs={mini.analysed.startMs}
            stepMs={mini.analysed.stepMs}
            areas={mini.analysed.areas}
            leftUnit="fps"
          />
        </Card>
        <Card title="Skipped frames">
          <TimeChart
            label={`Skipped frames, ${camera.name}`}
            startMs={mini.skipped.startMs}
            stepMs={mini.skipped.stepMs}
            areas={mini.skipped.areas}
            leftUnit="%"
          />
        </Card>
      </div>
    </div>
  );
}

/** A camera's worst loss: recording's when it drops frames, else detection's. */
function WorstLoss({ camera }: { camera: Camera }): JSX.Element {
  if ((camera.lostPercent ?? 0) > 0 || !camera.detecting) return <RecordingLoss camera={camera} />;
  return <SkippedLoss camera={camera} />;
}

/** A phone's camera: a card with its name and worst loss, three figures, and its flow paths when open. */
function CameraCard({
  camera,
  open,
  onToggle,
}: {
  camera: Camera;
  open: boolean;
  onToggle: () => void;
}): JSX.Element {
  return (
    <Card>
      <button type="button" className={styles.cardToggle} aria-expanded={open} onClick={onToggle}>
        <span className={styles.cardName}>{camera.name}</span>
        <WorstLoss camera={camera} />
      </button>
      <KeyValueList
        items={[
          { key: 'in', label: 'In', value: orNotMeasured(camera.inBitsPerSecond, bitsPerSecond) },
          {
            key: 'analysed',
            label: 'Analysed',
            value: detectionCell(camera, camera.analysedFps, fps),
          },
          { key: 'detect', label: 'Detect', value: detectionCell(camera, camera.detectMs, ms) },
        ]}
      />
      {open && <FlowPaths camera={camera} />}
    </Card>
  );
}

/**
 * The cameras: a table with the Recording and Detection groups whose rows open onto the camera's
 * flow paths and three small charts; on a phone, a card a camera.
 */
export function CameraFiguresView({
  cameras,
  series,
  layout,
  filter,
  empty,
}: {
  cameras: readonly Camera[];
  series: readonly MetricsSeries[];
  layout: 'phone' | 'tablet' | 'wide';
  /** A chip that clears the verdict's filter; null when the table shows every camera. */
  filter: ReactNode;
  /** Said in place of the cameras when there are none to show. */
  empty: ReactNode;
}): JSX.Element {
  const [openKey, setOpenKey] = useState<string | null>(null);
  const map = useMemo(() => byKey(series), [series]);
  const toggle = (key: string) => {
    setOpenKey((current) => (current === key ? null : key));
  };

  return (
    <Card title="Cameras" action={filter}>
      {layout === 'phone' ? (
        cameras.length === 0 ? (
          <div className={styles.empty}>{empty}</div>
        ) : (
          <ul className={styles.cameraCards}>
            {cameras.map((camera) => (
              <li key={camera.id}>
                <CameraCard
                  camera={camera}
                  open={openKey === camera.id}
                  onToggle={() => {
                    toggle(camera.id);
                  }}
                />
              </li>
            ))}
          </ul>
        )
      ) : (
        <Table
          label="Cameras"
          columns={layout === 'tablet' ? TABLET_COLUMNS : WIDE_COLUMNS}
          rows={cameras}
          rowKey={(camera) => camera.id}
          expansion={{
            openKey,
            onToggle: toggle,
            label: (camera) => camera.name,
            fitVisible: true,
            render: (camera) => <CameraDetails camera={camera} series={map} />,
          }}
          empty={empty}
        />
      )}
    </Card>
  );
}
