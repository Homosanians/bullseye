import { useMemo } from 'react';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { aiLoadOf } from '../api/mockAiLoad';
import { Sparkline } from '../components/Sparkline';
import { Table, type TableColumn } from '../components/Table';
import { TimeChart } from '../components/TimeChart';
import { AiLoadView } from '../screens/system/AiLoad';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * System's AI load on the design-system page (2026-11-15): the card drawn by its real component on
 * the mock box (a row for every state), then the sparkline's rule beside its counter-example.
 */

const NOW = Date.now();
const LOAD = aiLoadOf(NOW);
const DAY = LOAD.sources[0]?.spark ?? [];

interface Row {
  id: string;
  name: string;
  cpu: string;
}

const ROWS: Row[] = [{ id: 'detection', name: 'Detection', cpu: '4.2 s/min' }];

/** A module's day: its CPU and accelerator, and the part of them on old footage (a re-index in the afternoon). */
const part = (share: number) => DAY.map((value) => (value === null ? null : value * share));
const CPU = part(0.4);
const ACCELERATOR = part(0.6);
const OLD_FOOTAGE = DAY.map((value, i) =>
  value === null ? null : i > 80 && i < 110 ? value * 0.7 : 0,
);
/** Two devices: the accelerator works only for a while, the CPU all day. */
const DEVICES = [
  { key: 'cpu', label: 'CPU', color: 1 as const, values: CPU },
  {
    key: 'accelerator',
    label: 'Accelerator',
    color: 2 as const,
    values: ACCELERATOR.map((value, i) => (value === null ? null : i > 40 && i < 70 ? value : 0)),
  },
];
const START = LOAD.sources[0]?.sparkStartUnixMs ?? NOW;
const STEP = LOAD.sources[0]?.sparkStepMs ?? 600_000;

export function AiLoadSpecimen() {
  const api = useMemo(() => createApiClient({ fetch: createMockControlPlane(NOW).fetch }), []);
  const good: TableColumn<Row>[] = [
    { key: 'name', header: 'Module', width: 120, render: (row) => row.name },
    { key: 'cpu', header: 'CPU', width: 100, render: (row) => row.cpu },
    {
      key: 'day',
      header: 'Last 24 h',
      width: 160,
      render: () => (
        <Sparkline label="Load over the last 24 hours" values={DAY} summary="13.8 s/min now" />
      ),
    },
  ];
  const bad: TableColumn<Row>[] = [
    { key: 'name', header: 'Module', width: 120, render: (row) => row.name },
    {
      key: 'day',
      header: 'Last 24 h',
      width: 260,
      render: () => (
        <TimeChart
          label="Load"
          startMs={LOAD.sources[0]?.sparkStartUnixMs ?? NOW}
          stepMs={LOAD.sources[0]?.sparkStepMs ?? 600_000}
          areas={[{ key: 'load', label: 'Load', color: 1, values: DAY }]}
          leftUnit="s/min"
        />
      ),
    },
  ];
  return (
    <div className={styles.stack}>
      <ApiContext value={api}>
        <AiLoadView data={LOAD} error={null} layout="wide" />
      </ApiContext>
      <DoDont
        stacked
        good={{
          example: (
            <Table label="Sparkline in a row" columns={good} rows={ROWS} rowKey={(row) => row.id} />
          ),
          why: 'a Sparkline of the day beside the figures in words; the open row has the charts.',
        }}
        bad={{
          example: (
            <Table label="Chart in a row" columns={bad} rows={ROWS} rowKey={(row) => row.id} />
          ),
          why: 'a TimeChart squeezed into a cell: its scales and legend do not fit, and the figure is gone.',
        }}
      />
      <DoDont
        stacked
        good={{
          example: (
            <TimeChart
              label="CPU and accelerator, each from zero"
              startMs={START}
              stepMs={STEP}
              areas={DEVICES}
              leftUnit="s/min"
            />
          ),
          why: 'two devices, each read from zero: while the accelerator does nothing it lies on the floor, and the tooltip lists it under CPU.',
        }}
        bad={{
          example: (
            <TimeChart
              label="CPU and accelerator, stacked"
              startMs={START}
              stepMs={STEP}
              stacked
              areas={DEVICES}
              leftUnit="s/min"
            />
          ),
          why: "stacked, though they are not parts of one total: the accelerator's own height cannot be read, as it stands on CPU's.",
        }}
      />
      <DoDont
        stacked
        good={{
          example: (
            <TimeChart
              label="On old footage, Licence plates"
              startMs={START}
              stepMs={STEP}
              areas={[
                { key: 'background', label: 'On old footage', color: 2, values: OLD_FOOTAGE },
              ]}
              leftUnit="s/min"
            />
          ),
          why: "a module's work on old footage as a chart of its own, beside the CPU and accelerator chart it is a part of.",
        }}
        bad={{
          example: (
            <TimeChart
              label="CPU, accelerator and old footage stacked"
              startMs={START}
              stepMs={STEP}
              stacked
              areas={[
                { key: 'cpu', label: 'CPU', color: 1, values: CPU },
                { key: 'accelerator', label: 'Accelerator', color: 2, values: ACCELERATOR },
                { key: 'background', label: 'On old footage', color: 3, values: OLD_FOOTAGE },
              ]}
              leftUnit="s/min"
            />
          ),
          why: 'stacked on the load it is a part of: the re-index is counted twice and the load looks higher than it is.',
        }}
      />
    </div>
  );
}
