import { useMemo } from 'react';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { Button } from '../components/Button';
import { StatusDot, type StatusTone } from '../components/StatusDot';
import { Table, type TableColumn } from '../components/Table';
import { HealthProblems } from '../screens/system/HealthProblems';
import systemStyles from '../screens/system/system.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * System, Health on the design-system page (recording health, 2026-11-23): the two cards drawn by
 * their real component on the mock box, then the Dismiss, History Load more and severity column
 * rules beside their counter-examples.
 */

const NOW = Date.now();

function Row({
  tone,
  title,
  message,
  line,
  dismiss,
}: {
  tone: StatusTone;
  title: string;
  message: string;
  line: string;
  dismiss: boolean;
}) {
  return (
    <li className={systemStyles.problem}>
      <StatusDot tone={tone} className={systemStyles.problemDot} />
      <div className={systemStyles.problemWords}>
        <span className={systemStyles.problemTitle}>
          <span className={systemStyles.problemCamera}>{title}</span>
        </span>
        <span className={systemStyles.problemMessage}>{message}</span>
        <span className={systemStyles.problemLine}>{line}</span>
      </div>
      {dismiss && <Button variant="secondary">Dismiss</Button>}
    </li>
  );
}

/** History's rows as a phone draws them, newest first. */
function historyRows(count: number) {
  return Array.from({ length: count }, (_, i) => (
    <Row
      key={i}
      tone={i % 3 === 0 ? 'danger' : 'warning'}
      title={i % 3 === 0 ? 'Gate, Camera offline' : 'Yard, Low quality only'}
      message={
        i % 3 === 0 ? 'Gate stopped sending video.' : 'Yard is recording in low quality only.'
      }
      line={`${String(i + 1)} h ago, lasted 4 min, 1 drop`}
      dismiss={false}
    />
  ));
}

interface HistoryRow {
  id: string;
  tone: StatusTone;
  problem: string;
  lasted: string;
}

const HISTORY: readonly HistoryRow[] = [
  { id: 'a', tone: 'danger', problem: 'Gate, Camera offline', lasted: '4 min' },
  { id: 'b', tone: 'warning', problem: 'Yard, Low quality only', lasted: '12 min' },
];

/**
 * History's Table from a tablet up: its severity column a `dot` column (24 px by Table's default)
 * or, as the Don't, a plain column with no width, left a share of the spare width.
 */
function HistoryTable({ dot }: { dot: boolean }) {
  const columns: TableColumn<HistoryRow>[] = [
    {
      key: 'severity',
      header: 'Severity',
      hideHeader: true,
      kind: dot ? 'dot' : undefined,
      render: (row) => <StatusDot tone={row.tone} />,
    },
    { key: 'problem', header: 'Problem', minWidth: 200, render: (row) => row.problem },
    { key: 'lasted', header: 'Lasted', width: 80, render: (row) => row.lasted },
  ];
  return <Table label="History" columns={columns} rows={HISTORY} rowKey={(row) => row.id} />;
}

export function HealthProblemsSpecimen() {
  const api = useMemo(() => createApiClient({ fetch: createMockControlPlane(NOW).fetch }), []);
  return (
    <div className={styles.stack}>
      <ApiContext value={api}>
        <HealthProblems />
      </ApiContext>
      <DoDont
        good={{
          example: (
            <ul className={systemStyles.problems}>
              <Row
                tone="danger"
                title="Gate, Camera offline"
                message="Gate stopped sending video."
                line="For 1 h 37 min, 1 drop, 1 h 28 min lost"
                dismiss={false}
              />
              <Row
                tone="warning"
                title="Yard, Low quality only"
                message="Yard is recording in low quality only."
                line="For 40 min, 3 drops, 12 min lost"
                dismiss
              />
            </ul>
          ),
          why: 'Dismiss on a warning only; an error stays until it is over. A dismissed warning leaves the list and stays in History.',
        }}
        bad={{
          example: (
            <ul className={systemStyles.problems}>
              <Row
                tone="danger"
                title="Gate, Camera offline"
                message="Gate stopped sending video."
                line="For 1 h 37 min · 1 h 28 min lost"
                dismiss
              />
              <Row
                tone="danger"
                title="Yard, Low quality only (dismissed)"
                message="Yard is recording in low quality only."
                line="For 40 min"
                dismiss={false}
              />
            </ul>
          ),
          why: 'a Dismiss button on an error, a red row for a dismissed warning, or a middle dot in the muted line.',
        }}
      />
      <DoDont
        good={{
          example: (
            <div className={styles.stack}>
              <ul className={systemStyles.problems}>{historyRows(5)}</ul>
              <div className={systemStyles.more}>
                <Button variant="secondary">Load more</Button>
              </div>
            </div>
          ),
          why: 'History shows the latest 5; Load more (waiting while its page comes) shows 5 more and goes once nothing is left. A new filter or time goes back to 5.',
        }}
        bad={{
          example: <ul className={systemStyles.problems}>{historyRows(12)}</ul>,
          why: 'every row of the range at once, a 30 d table running down the page.',
        }}
      />
      <DoDont
        good={{
          example: <HistoryTable dot />,
          why: 'The severity dot in a 24 px column, as every status column; Problem starts beside it.',
        }}
        bad={{
          example: <HistoryTable dot={false} />,
          why: 'a severity column drawn as a plain column with no width: the fixed-layout table gives it a share of the spare width, so Problem starts mid-table.',
        }}
      />
    </div>
  );
}
