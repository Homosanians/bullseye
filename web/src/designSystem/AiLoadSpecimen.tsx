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
    </div>
  );
}
