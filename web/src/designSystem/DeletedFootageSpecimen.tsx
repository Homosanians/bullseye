import type { ReactNode } from 'react';
import { Button } from '../components/Button';
import { CellStack } from '../components/CellStack';
import { ConfirmAction } from '../components/ConfirmDialog';
import { Table, type TableColumn } from '../components/Table';
import settings from '../screens/settings/settings.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

interface Row {
  name: string;
  deleted: boolean;
  high: string;
  low: string;
  oldest: string;
}

const ROWS: Row[] = [
  { name: 'Dune', deleted: false, high: '41.2 GB', low: '8.20 GB', oldest: 'Nov 13, 1:09 PM' },
  { name: 'nvt-3', deleted: true, high: '–', low: '228 MB', oldest: 'Nov 2, 6:40 AM' },
];

/** The camera's cell as Storage per camera draws it: the name whole, then its tag and its action under it. */
function nameCell(row: Row, action: ReactNode): ReactNode {
  return (
    <span className={settings.perCameraCell}>
      <span className={settings.perCameraName}>
        <span className={settings.perCameraLabel}>{row.name}</span>
      </span>
      {row.deleted && (
        <span className={settings.perCameraTags}>
          <span className={settings.ownTag}>deleted</span>
          {action}
        </span>
      )}
    </span>
  );
}

const figures: TableColumn<Row>[] = [
  { key: 'high', header: 'High quality', width: 120, render: (row) => row.high },
  {
    key: 'low',
    header: 'Low quality',
    width: 140,
    render: (row) => (
      <CellStack value={row.low} detail={row.deleted ? 'goes first for space' : '9 of 12 d'} />
    ),
  },
  { key: 'oldest', header: 'Oldest footage', width: 150, render: (row) => row.oldest },
];

/** The action in the camera's cell, under the name: the first column, which never scrolls out of view. */
function inNameCell(action: (row: Row) => ReactNode): TableColumn<Row>[] {
  return [
    {
      key: 'camera',
      header: 'Camera',
      minWidth: 120,
      render: (row) => nameCell(row, row.deleted ? action(row) : null),
    },
    ...figures,
  ];
}

/** The Don't: the action in a last column, past the edge of a box narrower than the table. */
const inLastColumn: TableColumn<Row>[] = [
  {
    key: 'camera',
    header: 'Camera',
    minWidth: 120,
    render: (row) => nameCell(row, null),
  },
  ...figures,
  {
    key: 'actions',
    header: 'Actions',
    hideHeader: true,
    width: 130,
    render: (row) =>
      row.deleted ? (
        <Button variant="linkDanger" onClick={() => undefined}>
          Delete footage
        </Button>
      ) : null,
  },
];

function confirmed(row: Row): ReactNode {
  return (
    <ConfirmAction
      label="Delete footage"
      title={`Delete footage of ${row.name}?`}
      confirmLabel="Delete footage"
      destructive
      onConfirm={() => new Promise<void>((resolve) => window.setTimeout(resolve, 1200))}
    >
      Bullseye deletes 228 MB of recordings and event footage of {row.name}. This cannot be undone.
      1 open case holds 12.0 MB of it: that stays until it ages out.
    </ConfirmAction>
  );
}

const good = inNameCell(confirmed);
const deletesAtOnce = inNameCell(() => (
  <Button variant="destructive" onClick={() => undefined}>
    Delete
  </Button>
));

/**
 * Storage per camera's "Delete footage" (patterns/settings.md): on a deleted
 * camera's row only, a red text link under its name that asks first, naming the camera, the size
 * and what cases keep. The first Don't deletes at once from a plain button; the second puts the
 * link in a last column, clipped where the table is wider than its box.
 */
export function DeletedFootageSpecimen() {
  return (
    <>
      <DoDont
        stacked
        good={{
          example: (
            <Table
              label="Storage per camera"
              columns={good}
              stickyFirstColumn
              rows={ROWS}
              rowKey={(row) => row.name}
            />
          ),
          why: 'a red "Delete footage" link on the deleted camera’s row only, for an admin, under its name; its ConfirmAction names the camera, the size and what cases keep, and stays busy until Bullseye answers.',
        }}
        bad={{
          example: (
            <Table
              label="Storage per camera, deleting at once"
              columns={deletesAtOnce}
              rows={ROWS}
              rowKey={(row) => row.name}
            />
          ),
          why: 'a filled "Delete" button that deletes at once: nothing names the camera or the size, nothing says it cannot be undone or what cases keep.',
        }}
      />
      <DoDont
        good={{
          example: (
            <div className={styles.panelFrame}>
              <Table
                label="Storage per camera, in a narrow card"
                columns={good}
                stickyFirstColumn
                rows={ROWS}
                rowKey={(row) => row.name}
              />
            </div>
          ),
          why: 'the action in the sticky first column (stickyFirstColumn), under the whole name and its tag: the figures scroll under it inside the table’s box, the name and the action never leave the view.',
        }}
        bad={{
          example: (
            <div className={styles.panelFrame}>
              <Table
                label="Storage per camera, its action past the edge"
                columns={inLastColumn}
                rows={ROWS}
                rowKey={(row) => row.name}
              />
            </div>
          ),
          why: 'an action clipped at a table’s edge: a last Actions column past the card’s width, reached only with the sideways scrollbar.',
        }}
      />
    </>
  );
}
