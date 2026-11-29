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
import type { EventCost } from '../screens/settings/eventCost';
import { RetentionCellEditor, RetentionGrid } from '../screens/settings/RetentionGridView';
import { presetGrid, type GridState } from '../screens/settings/retentionGrid';
import { useRetentionGridEdit } from '../screens/settings/retentionGridEdit';
import {
  cellNumbers,
  keptEstimates,
  type CellNumbers,
  type FootageAges,
} from '../screens/settings/retentionNumbers';
import { RetentionTimeline } from '../screens/settings/RetentionTimeline';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * The retention grid (retention grid plan, Tasks 5 and 7): the timeline over the four rows as the
 * camera's 560 px panel and a phone draw them, a cell's editor as its popover shows it, and the
 * Don'ts: the outlined 2×2 boxes the owner turned down (look C, 2026-11-29), and the age limit and
 * the event mode stacked as rows beside the grid.
 */

const SAVER = presetGrid('saver');

/** What a camera's streams would give: 4 days of HQ and 38 of LQ fit, events in their share reach 9 and 60 days. */
const COST: EventCost = {
  mode: 'share',
  main: { regular: 4, regularOff: 5, events: 9 },
  sub: { regular: 38, regularOff: 40, events: 60 },
};
/** A box some weeks old: low quality at its limit, events not yet full. */
const AGES: FootageAges = {
  regular: { high: 0.5, low: 38 },
  events: { high: 3, low: 21 },
};

/** The numbers the timeline and the rows say for a grid, from the one source (`cellNumbers`). */
const numbersOf = (grid: GridState): CellNumbers => cellNumbers(grid, COST, AGES, null);
const estimatesOf = (grid: GridState) => keptEstimates(grid, numbersOf(grid));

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
      custom={edit.custom}
      header={<RetentionTimeline numbers={numbersOf(edit.grid)} />}
    />
  );
}

/**
 * The Don't: the four rules as outlined 2×2 boxes, each
 * repeating an estimate the cards beside it say with other numbers. Static: the grid has no such
 * layout any more.
 */
function OutlinedBoxes() {
  const boxes = [
    ['Continuous, high quality', 'Up to 12 h', 'Room for about 4 days'],
    ['Continuous, low quality', 'As space allows', '≈ 38 days'],
    ['Events, high quality', 'As space allows', '≈ 27 days'],
    ['Events, low quality', 'As space allows', '≈ 27 days'],
  ];
  return (
    <div className={styles.retentionBoxes} role="group" aria-label="Outlined boxes">
      <span />
      <span className={styles.retentionBoxHead}>High quality</span>
      <span className={styles.retentionBoxHead}>Low quality</span>
      {boxes.map(([name, rule, estimate], index) => (
        <div key={name} className={styles.retentionBoxCell}>
          {index % 2 === 0 && (
            <span className={styles.retentionBoxHead}>{index === 0 ? 'Continuous' : 'Events'}</span>
          )}
          <div className={styles.retentionBox}>
            <strong>{rule}</strong>
            <span>{estimate}</span>
          </div>
        </div>
      ))}
    </div>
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
              <SettingGroup title="Retention">
                <Demo start={SAVER} />
              </SettingGroup>
            </div>
            <div className={styles.rowKindsPhone}>
              <SettingGroup title="Retention">
                <Demo start={SAVER} />
              </SettingGroup>
            </div>
            <div className={styles.retentionGridEditor} role="group" aria-label="A cell's editor">
              <RetentionCellEditor grid={SAVER} cellKey="eventHigh" error={null} onRule={noop} />
            </div>
          </div>
        ),
        why: 'the presets (Automatic only), then the timeline (solid kept now, faint what more fits, a cap marked), then plain rows with hairlines under Continuous and Events, each row its quality, its rule in the accent colour and under it its reach in the text colour, now of fits (27 of 144 d); the whole row opens its rule in a popover on a desktop window and in a sheet below 1024 px, no chevron. The same rows on a phone.',
      }}
      bad={{
        example: (
          <div className={styles.rowKindsPanel}>
            <OutlinedBoxes />
          </div>
        ),
        why: 'outlined 2×2 boxes, each cell a bordered card: it reads as a generic template, and the estimate in each box ("≈ 27 days" for both qualities of events) disagrees with the split cards beside it. One picture, the timeline, and plain rows say it once.',
      }}
    />
  );
}

/** The Don't kept from the grid's first look: the age limit and the event mode as rows beside it. */
export function RetentionKnobsSpecimen() {
  return (
    <DoDont
      stacked
      good={{
        example: (
          <div className={styles.rowKindsPanel}>
            <SettingGroup title="Retention">
              <Demo start={SAVER} />
            </SettingGroup>
          </div>
        ),
        why: "the timeline and the four rows alone: the age limit is the global page's, and the event mode is what the event rows write.",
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
      <Demo start={zero} />
    </div>
  );
}

const SPLIT_OPTIONS = [
  { value: 'time', label: 'By days' },
  { value: 'space', label: 'By space' },
];

/** The HQ split row: the choice, the slider under it and its muted line, in the row's control column. */
function HqSplitDemo() {
  const [split, setSplit] = useState('time');
  const [share, setShare] = useState(30);
  return (
    <SettingRow
      kind="slider"
      summary=""
      label="HQ split"
      labelFor="group"
      note={`HQ keeps ${share}% of ${split === 'time' ? 'days' : 'space'}`}
    >
      <div className={styles.hqSplitDemo}>
        <SegmentedControl
          label="HQ split"
          options={SPLIT_OPTIONS}
          value={split}
          onChange={setSplit}
        />
        <SplitControl
          label="HQ share"
          value={share}
          compact
          firstLabel="High quality"
          secondLabel="Low quality"
          valueText={`${share}% high quality`}
          onChange={setShare}
        />
      </div>
    </SettingRow>
  );
}

const SHARING_OPTIONS = [
  { value: 'equal_time', label: 'Same days' },
  { value: 'equal_space', label: 'Same space' },
];
const STRATEGY_OPTIONS = [
  { value: 'space', label: 'Automatic (by space)' },
  { value: 'days', label: 'Fixed days' },
];

/**
 * The Retention page reads from the whole to the part: the mode, the cameras right under it, then
 * the kept footage rows, then the split inside a camera. The Don't: the whole-disk Cameras choice under the rows.
 */
export function RetentionOrderSpecimen() {
  const keep = (
    <SettingRow label="Keep footage" labelFor="group" kind="choice" summary="Automatic (by space)">
      <SegmentedControl
        label="Keep footage"
        options={STRATEGY_OPTIONS}
        value="space"
        onChange={noop}
      />
    </SettingRow>
  );
  const cameras = (
    <SettingRow label="Cameras" labelFor="group">
      <SegmentedControl
        label="Cameras"
        options={SHARING_OPTIONS}
        value="equal_time"
        onChange={noop}
      />
    </SettingRow>
  );
  return (
    <DoDont
      stacked
      good={{
        example: (
          <div className={styles.rowKindsPanel}>
            <SettingGroup title="How long footage is kept">
              {keep}
              {cameras}
              <Demo start={SAVER} />
              <Collapsible title="Space split" description="HQ by days 30%">
                {null}
              </Collapsible>
            </SettingGroup>
          </div>
        ),
        why: 'the mode, then how the disk is shared between the cameras, a form row in the same columns as Keep footage, then the kept footage rows, then the split inside a camera.',
      }}
      bad={{
        example: (
          <div className={styles.rowKindsPanel}>
            <SettingGroup title="How long footage is kept">
              {keep}
              <Demo start={SAVER} />
              {cameras}
            </SettingGroup>
          </div>
        ),
        why: 'a whole-disk choice under the per-camera rows: it reads as one more setting of the rows above it.',
      }}
    />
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
                <Collapsible
                  title="Space split"
                  description="HQ by days 30%, events 20%"
                  info={
                    <>
                      <p>
                        Each camera&apos;s space: Events share for events older than continuous
                        footage; the rest is continuous footage.
                      </p>
                      <p>
                        HQ split: how much of continuous footage stays in high quality, by days or
                        by space.
                      </p>
                    </>
                  }
                >
                  <HqSplitDemo />
                </Collapsible>
              </SettingGroup>
            </PhoneRows>
          </div>
        ),
        why: 'the grid is what is kept; how the room is divided (the HQ split with its slider, the event share) waits under Space split, its summary saying the split at a glance; the strategy is global, so a camera says it as text; a camera shows the age limit row only while it has its own.',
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
                <SettingRow label="HQ share" labelFor="group" kind="block">
                  <SplitControl
                    label="HQ share"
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

/**
 * The retention timeline (retention grid plan, Task 7): the camera's panel width and a phone's, and three states: a
 * cap that binds (continuous HQ up to 12 h), footage at its limit (low quality, one solid bar), and events only (no
 * regular bars). Its text alternative says every value.
 */
export function RetentionTimelineSpecimen() {
  const eventsOnly: GridState = { ...presetGrid('eventsOnly'), strategy: 'space' };
  return (
    <DoDont
      stacked
      good={{
        example: (
          <div className={styles.rowKinds}>
            <div className={styles.rowKindsPanel}>
              <RetentionTimeline numbers={numbersOf(SAVER)} />
            </div>
            <div className={styles.rowKindsPhone}>
              <RetentionTimeline numbers={numbersOf(SAVER)} />
            </div>
            <div className={styles.rowKindsPanel}>
              <RetentionTimeline numbers={numbersOf(eventsOnly)} />
            </div>
            <div className={styles.rowKindsPhone}>
              <RetentionTimeline
                numbers={cellNumbers(
                  presetGrid('standard'),
                  null,
                  { regular: { high: null, low: null }, events: { high: null, low: null } },
                  null,
                )}
              />
            </div>
          </div>
        ),
        why: "read only, back by dates: today at the right end, the farthest reach at the left, every calendar step kept; a lane per quality, named as the rows, its line the rows' numbers by kind; one run of colours, continuous from today then the events kept apart beyond it; solid is kept now, faint what more fits, a mark a cap; one image whose text says the dates; the legend, of only what is drawn, and the measuring line (polite) under it.",
      }}
      bad={{
        example: (
          <div className={styles.rowKindsPanel}>
            <p className={styles.caption}>High quality ≈ 4 days, low quality ≈ 38 days</p>
            <RetentionTimeline numbers={numbersOf(SAVER)} />
          </div>
        ),
        why: 'a second estimate beside the timeline, worked out without the event share and said with "≈": two numbers for one thing that disagree. The timeline and the rows say "now of fits" once.',
      }}
    />
  );
}
