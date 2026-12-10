import {
  useCallback,
  useEffect,
  useId,
  useRef,
  useState,
  type CSSProperties,
  type ReactNode,
} from 'react';
import { useTranslation } from 'react-i18next';
import { DESKTOP_QUERY } from '../../breakpoints';
import { BottomSheet } from '../../components/BottomSheet';
import { Button } from '../../components/Button';
import { DurationField, LONG_DURATION_UNITS } from '../../components/DurationField';
import { cx } from '../../components/cx';
import { InfoTip } from '../../components/InfoTip';
import { Popover } from '../../components/Popover';
import { SegmentedControl, type SegmentedOption } from '../../components/SegmentedControl';
import { SettingMark, SettingNote, SettingResetButton } from '../../components/SettingRow';
import { Switch } from '../../components/Switch';
import { useFits, useRemeasure } from '../../components/useFits';
import { useMediaQuery } from '../../components/useMediaQuery';
import { useDismiss } from '../useDismiss';
import {
  maxHours,
  cellName,
  cellProblem,
  presetGrid,
  presetName,
  presetOf,
  qualityName,
  rowName,
  type CellEstimate,
  type CellKey,
  type CellRule,
  type GridState,
  type PresetName,
} from './retentionGrid';
import { EventLogCap } from './EventLogCap';
import styles from './RetentionGridView.module.css';

/*
 * The retention grid (design-system/components.md, "Added for
 * the retention grid"): the four keep rules of footage, regular and event footage in high and low
 * quality, as four rows under the presets, hairlines between them and no boxes
 * (the outlined 2×2 grid read as cheap). `RetentionTimeline` draws the picture above
 * it. It draws a `GridState` and hands back the next one; it keeps no state and saves nothing.
 */

/**
 * The contract: a screen drives the grid through `useRetentionGridEdit` (`retentionGridEdit.ts`),
 * never `draftsFor` alone. `grid` is the hook's grid, `onChange` its `change`. While a cell has a
 * problem the hook holds the grid the person made (so the cells show it, problems and all), reports
 * no drafts and `blocked`, and the screen keeps Save off; a refused grid is never saved, and no
 * draft from before it stays.
 */
export interface RetentionGridProps {
  /** The grid to draw: `useRetentionGridEdit`'s `grid`. */
  grid: GridState;
  estimates: Record<CellKey, CellEstimate>;
  /** Per cell: overridden on this camera (shows the reset), error text. */
  marks?: Partial<Record<CellKey, { overridden?: boolean; error?: string }>>;
  /** False under Fixed days: presets fill Automatic cells only. */
  presets: boolean;
  /** Every edit, valid or not: `useRetentionGridEdit`'s `change`. */
  onChange: (next: GridState) => void;
  /** The camera layer only: the cell's paths go back to inheriting. */
  onReset?: (key: CellKey) => void;
  /**
   * The settings each cell writes (`data-setting-paths`), so a refusal or a link to one of them (such as a retention
   * alert's `retention.cap_event_hq`) finds and focuses its cell.
   */
  cellPaths?: Partial<Record<CellKey, readonly string[]>>;
  /** What stands between the presets and the rows: the screen's `RetentionTimeline` (final reviews of PR 533). */
  header?: ReactNode;
  /** The grid Custom puts back: `useRetentionGridEdit`'s `custom`. None: Custom cannot be pressed. */
  custom?: GridState | null;
  /**
   * The event log's days, where they cap event footage Max allocated (Automatic with no age limit): the Events (i)
   * says so under its Max allocated line. None: the line is not drawn.
   */
  eventLogDays?: number | null;
  /**
   * The camera layer only: Global first on the preset row, chosen while the camera holds none of the grid's paths (the
   * cells then show what it inherits). Pressing it hands `onSelect` the return of them all to inheriting, never `onChange`.
   * A muted line under the track names the preset it inherits (`inherits`), "Global is Standard, set on the Retention
   * page.", and that preset is not offered again: picking it is following the global rows. Custom always stays, for the
   * camera's own rows, but under a global Custom, which is Global itself then ("Global is the rows set on the Retention
   * page"; a camera's own rows then choose no preset, their marks say them). The track keeps four short words, so it fits a phone whatever the Retention page has.
   */
  global?: { selected: boolean; onSelect: () => void; inherits: PresetName };
}

type RuleKind = CellRule['kind'];
/** A choice of the preset row: a preset, or Global on a camera. */
type PresetChoice = PresetName | 'global';

const PRESET_NAMES: readonly PresetName[] = ['standard', 'eventsOnly', 'saver', 'custom'];
const isEvent = (key: CellKey) => key === 'eventHigh' || key === 'eventLow';
/** What Up to starts at when a cell turns to it: a day for regular footage, a week for events. */
const startHours = (key: CellKey) => (isEvent(key) ? 168 : 24);

export function RetentionGrid({
  grid,
  estimates,
  marks,
  presets,
  onChange,
  onReset,
  cellPaths,
  header,
  custom = null,
  eventLogDays = null,
  global,
}: RetentionGridProps) {
  const { t } = useTranslation('core');
  const base = useId();
  const root = useRef<HTMLDivElement>(null);
  const probe = useRef<HTMLDivElement>(null);
  const desktop = useMediaQuery(DESKTOP_QUERY);
  // On a desktop window a row draws its rules in place when the widest of them fits,
  // else it opens a popover by
  // it; below 1024 px a sheet with Done (as a row's choice). Decided for the whole grid, by measure.
  const inline = useFits(root, probe, desktop);
  // Every number the rows show, each drawn in the probe one over another, so the probe's slot is as
  // wide as the widest as drawn (never the longest in letters: "1 d" is wider than "111").
  const details = [
    ...new Set(
      Object.values(estimates).flatMap((one) => (one.detail === null ? [] : [one.detail])),
    ),
  ];
  const detailSlot = useRef<HTMLSpanElement>(null);
  // The rows' numbers end in one column, so their choices line up at one right edge: as wide as
  // the widest number, read off the probe; again when the slot changes size, the web font's
  // arrival included.
  const [detailWidth, setDetailWidth] = useState<number | null>(null);
  useRemeasure({
    enabled: inline,
    measure: () => {
      const width = detailSlot.current?.getBoundingClientRect().width ?? 0;
      setDetailWidth(inline && width > 0 ? Math.ceil(width) : null);
    },
    observe: () => [detailSlot.current],
  });
  const inPopover = desktop && !inline;

  const [open, setOpen] = useState<CellKey | null>(null);
  // A popover (or a sheet) open when the rows turn inline, the window widening, closes: its rules
  // are in the row now, which takes the focus (PR 538 review). A new object each time, so the same
  // cell twice is focused twice.
  const [focusRow, setFocusRow] = useState<{ key: CellKey } | null>(null);
  if (inline && open !== null) {
    setFocusRow({ key: open });
    setOpen(null);
  }
  useEffect(() => {
    if (focusRow === null) return;
    const row = root.current?.querySelector(`[data-cell="${focusRow.key}"]`);
    const first =
      row?.querySelector<HTMLElement>('input:checked') ??
      row?.querySelector<HTMLElement>('input, button');
    first?.focus();
  }, [focusRow]);
  const [anchor, setAnchor] = useState<HTMLButtonElement | null>(null);
  const editorBody = useRef<HTMLDivElement>(null);
  const editorId = `${base}-editor`;

  const close = useCallback(
    (byKeyboard: boolean) => {
      setOpen(null);
      if (byKeyboard) anchor?.focus();
    },
    [anchor],
  );
  useDismiss(open !== null && inPopover, root, close);
  useEffect(() => {
    if (open === null || !inPopover) return;
    const body = editorBody.current;
    if (!body) return;
    const first =
      body.querySelector<HTMLElement>('input:checked') ??
      body.querySelector<HTMLElement>('input, button, [tabindex="0"]');
    (first ?? body).focus();
  }, [open, inPopover]);

  const errorOf = (key: CellKey) => marks?.[key]?.error ?? cellProblem(grid, key);
  const setRule = (key: CellKey, rule: CellRule) => {
    onChange({ ...grid, cells: { ...grid.cells, [key]: rule } });
  };

  const presetId = `${base}-preset`;
  // A camera's own rows that read as the preset it inherits (values kept from before) are its own: Custom, as Global
  // is not chosen and that preset is Global's.
  const own = presetOf(grid);
  const shownPreset: PresetChoice = global?.selected
    ? 'global'
    : global !== undefined && own === global.inherits
      ? 'custom'
      : own;
  const presetRow = presets && (
    <div className={styles.presets}>
      <span className={styles.presetHead}>
        <span id={presetId} className={styles.presetLabel} aria-hidden="true">
          {t('retentionGrid.presetLabel')}
        </span>
        <InfoTip about={t('retentionGrid.presetLabel')}>
          {global ? (
            <>
              <p>{t('retentionGrid.presetInfoGlobal')}</p>
              <p>{t('retentionGrid.presetInfo')}</p>
            </>
          ) : (
            t('retentionGrid.presetInfo')
          )}
        </InfoTip>
      </span>
      <SegmentedControl<PresetChoice>
        label={t('retentionGrid.presetLabel')}
        options={[
          ...(global
            ? [
                {
                  value: 'global' as const,
                  label: t('retentionGrid.preset.global'),
                },
              ]
            : []),
          ...PRESET_NAMES.filter((name) => name !== global?.inherits).map((name) => ({
            value: name,
            label: presetName(name),
            // Custom puts the person's own grid back; off while there is none.
            disabled: name === 'custom' && custom === null,
          })),
        ]}
        value={shownPreset}
        onChange={(name) => {
          if (name === 'global') global?.onSelect();
          else if (name !== 'custom') onChange(presetGrid(name));
          else if (custom !== null) onChange(custom);
        }}
      />
      {global && (
        <SettingNote className={styles.presetNote}>
          {global.inherits === 'custom'
            ? t('retentionGrid.preset.globalIsCustom')
            : t('retentionGrid.preset.globalIs', { preset: presetName(global.inherits) })}
        </SettingNote>
      )}
    </div>
  );

  const keptLabelId = `${base}-kept`;
  const kept = (
    <span className={styles.kept}>
      <span id={keptLabelId} className="sr-only">
        {t('retentionGrid.keptName')}
      </span>
      <Switch
        label={t('retentionGrid.kept')}
        labelPlacement="start"
        aria-labelledby={keptLabelId}
        checked={grid.regularKept}
        onChange={(on) => {
          onChange({ ...grid, regularKept: on });
        }}
      />
    </span>
  );

  const cellView = (key: CellKey) => {
    const estimate = estimates[key];
    const error = errorOf(key);
    const errorId = `${base}-${key}-error`;
    const detailId = `${base}-${key}-detail`;
    const noteId = `${base}-${key}-note`;
    const note = estimate.note ?? null;
    // Why the row's numbers are what they are: its own muted line under it, outside the held number column.
    const noteLine = note !== null && (
      <p id={noteId} className={styles.note} data-note="">
        {note}
      </p>
    );
    const overridden = marks?.[key]?.overridden === true;
    const name = cellName(key);
    const says =
      estimate.detail === null
        ? t('retentionGrid.says', { cell: name, rule: estimate.rule })
        : t('retentionGrid.saysWithDetail', {
            cell: name,
            rule: estimate.rule,
            detail: estimate.detail,
          });
    // Regular footage not kept: the cells say so, and the Kept switch is the way back.
    const off = !grid.regularKept && !isEvent(key);
    const expanded = open === key;
    if (inline) {
      return (
        <div
          key={key}
          className={styles.cell}
          data-cell={key}
          data-setting-paths={cellPaths?.[key]?.join(' ')}
        >
          <div className={styles.cellLine} data-reset={overridden && onReset ? '' : undefined}>
            <div
              className={styles.inlineRow}
              data-cell-line=""
              data-invalid={error !== null ? '' : undefined}
            >
              <span className={styles.rowLabel}>
                {overridden && <SettingMark />}
                {qualityName(key.endsWith('High') ? 'high' : 'low')}
              </span>
              {off ? (
                <span className={styles.offRule}>{estimate.rule}</span>
              ) : (
                <div className={styles.inlineControl}>
                  <RetentionCellEditor
                    grid={grid}
                    cellKey={key}
                    error={error}
                    name={name}
                    describedBy={error !== null ? errorId : undefined}
                    rulesDescribedBy={
                      [
                        estimate.detail === null ? null : detailId,
                        note === null ? null : noteId,
                        error === null ? null : errorId,
                      ]
                        .filter(Boolean)
                        .join(' ') || undefined
                    }
                    onRule={(rule) => {
                      setRule(key, rule);
                    }}
                  />
                  {/* Always drawn, empty when there is no number: the column is held, so every
                      row's controls end at one x, an Up to row's amount too. */}
                  <span id={detailId} className={styles.detail} data-detail="">
                    {estimate.detail}
                  </span>
                </div>
              )}
            </div>
            {overridden && onReset && (
              <SettingResetButton
                reset={{
                  text: t('retentionGrid.reset'),
                  name: t('retentionGrid.resetName', { cell: name }),
                  onReset: () => {
                    onReset(key);
                  },
                }}
              />
            )}
          </div>
          {noteLine}
          {error !== null && (
            <p id={errorId} className={styles.error}>
              {t('retentionGrid.problemOf', { cell: name, problem: error })}
            </p>
          )}
        </div>
      );
    }
    return (
      <div
        key={key}
        className={styles.cell}
        data-cell={key}
        data-setting-paths={cellPaths?.[key]?.join(' ')}
      >
        <div className={styles.cellLine} data-reset={overridden && onReset ? '' : undefined}>
          <button
            type="button"
            className={styles.rowButton}
            aria-label={says}
            aria-haspopup="dialog"
            aria-expanded={expanded}
            aria-controls={expanded && inPopover ? editorId : undefined}
            aria-describedby={
              [note === null ? null : noteId, error === null ? null : errorId]
                .filter(Boolean)
                .join(' ') || undefined
            }
            data-invalid={error !== null ? '' : undefined}
            disabled={off}
            onClick={(event) => {
              setAnchor(event.currentTarget);
              setOpen((was) => (was === key && inPopover ? null : key));
            }}
          >
            {/* Under its Regular or Events subheading a row is named by its quality; its button's name stays whole. */}
            <span className={styles.rowLabel}>
              {qualityName(key.endsWith('High') ? 'high' : 'low')}
            </span>
            <span className={styles.value}>
              <span className={styles.rule}>
                {overridden && <SettingMark />}
                {estimate.rule}
              </span>
              {estimate.detail !== null && <span className={styles.detail}>{estimate.detail}</span>}
            </span>
          </button>
          {/* After the row, centred on it. */}
          {overridden && onReset && (
            <SettingResetButton
              reset={{
                text: t('retentionGrid.reset'),
                name: t('retentionGrid.resetName', { cell: name }),
                onReset: () => {
                  onReset(key);
                },
              }}
            />
          )}
        </div>
        {noteLine}
        {error !== null && (
          <p id={errorId} className={styles.error}>
            {t('retentionGrid.problemOf', { cell: name, problem: error })}
          </p>
        )}
      </div>
    );
  };

  const editor = open !== null && (
    <RetentionCellEditor
      key={open}
      grid={grid}
      cellKey={open}
      error={errorOf(open)}
      onRule={(rule) => {
        setRule(open, rule);
      }}
    />
  );

  // The widest a row can be, drawn hidden: an event row's three rules, Up to's amount and the
  // longest number, beside the longer quality name. `useFits` measures it against the grid.
  const probeGrid: GridState = {
    ...grid,
    cells: { ...grid.cells, eventHigh: { kind: 'upTo', hours: 168 } },
  };
  const fitProbe = desktop && (
    <div className={styles.probeClip} aria-hidden="true">
      <div ref={probe} className={cx(styles.inlineRow, styles.probe)} data-fit-probe="">
        <span className={styles.rowLabel}>
          <SettingMark />
          {qualityName('high')}
        </span>
        <div className={styles.inlineControl}>
          <RetentionCellEditor
            grid={probeGrid}
            cellKey="eventHigh"
            error={null}
            name={cellName('eventHigh')}
            onRule={() => undefined}
          />
          {details.length > 0 && (
            <span ref={detailSlot} className={styles.probeDetails} data-probe-detail="">
              {details.map((one) => (
                <span key={one} className={styles.detail}>
                  {one}
                </span>
              ))}
            </span>
          )}
        </div>
        {onReset && <span className={styles.probeReset} />}
      </div>
    </div>
  );

  return (
    <div
      ref={root}
      className={styles.root}
      role="group"
      aria-label={t('retentionGrid.label')}
      data-retention-grid=""
      data-fit-room=""
      data-layout="rows"
      data-inline={inline ? '' : undefined}
      style={
        detailWidth === null
          ? undefined
          : ({ '--retention-detail-width': `${String(detailWidth)}px` } as CSSProperties)
      }
    >
      {fitProbe}
      {presetRow}
      {header}
      <div className={styles.rows}>
        {(['regular', 'events'] as const).map((row) => {
          const headId = `${base}-${row}-head`;
          const keys: readonly CellKey[] =
            row === 'regular' ? ['regularHigh', 'regularLow'] : ['eventHigh', 'eventLow'];
          return (
            // A quiet subheading over its two rows: Regular carries Kept; neither is a row of its own.
            <div key={row} role="group" aria-labelledby={headId} className={styles.group}>
              <div className={styles.groupHead}>
                <span id={headId} className={styles.groupTitle}>
                  {rowName(row)}
                </span>
                <InfoTip about={rowName(row)} placement="bottom" align="start">
                  {row === 'regular' ? (
                    <>
                      <p>{t('retentionGrid.ruleTips.regular.space')}</p>
                      <p>{t('retentionGrid.ruleTips.regular.upTo')}</p>
                    </>
                  ) : (
                    <>
                      <p>{t('retentionGrid.ruleTips.events.apart')}</p>
                      <p>{t('retentionGrid.ruleTips.events.space')}</p>
                      {eventLogDays !== null && <EventLogCap days={eventLogDays} />}
                      <p>{t('retentionGrid.ruleTips.events.upTo')}</p>
                    </>
                  )}
                </InfoTip>
                {row === 'regular' && kept}
              </div>
              <div className={styles.list}>{keys.map((key) => cellView(key))}</div>
            </div>
          );
        })}
      </div>
      {open !== null && inPopover && (
        <Popover
          anchor={anchor}
          id={editorId}
          placement="bottom-start"
          role="dialog"
          aria-label={cellName(open)}
          className={styles.popover}
          onTabOut={() => {
            close(true);
          }}
        >
          <div ref={editorBody} tabIndex={-1} className={styles.editor}>
            {editor}
          </div>
        </Popover>
      )}
      {open !== null && !inPopover && (
        <BottomSheet
          title={cellName(open)}
          onClose={() => {
            setOpen(null);
          }}
        >
          <div className={styles.editor}>{editor}</div>
          <div className={styles.sheetFoot}>
            <Button
              variant="primary"
              onClick={() => {
                setOpen(null);
              }}
            >
              {t('settingRow.done')}
            </Button>
          </div>
        </BottomSheet>
      )}
    </div>
  );
}

/**
 * One cell's rule: Max allocated, Up to (a length in hours or days) and, on an event cell, Not
 * kept apart; under Fixed days a regular cell is always Up to. The cell's problem goes under the
 * length. Every change goes to the grid at once, as a row's control in a sheet does.
 */
export function RetentionCellEditor({
  grid,
  cellKey,
  error,
  name,
  describedBy,
  rulesDescribedBy,
  onRule,
}: {
  grid: GridState;
  cellKey: CellKey;
  error: string | null;
  /**
   * Drawn in its row (a wide window's grid): the cell's name, which names its rules and its amount
   * (four rows on a page, never four groups called Rule), and its problem goes under the row
   * (`describedBy`). Left out in a popover or a sheet, which the cell names.
   */
  name?: string;
  describedBy?: string;
  /**
   * In its row: what describes the rules, the row's number ("12 of 14 d") and its problem, so a
   * screen reader hears the number the pressed row's name says (PR 538 review).
   */
  rulesDescribedBy?: string;
  onRule: (rule: CellRule) => void;
}) {
  const { t } = useTranslation('core');
  const rule = grid.cells[cellKey];
  const kinds: RuleKind[] = isEvent(cellKey)
    ? ['space', 'upTo', 'apart']
    : grid.strategy === 'days'
      ? ['upTo']
      : ['space', 'upTo'];
  const words: Record<RuleKind, string> = {
    space: t('retentionGrid.rule.space'),
    upTo: t('retentionGrid.upToChoice'),
    apart: t('retentionGrid.rule.apart'),
  };
  const options: SegmentedOption<RuleKind>[] = kinds.map((kind) => ({
    value: kind,
    label: words[kind],
  }));
  const problemId = useId();
  const inRow = name !== undefined;
  return (
    <>
      {kinds.length > 1 && (
        <SegmentedControl<RuleKind>
          label={inRow ? name : t('retentionGrid.ruleLabel')}
          options={options}
          describedBy={inRow ? rulesDescribedBy : undefined}
          value={rule.kind}
          onChange={(kind) => {
            if (kind === 'upTo') onRule({ kind: 'upTo', hours: startHours(cellKey) });
            else onRule({ kind });
          }}
        />
      )}
      {rule.kind === 'upTo' && (
        <div className={styles.length}>
          <DurationField
            label={
              inRow ? t('retentionGrid.upToFieldOf', { cell: name }) : t('retentionGrid.upToField')
            }
            hideLabel
            seconds={rule.hours * 3600}
            min={3600}
            max={maxHours(grid, cellKey) * 3600}
            units={LONG_DURATION_UNITS}
            invalid={error !== null}
            describedBy={inRow ? describedBy : error !== null ? problemId : undefined}
            onChange={(seconds) => {
              onRule({ kind: 'upTo', hours: seconds === null ? 0 : seconds / 3600 });
            }}
          />
        </div>
      )}
      {error !== null && !inRow && (
        <p id={problemId} className={styles.problem}>
          {error}
        </p>
      )}
    </>
  );
}
