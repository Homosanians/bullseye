import { useState } from 'react';
import { NumberField } from '../components/NumberField';
import { SegmentedControl } from '../components/SegmentedControl';
import { CompactRows, PhoneRows, SettingGroup, SettingRow } from '../components/SettingRow';
import { Switch } from '../components/Switch';
import { RetentionCellEditor, RetentionGrid } from '../screens/settings/RetentionGridView';
import {
  cellEstimates,
  cellProblem,
  presetGrid,
  type CellKey,
  type GridState,
} from '../screens/settings/retentionGrid';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * The retention grid (retention grid plan, Task 5): the four keep rules of footage as the camera's
 * 560 px panel draws them, the same grid as two stacked groups on a phone, a cell's editor as its
 * popover shows it, and the Don't: the age limit and the event mode stacked as rows beside it.
 */

const SAVER = presetGrid('saver');

/** The figures a camera's streams would give: room for 4 days of HQ and 14 of LQ, events reaching 7 days. */
const estimatesOf = (grid: GridState) =>
  cellEstimates(grid, { high: 4, low: 14 }, { high: 7, low: null }, null);

function errorsOf(grid: GridState) {
  const marks: Partial<Record<CellKey, { error?: string }>> = {};
  for (const key of ['regularHigh', 'regularLow', 'eventHigh', 'eventLow'] as const) {
    const error = cellProblem(grid, key);
    if (error !== null) marks[key] = { error };
  }
  return marks;
}

/** A grid with its own state, as a screen holds its draft. */
function Demo({ start, presets = true }: { start: GridState; presets?: boolean }) {
  const [grid, setGrid] = useState(start);
  return (
    <RetentionGrid
      grid={grid}
      estimates={estimatesOf(grid)}
      marks={errorsOf(grid)}
      presets={presets}
      onChange={setGrid}
    />
  );
}

const noop = () => undefined;

/** Desktop grid and phone stack, then the cell's editor as its popover draws it. */
export function RetentionGridSpecimen() {
  return (
    <DoDont
      stacked
      good={{
        example: (
          <div className={styles.rowKinds}>
            <div className={styles.rowKindsPanel}>
              <PhoneRows value={false}>
                <SettingGroup title="Retention">
                  <Demo start={SAVER} />
                </SettingGroup>
              </PhoneRows>
            </div>
            <div className={styles.rowKindsPhone}>
              <PhoneRows value>
                <SettingGroup title="Retention">
                  <Demo start={SAVER} />
                </SettingGroup>
              </PhoneRows>
            </div>
            <div className={styles.retentionGridEditor} role="group" aria-label="A cell's editor">
              <RetentionCellEditor grid={SAVER} cellKey="eventHigh" error={null} onRule={noop} />
            </div>
          </div>
        ),
        why: 'one picture for the four keep rules: presets above (Automatic only), each cell its rule and, muted under it, how long it really keeps; a cell opens its rule in a popover by it on a desktop window and in a sheet below 1024 px; under 420 px of its own width, two groups, Regular and Events, of value rows.',
      }}
      bad={{
        example: (
          <div className={styles.rowKindsPanel}>
            <CompactRows value>
              <PhoneRows value={false}>
                <SettingGroup title="Retention">
                  <SettingRow label="Age limit" labelFor="group">
                    <Switch label="Age limit" hideLabel checked onChange={noop} />
                  </SettingRow>
                  <SettingRow label="Days" labelFor="field">
                    {(ids) => (
                      <NumberField
                        id={ids.controlId}
                        label="Days"
                        hideLabel
                        value="7"
                        unit="days"
                        onChange={noop}
                      />
                    )}
                  </SettingRow>
                  <SettingRow
                    label="Event footage mode"
                    labelFor="group"
                    kind="choice"
                    summary="Share of space"
                  >
                    <SegmentedControl
                      label="Event footage mode"
                      options={[
                        { value: 'off', label: 'Off' },
                        { value: 'days', label: 'Fixed days' },
                        { value: 'share', label: 'Share of space' },
                      ]}
                      value="share"
                      onChange={noop}
                    />
                  </SettingRow>
                  <RetentionGrid
                    grid={SAVER}
                    estimates={estimatesOf(SAVER)}
                    presets
                    onChange={noop}
                  />
                </SettingGroup>
              </PhoneRows>
            </CompactRows>
          </div>
        ),
        why: 'the age limit and the event mode left as rows beside the grid: two more knobs that say what the cells already say, and can contradict them.',
      }}
    />
  );
}

/** A cell's problem, named by the cell, under it: Up to 0 h. */
export function RetentionGridProblemSpecimen() {
  const zero: GridState = {
    ...SAVER,
    cells: { ...SAVER.cells, regularHigh: { kind: 'upTo', hours: 0 } },
  };
  return (
    <div className={styles.rowKindsPanel}>
      <PhoneRows value={false}>
        <Demo start={zero} />
      </PhoneRows>
    </div>
  );
}
