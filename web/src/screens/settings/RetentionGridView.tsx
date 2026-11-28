import { ChevronRight } from 'lucide-react';
import {
  useCallback,
  useContext,
  useEffect,
  useId,
  useLayoutEffect,
  useRef,
  useState,
  type RefObject,
} from 'react';
import { useTranslation } from 'react-i18next';
import { DESKTOP_QUERY } from '../../breakpoints';
import { BottomSheet } from '../../components/BottomSheet';
import { Button } from '../../components/Button';
import { DurationField, LONG_DURATION_UNITS } from '../../components/DurationField';
import { Icon } from '../../components/Icon';
import { Popover } from '../../components/Popover';
import { SegmentedControl, type SegmentedOption } from '../../components/SegmentedControl';
import {
  NARROW_ROW_PX,
  PhoneRows,
  SettingMark,
  SettingResetButton,
} from '../../components/SettingRow';
import { Switch } from '../../components/Switch';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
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
import styles from './RetentionGridView.module.css';

/*
 * The retention grid (retention grid plan, Task 5; design-system/components.md, "Added for the
 * retention grid"): the four keep rules of footage, regular and event footage in high and low
 * quality, as one picture. It draws a `GridState` and hands back the next one; it keeps no state
 * and saves nothing itself.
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
  /** False under Fixed days (Q7): presets fill Automatic cells only. */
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
}

type RuleKind = CellRule['kind'];

const PRESET_NAMES: readonly PresetName[] = ['standard', 'eventsOnly', 'saver', 'custom'];
const isEvent = (key: CellKey) => key === 'eventHigh' || key === 'eventLow';
/** What Up to starts at when a cell turns to it: a day for regular footage, a week for events. */
const startHours = (key: CellKey) => (isEvent(key) ? 168 : 24);

/**
 * The grid's own width, kept up to date; null until it is known (a test's DOM), when the window
 * decides instead. The same rule as a setting row's (`NARROW_ROW_PX`).
 */
function useOwnWidth(box: RefObject<HTMLElement | null>): number | null {
  const [width, setWidth] = useState<number | null>(null);
  useLayoutEffect(() => {
    const element = box.current;
    if (!element) return;
    const read = () => {
      const next = element.clientWidth;
      setWidth(next > 0 ? next : null);
    };
    read();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(read);
    observer.observe(element);
    return () => {
      observer.disconnect();
    };
  }, [box]);
  return width;
}

export function RetentionGrid({
  grid,
  estimates,
  marks,
  presets,
  onChange,
  onReset,
  cellPaths,
}: RetentionGridProps) {
  const { t } = useTranslation('core');
  const base = useId();
  const root = useRef<HTMLDivElement>(null);
  const width = useOwnWidth(root);
  const forced = useContext(PhoneRows);
  const phoneWindow = useMediaQuery(PHONE_QUERY);
  const desktop = useMediaQuery(DESKTOP_QUERY);
  const narrow = forced ?? (width === null ? phoneWindow : width < NARROW_ROW_PX);
  // On a desktop window a cell opens a popover by it; below 1024 px a sheet with Done (as a row's choice).
  const inPopover = desktop;

  const [open, setOpen] = useState<CellKey | null>(null);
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
  const presetRow = presets && (
    <div className={styles.presets}>
      <span id={presetId} className={styles.presetLabel} aria-hidden="true">
        {t('retentionGrid.presetLabel')}
      </span>
      <SegmentedControl<PresetName>
        label={t('retentionGrid.presetLabel')}
        options={PRESET_NAMES.map((name) => ({
          value: name,
          label: presetName(name),
          // Custom is what an edited grid shows, never a choice to press.
          disabled: name === 'custom',
        }))}
        value={presetOf(grid)}
        onChange={(name) => {
          if (name !== 'custom') onChange(presetGrid(name));
        }}
      />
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

  const cellView = (key: CellKey, label: string | null) => {
    const estimate = estimates[key];
    const error = errorOf(key);
    const errorId = `${base}-${key}-error`;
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
            className={label === null ? styles.cellButton : styles.rowButton}
            aria-label={says}
            aria-haspopup="dialog"
            aria-expanded={expanded}
            aria-controls={expanded && inPopover ? editorId : undefined}
            aria-describedby={error !== null ? errorId : undefined}
            data-invalid={error !== null ? '' : undefined}
            disabled={off}
            onClick={(event) => {
              setAnchor(event.currentTarget);
              setOpen((was) => (was === key && inPopover ? null : key));
            }}
          >
            {label !== null && <span className={styles.rowLabel}>{label}</span>}
            <span className={styles.value}>
              <span className={styles.rule}>
                {overridden && <SettingMark />}
                {estimate.rule}
              </span>
              {estimate.detail !== null && <span className={styles.detail}>{estimate.detail}</span>}
            </span>
            {label !== null && !off && <Icon icon={ChevronRight} size="sm" />}
          </button>
          {/* In the grid it sits in the cell's top right corner, over the room the cell keeps for it, so a reset never
              narrows one cell of a row; in the stack, after the row, centred on it. */}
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

  return (
    <div
      ref={root}
      className={styles.root}
      role="group"
      aria-label={t('retentionGrid.label')}
      data-retention-grid=""
      data-layout={narrow ? 'stack' : 'grid'}
    >
      {presetRow}
      {narrow ? (
        <div className={styles.stack}>
          {(['regular', 'events'] as const).map((row) => {
            const headId = `${base}-${row}-head`;
            const keys: readonly CellKey[] =
              row === 'regular' ? ['regularHigh', 'regularLow'] : ['eventHigh', 'eventLow'];
            return (
              <div key={row} role="group" aria-labelledby={headId} className={styles.group}>
                <div className={styles.groupHead}>
                  <span id={headId} className={styles.groupTitle}>
                    {rowName(row)}
                  </span>
                  {row === 'regular' && kept}
                </div>
                {keys.map((key) =>
                  cellView(key, qualityName(key.endsWith('High') ? 'high' : 'low')),
                )}
              </div>
            );
          })}
        </div>
      ) : (
        <div className={styles.grid}>
          <span aria-hidden="true" />
          <span className={styles.columnHead}>{qualityName('high')}</span>
          <span className={styles.columnHead}>{qualityName('low')}</span>
          <div className={styles.rowHead}>
            <span className={styles.rowTitle}>{rowName('regular')}</span>
            {kept}
          </div>
          {cellView('regularHigh', null)}
          {cellView('regularLow', null)}
          <div className={styles.rowHead}>
            <span className={styles.rowTitle}>{rowName('events')}</span>
          </div>
          {cellView('eventHigh', null)}
          {cellView('eventLow', null)}
        </div>
      )}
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
 * One cell's rule: As space allows, Up to (a length in hours or days) and, on an event cell, Not
 * kept apart; under Fixed days a regular cell is always Up to. The cell's problem goes under the
 * length. Every change goes to the grid at once, as a row's control in a sheet does.
 */
export function RetentionCellEditor({
  grid,
  cellKey,
  error,
  onRule,
}: {
  grid: GridState;
  cellKey: CellKey;
  error: string | null;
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
  return (
    <>
      {kinds.length > 1 && (
        <SegmentedControl<RuleKind>
          label={t('retentionGrid.ruleLabel')}
          options={options}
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
            label={t('retentionGrid.upToField')}
            hideLabel
            seconds={rule.hours * 3600}
            min={3600}
            max={maxHours(grid, cellKey) * 3600}
            units={LONG_DURATION_UNITS}
            invalid={error !== null}
            describedBy={error !== null ? problemId : undefined}
            onChange={(seconds) => {
              onRule({ kind: 'upTo', hours: seconds === null ? 0 : seconds / 3600 });
            }}
          />
        </div>
      )}
      {error !== null && (
        <p id={problemId} className={styles.problem}>
          {error}
        </p>
      )}
    </>
  );
}
