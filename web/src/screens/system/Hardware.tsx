import { useEffect, useState, type JSX, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { CameraFigures, CodecFigures, SystemHardware } from '../../api/types';
import { Card } from '../../components/Card';
import { SourceCode } from '../../components/SourceCode';
import { KeyValueList, type KeyValueItem } from '../../components/SidePanel';
import { StatusDot } from '../../components/StatusDot';
import { Table, type TableColumn } from '../../components/Table';
import { useNow } from '../useNow';
import { browserDecodes, type BrowserCodec, type BrowserDecodesAnswer } from './browserCodecs';
import {
  bitsPerSecond,
  bytes,
  codecWords,
  decodesWords,
  decodingSummary,
  deviceWords,
  duration,
  NOT_MEASURED,
  orNotMeasured,
} from './systemWords';
import styles from './system.module.css';

/** How this browser plays a codec: `Hardware`, `Software` or `No`; null while not known. */
export type BrowserDecodes = 'Hardware' | 'Software' | 'No';

const BROWSER_WORDS: Readonly<Record<BrowserDecodesAnswer, BrowserDecodes>> = {
  hardware: 'Hardware',
  software: 'Software',
  no: 'No',
};

function isBrowserCodec(codec: string): codec is BrowserCodec {
  return codec === 'h264' || codec === 'h265' || codec === 'av1';
}

/**
 * Asks the browser how it plays each codec (`browserDecodes`). A codec the browser has not said
 * about (no `mediaCapabilities`, or a failed check) stays out: its cell reads "Not measured yet".
 */
export function useBrowserDecodes(codecs: readonly string[]): Record<string, BrowserDecodes> {
  const [answers, setAnswers] = useState<Record<string, BrowserDecodes>>({});
  const wanted = codecs.join(',');
  useEffect(() => {
    let cancelled = false;
    for (const codec of wanted.split(',')) {
      if (!isBrowserCodec(codec)) continue;
      void browserDecodes(codec).then((answer) => {
        if (cancelled || answer === null) return;
        setAnswers((old) => ({ ...old, [codec]: BROWSER_WORDS[answer] }));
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
      value: decodingSummary(cameras.map((c) => c.decodePath)),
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
    header: 'Server decodes',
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

/** The Codecs table in its card: what the box records and decodes, and what this browser decodes. */
export function CodecsCard({ codecs }: { codecs: readonly CodecFigures[] }): JSX.Element {
  const browser = useBrowserDecodes(codecs.map((c) => c.codec));
  const rows: CodecRow[] = codecs.map((c) => ({ ...c, browser: browser[c.codec] ?? null }));
  return (
    <Card title="Codecs" className={styles.codecs}>
      <Table label="Codecs" columns={CODEC_COLUMNS} rows={rows} rowKey={(row) => row.codec} />
    </Card>
  );
}

/** The box and what speeds it up: Box and Acceleration facts, and the Codecs table. */
export function Hardware({
  hardware,
  cameras,
  version,
}: {
  hardware: SystemHardware;
  cameras: readonly CameraFigures[];
  /** The version Bullseye runs (`system/metrics`), first in the Server card (spec D2-a). */
  version?: string;
}): JSX.Element {
  const { t } = useTranslation('core');
  const items =
    version === undefined
      ? boxItems(hardware)
      : [
          { key: 'version', label: t('updates.version'), value: version },
          { key: 'source', label: t('sourceCode.label'), value: <SourceCode version={version} /> },
          ...boxItems(hardware),
        ];
  return (
    <div className={styles.hardwareBox}>
      <div className={styles.hardware}>
        <Card title="Server">
          <KeyValueList items={items} />
        </Card>
        <Card title="Acceleration">
          <KeyValueList items={accelerationItems(hardware, cameras)} />
        </Card>
        <CodecsCard codecs={hardware.codecs} />
      </div>
    </div>
  );
}
