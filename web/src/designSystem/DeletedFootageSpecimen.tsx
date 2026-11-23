import { Button } from '../components/Button';
import { CellStack } from '../components/CellStack';
import { ConfirmAction } from '../components/ConfirmDialog';
import { Table, type TableColumn } from '../components/Table';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

interface Row {
  name: string;
  deleted: boolean;
  high: string;
  low: string;
}

const ROWS: Row[] = [
  { name: 'Dune', deleted: false, high: '41.2 GB', low: '8.20 GB' },
  { name: 'nvt-3', deleted: true, high: '–', low: '228 MB' },
];

function columns(action: (row: Row) => React.ReactNode): TableColumn<Row>[] {
  return [
    {
      key: 'camera',
      header: 'Camera',
      minWidth: 120,
      render: (row) => (
        <span>
          {row.name}
          {row.deleted && <span className={styles.caption}> deleted</span>}
        </span>
      ),
    },
    { key: 'high', header: 'High quality', width: 120, render: (row) => row.high },
    {
      key: 'low',
      header: 'Low quality',
      width: 140,
      render: (row) => (
        <CellStack value={row.low} detail={row.deleted ? 'goes first for space' : '≈ 12 days'} />
      ),
    },
    { key: 'actions', header: 'Actions', hideHeader: true, width: 130, render: action },
  ];
}

/**
 * Storage per camera's "Delete footage" (patterns/settings.md): on a deleted
 * camera's row only, a red text link that asks first, naming the camera, the size and what cases
 * keep; the Don't deletes at once from a plain button.
 */
export function DeletedFootageSpecimen() {
  const good = columns((row) =>
    row.deleted ? (
      <ConfirmAction
        label="Delete footage"
        title={`Delete footage of ${row.name}?`}
        confirmLabel="Delete footage"
        destructive
        onConfirm={() => new Promise<void>((resolve) => window.setTimeout(resolve, 1200))}
      >
        Bullseye deletes 228 MB of recordings and event footage of {row.name}. This cannot be
        undone. 1 open case holds 12.0 MB of it: that stays until it ages out.
      </ConfirmAction>
    ) : null,
  );
  const bad = columns((row) =>
    row.deleted ? (
      <Button variant="destructive" onClick={() => undefined}>
        Delete
      </Button>
    ) : null,
  );
  return (
    <DoDont
      stacked
      good={{
        example: (
          <Table label="Storage per camera" columns={good} rows={ROWS} rowKey={(row) => row.name} />
        ),
        why: 'a red "Delete footage" link on the deleted camera’s row only, for an admin; its ConfirmAction names the camera, the size and what cases keep, and stays busy until Bullseye answers.',
      }}
      bad={{
        example: (
          <Table
            label="Storage per camera, deleting at once"
            columns={bad}
            rows={ROWS}
            rowKey={(row) => row.name}
          />
        ),
        why: 'a filled "Delete" button that deletes at once: nothing names the camera or the size, nothing says it cannot be undone or what cases keep.',
      }}
    />
  );
}
