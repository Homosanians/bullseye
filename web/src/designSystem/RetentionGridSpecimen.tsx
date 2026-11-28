import { useState } from 'react';
import { Collapsible } from '../components/Collapsible';
import { NumberField } from '../components/NumberField';
import { SegmentedControl } from '../components/SegmentedControl';
import {
  CompactRows,
  PhoneRows,
  SettingGroup,
  SettingNote,
  SettingRow,
  SettingSubheading,
} from '../components/SettingRow';
import { SplitControl } from '../components/SplitControl';
import { Switch } from '../components/Switch';
import { RetentionCellEditor, RetentionGrid } from '../screens/settings/RetentionGridView';
import { cellEstimates, presetGrid, type GridState } from '../screens/settings/retentionGrid';
import { useRetentionGridEdit } from '../screens/settings/retentionGridEdit';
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

/** A grid driven as a screen drives it (`useRetentionGridEdit`): a refused edit is held, never drafted. */
function Demo({ start, presets = true }: { start: GridState; presets?: boolean }) {
  const [drafted, setDrafted] = useState(start);
  const edit = useRetentionGridEdit({
    saved: start,
    drafted,
    onEdit: (report) => {
      if (!report.blocked) setDrafted(report.grid);
    },
  });
  return (
    <RetentionGrid
      grid={edit.grid}
      estimates={estimatesOf(edit.grid)}
      presets={presets}
      onChange={edit.change}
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

/**
 * The grid on its screens (retention grid plan, Task 6), as a camera's Retention panel draws it: the strategy as text
 * (global only), the grid under its Kept footage heading, then Space split collapsed with its summary. The Don't: the
 * split's rows left open beside the grid.
 */
export function RetentionScreenSpecimen() {
  return (
    <DoDont
      stacked
      good={{
        example: (
          <div className={styles.rowKindsPanel}>
            <PhoneRows value={false}>
              <SettingGroup title="Retention">
                <SettingNote>Automatic, set on the Retention page</SettingNote>
                <SettingSubheading info="How long each of the four kinds of footage is kept.">
                  Kept footage
                </SettingSubheading>
                <Demo start={SAVER} />
                <Collapsible title="Space split" description="HQ/LQ by time 30 %, events 20 %">
                  <SettingRow label="The quality split" labelFor="group">
                    <SegmentedControl
                      label="The quality split"
                      options={[
                        { value: 'time', label: 'By time' },
                        { value: 'space', label: 'By space' },
                      ]}
                      value="time"
                      onChange={noop}
                    />
                  </SettingRow>
                </Collapsible>
              </SettingGroup>
            </PhoneRows>
          </div>
        ),
        why: 'the grid is what is kept; how the room is divided (the quality split, the slider, the event share) waits under Space split, its summary saying the split at a glance; the strategy is global, so a camera says it as text; a camera shows the age limit row only while it has its own.',
      }}
      bad={{
        example: (
          <div className={styles.rowKindsPanel}>
            <PhoneRows value={false}>
              <SettingGroup title="Retention">
                <SettingRow label="Keep footage" labelFor="group">
                  <SegmentedControl
                    label="Keep footage"
                    options={[
                      { value: 'space', label: 'Automatic' },
                      { value: 'days', label: 'Fixed days' },
                    ]}
                    value="space"
                    onChange={noop}
                  />
                </SettingRow>
                <Demo start={SAVER} />
                <SettingRow label="History or quality" labelFor="group" kind="block">
                  <SplitControl
                    label="History or quality"
                    value={30}
                    compact
                    firstLabel="High quality"
                    secondLabel="Low quality"
                    valueText="30% high quality"
                    onChange={noop}
                  />
                </SettingRow>
              </SettingGroup>
            </PhoneRows>
          </div>
        ),
        why: 'the strategy as a toggle on a camera, which follows the global one anyway, and the split slider open beside the grid: three knobs before the one picture that says what is kept.',
      }}
    />
  );
}
