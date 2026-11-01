import { useEffect, useState, type JSX, type ReactNode } from 'react';
import type { CameraFigures, CodecFigures, SystemHardware } from '../../api/types';
import { Card } from '../../components/Card';
import { KeyValueList, type KeyValueItem } from '../../components/SidePanel';
import { StatusDot } from '../../components/StatusDot';
import { Table, type TableColumn } from '../../components/Table';
import { useNow } from '../useNow';
import {
  bitsPerSecond,
  bytes,
  codecWords,
  decodesWords,
  decodeWords,
  deviceWords,
  duration,
  NOT_MEASURED,
  orNotMeasured,
} from './systemWords';
import styles from './system.module.css';

/** How this browser plays a codec: `Hardware`, `Software` or `No`; null while not known. */
export type BrowserDecodes = 'Hardware' | 'Software' | 'No';

/** An MP4 stream of each codec at 1080p, as the box records it, for the browser's own check. */
const CODEC_TYPES: Readonly<Record<string, string>> = {
  h264: 'video/mp4; codecs="avc1.640028"',
  h265: 'video/mp4; codecs="hvc1.1.6.L120.90"',
  av1: 'video/mp4; codecs="av01.0.08M.08"',
};

/**
 * Asks the browser whether it plays each codec from a media source, and how: power efficient is
 * hardware, supported but not efficient is software, unsupported is No. A browser without
 * `mediaCapabilities` leaves every answer null ("Not measured yet").
 */
export function useBrowserDecodes(codecs: readonly string[]): Record<string, BrowserDecodes> {
  const [answers, setAnswers] = useState<Record<string, BrowserDecodes>>({});
  const wanted = codecs.join(',');
  useEffect(() => {
    const capabilities = (navigator as Partial<Navigator>).mediaCapabilities;
    if (!capabilities || typeof capabilities.decodingInfo !== 'function') return;
    let cancelled = false;
    for (const codec of wanted.split(',')) {
      const contentType = CODEC_TYPES[codec];
      if (!contentType) continue;
      capabilities
        .decodingInfo({
          type: 'media-source',
          video: { contentType, width: 1920, height: 1080, bitrate: 4_000_000, framerate: 25 },
        })
        .then((info) => {
          if (cancelled) return;
          const word: BrowserDecodes = !info.supported
            ? 'No'
            : info.powerEfficient
              ? 'Hardware'
              : 'Software';
          setAnswers((old) => ({ ...old, [codec]: word }));
        })
        .catch(() => {
          // Not answered: the cell keeps "Not measured yet".
        });
    }
    return () => {
      cancelled = true;
    };
  }, [wanted]);
  return answers;
}

/** A state in its own row: a dot and words, kept on one line. */
function DotWords({ tone, words }: { tone: 'success' | 'warning'; words: string }): JSX.Element {
  return (
    <span className={styles.dotWords}>
      <StatusDot tone={tone} />
      {words}
    </span>
  );
}

/** How often "Up for" moves on: it is written in minutes at the finest. */
export const UPTIME_TICK_MS = 60_000;

/**
 * How long the box has been up, ticking on its own once a minute: a poll that brings nothing new
 * draws nothing, and only this text draws again. It counts on this device's clock.
 */
function UpFor({ since }: { since: number }): JSX.Element {
  const now = useNow(UPTIME_TICK_MS);
  return <>{duration(now - since)}</>;
}

function boxItems(hardware: SystemHardware): KeyValueItem[] {
  const disk =
    hardware.diskBytes === null
      ? NOT_MEASURED
      : hardware.daysKept === null
        ? bytes(hardware.diskBytes)
        : `${bytes(hardware.diskBytes)}, ${duration(hardware.daysKept * 86_400_000)} kept`;
  return [
    { key: 'processor', label: 'Processor', value: hardware.processor ?? NOT_MEASURED },
    { key: 'cores', label: 'Cores', value: orNotMeasured(hardware.cores, String) },
    {
      key: 'limit',
      label: 'Container limit',
      value:
        hardware.cpuLimit === null
          ? 'No limit'
          : `${String(hardware.cpuLimit)} ${hardware.cpuLimit === 1 ? 'core' : 'cores'}`,
    },
    { key: 'memory', label: 'Memory', value: orNotMeasured(hardware.memoryBytes, bytes) },
    { key: 'swap', label: 'Swap', value: orNotMeasured(hardware.swapBytes, bytes) },
    { key: 'disk', label: 'Recordings disk', value: disk },
    {
      key: 'link',
      label: 'Network link',
      value: orNotMeasured(hardware.linkBitsPerSecond, bitsPerSecond),
    },
    {
      key: 'up',
      label: 'Up for',
      value:
        hardware.upSinceUnixMs === null ? NOT_MEASURED : <UpFor since={hardware.upSinceUnixMs} />,
    },
  ];
}

function accelerationItems(
  hardware: SystemHardware,
  cameras: readonly CameraFigures[],
): KeyValueItem[] {
  const paths = [...new Set(cameras.map((c) => c.decodePath).filter((p) => p !== null))];
  return [
    {
      key: 'device',
      label: 'Detection',
      value:
        hardware.detectionDevice === null ? NOT_MEASURED : deviceWords(hardware.detectionDevice),
    },
    {
      key: 'gpuDetection',
      label: 'GPU for detection',
      value:
        hardware.gpuForDetectionUnused === null ? (
          NOT_MEASURED
        ) : hardware.gpuForDetectionUnused ? (
          <DotWords tone="warning" words="Available, not used" />
        ) : (
          <DotWords tone="success" words="In use" />
        ),
    },
    {
      key: 'decoding',
      label: 'Decoding',
      value: paths.length === 0 ? NOT_MEASURED : paths.map(decodeWords).join(', '),
    },
    { key: 'gpu', label: 'GPU', value: hardware.gpuName ?? NOT_MEASURED },
    {
      key: 'gpuBusy',
      label: 'GPU busy',
      value: orNotMeasured(hardware.gpuBusy, (v) => `${String(Math.round(v * 100))}%`),
    },
    { key: 'gpuMemory', label: 'GPU memory', value: orNotMeasured(hardware.gpuMemoryBytes, bytes) },
  ];
}

interface CodecRow extends CodecFigures {
  browser: BrowserDecodes | null;
}

/**
 * A codec cell: one word, or "Not measured yet" in the quiet colour (the owner's word for unknown).
 * The columns are sized for those words on one line: 56 + 68 + 128 + 128 = 380 px of table.
 */
function codecCell(word: string | null): ReactNode {
  return word ?? <span className={styles.quiet}>{NOT_MEASURED}</span>;
}

const CODEC_COLUMNS: readonly TableColumn<CodecRow>[] = [
  { key: 'codec', header: 'Codec', width: 56, render: (row) => codecWords(row.codec) },
  {
    key: 'records',
    header: 'Records',
    width: 68,
    render: (row) => (row.records ? 'Yes' : 'No'),
  },
  {
    key: 'box',
    header: 'Box decodes',
    width: 128,
    render: (row) => codecCell(row.boxDecodes === null ? null : decodesWords(row.boxDecodes)),
  },
  {
    key: 'browser',
    header: 'Browser decodes',
    width: 128,
    render: (row) => codecCell(row.browser),
  },
];

/** The box and what speeds it up: Box and Acceleration facts, and the Codecs table. */
export function Hardware({
  hardware,
  cameras,
}: {
  hardware: SystemHardware;
  cameras: readonly CameraFigures[];
}): JSX.Element {
  const browser = useBrowserDecodes(hardware.codecs.map((c) => c.codec));
  const rows: CodecRow[] = hardware.codecs.map((c) => ({
    ...c,
    browser: browser[c.codec] ?? null,
  }));
  return (
    <div className={styles.hardwareBox}>
      <div className={styles.hardware}>
        <Card title="Box">
          <KeyValueList items={boxItems(hardware)} />
        </Card>
        <Card title="Acceleration">
          <KeyValueList items={accelerationItems(hardware, cameras)} />
        </Card>
        <Card title="Codecs" className={styles.codecs}>
          <Table label="Codecs" columns={CODEC_COLUMNS} rows={rows} rowKey={(row) => row.codec} />
        </Card>
      </div>
    </div>
  );
}
