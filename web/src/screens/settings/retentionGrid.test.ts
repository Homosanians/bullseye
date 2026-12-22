import i18next from 'i18next';
import { describe, expect, it } from 'vitest';
import { SETTING_DEFAULTS } from '../../api/settingDefaults';
import type { SettingData } from '../../api/types';
import {
  CAP_PATHS,
  CELL_KEYS,
  GRID_PATHS,
  cellName,
  cellProblem,
  draftsFor,
  formatCap,
  gridOf,
  gridOwnPaths,
  presetGrid,
  presetName,
  presetOf,
  qualityName,
  resetCell,
  rowName,
  strategyText,
  type CellKey,
  type CellRule,
  type GridState,
} from './retentionGrid';
import { cellNumbers, keptEstimates, type FootageAges } from './retentionNumbers';

type Values = Record<string, SettingData | null>;

/**
 * What each row says from the one source (the grid's own `cellEstimates` is gone): the room
 * of each quality, how far its events reach, the age limit; footage 6 h old in high quality, 2 days in low, events 3.
 */
function estimates(
  grid: GridState,
  room: { high: number | null; low: number | null },
  events: { high: number | null; low: number | null },
  maxDays: number | null,
  ages: FootageAges = { regular: { high: 0.25, low: 2 }, events: { high: 3, low: 3 } },
) {
  const stream = (regular: number | null, reach: number | null) =>
    regular === null ? null : { regular, regularOff: regular, events: reach ?? regular };
  const cost =
    room.high === null && room.low === null
      ? null
      : {
          mode: 'share' as const,
          main: stream(room.high, events.high),
          sub: stream(room.low, events.low),
        };
  return keptEstimates(grid, cellNumbers(grid, cost, ages, maxDays));
}

/** A reader over the built-in defaults with some paths changed, as the settings answer gives them. */
const reader =
  (changes: Values = {}) =>
  (path: string): SettingData | null =>
    path in changes ? (changes[path] ?? null) : (SETTING_DEFAULTS[path] ?? null);

const SPACE: CellRule = { kind: 'space' };
const APART: CellRule = { kind: 'apart' };
const upTo = (hours: number): CellRule => ({ kind: 'upTo', hours });

const withCell = (grid: GridState, key: CellKey, rule: CellRule): GridState => ({
  ...grid,
  cells: { ...grid.cells, [key]: rule },
});

describe('presets', () => {
  it('reads the built-in defaults (event mode share) as every cell Max allocated, preset Standard', () => {
    const grid = gridOf(reader(), 'space');
    expect(grid.regularKept).toBe(true);
    expect(grid.cells).toEqual({
      regularHigh: SPACE,
      regularLow: SPACE,
      eventHigh: SPACE,
      eventLow: SPACE,
    });
    expect(presetOf(grid)).toBe('standard');
  });

  it('writes nothing when Standard is chosen on the built-in defaults', () => {
    expect(draftsFor(presetGrid('standard'), gridOf(reader(), 'space'))).toEqual([]);
  });

  it('reads a stored event mode off (the old Standard) as both event cells Same as continuous, Custom, and rewrites nothing', () => {
    const stored = gridOf(reader({ 'retention.event_mode': 'off' }), 'space');
    expect(stored.cells).toEqual({
      regularHigh: SPACE,
      regularLow: SPACE,
      eventHigh: APART,
      eventLow: APART,
    });
    expect(presetOf(stored)).toBe('custom');
    expect(draftsFor(stored, stored)).toEqual([]);
    expect(draftsFor(presetGrid('standard'), stored)).toEqual([['retention.event_mode', 'share']]);
  });

  it('tells Standard, Events only and Saver apart', () => {
    expect(presetOf(presetGrid('standard'))).toBe('standard');
    expect(presetOf(presetGrid('eventsOnly'))).toBe('eventsOnly');
    expect(presetOf(presetGrid('saver'))).toBe('saver');
    expect(presetOf({ ...presetGrid('standard'), regularKept: false })).toBe('eventsOnly');
  });

  it('writes Standard as event mode share, four unset caps and recording.mode always', () => {
    const before = gridOf(
      reader({
        'recording.mode': 'events_only',
        'retention.event_mode': 'off',
        'retention.cap_regular_hq': 12,
        'retention.cap_regular_lq': 48,
        'retention.cap_event_hq': 168,
        'retention.cap_event_lq': 24,
      }),
      'space',
    );
    expect(Object.fromEntries(draftsFor(presetGrid('standard'), before))).toEqual({
      'recording.mode': 'always',
      'retention.event_mode': 'share',
      'retention.cap_regular_hq': null,
      'retention.cap_regular_lq': null,
      'retention.cap_event_hq': null,
      'retention.cap_event_lq': null,
    });
  });

  it('writes Saver as regular HQ 12 h and event HQ 168 h, with event LQ not kept apart', () => {
    const before = gridOf(reader(), 'space');
    expect(Object.fromEntries(draftsFor(presetGrid('saver'), before))).toEqual({
      'retention.cap_regular_hq': 12,
      'retention.event_quality': 'hq',
      'retention.cap_event_hq': 168,
    });
    expect(presetOf(presetGrid('saver'))).toBe('saver');
  });

  it('names an edited grid Custom', () => {
    expect(presetOf(withCell(presetGrid('saver'), 'regularHigh', upTo(13)))).toBe('custom');
    expect(presetOf(withCell(presetGrid('standard'), 'eventLow', APART))).toBe('custom');
  });

  it('names every grid under Fixed days Custom', () => {
    expect(presetOf(gridOf(reader(), 'days'))).toBe('custom');
  });

  it('reads and writes Events only through recording.mode', () => {
    const eventsOnly = gridOf(
      reader({ 'recording.mode': 'events_only', 'retention.event_mode': 'share' }),
      'space',
    );
    expect(eventsOnly.regularKept).toBe(false);
    expect(presetOf(eventsOnly)).toBe('eventsOnly');

    const before = gridOf(reader({ 'retention.event_mode': 'share' }), 'space');
    expect(draftsFor(presetGrid('eventsOnly'), before)).toEqual([
      ['recording.mode', 'events_only'],
    ]);
    expect(draftsFor(before, eventsOnly)).toEqual([['recording.mode', 'always']]);
  });

  it('lists every path it reads or writes, the four caps among them', () => {
    expect(Object.values(CAP_PATHS)).toEqual([
      'retention.cap_regular_hq',
      'retention.cap_regular_lq',
      'retention.cap_event_hq',
      'retention.cap_event_lq',
    ]);
    for (const path of [
      ...Object.values(CAP_PATHS),
      'recording.mode',
      'events.hold_window',
      'retention.event_mode',
      'retention.event_quality',
      'retention.tiered',
      'retention.high_quality_days',
      'retention.total_days',
      'retention.event_hq_days',
      'retention.event_lq_days',
    ]) {
      expect(GRID_PATHS).toContain(path);
    }
  });
});

describe('the mapping under Automatic', () => {
  it('maps both event cells Same as continuous to event mode off, and one to the quality of the other', () => {
    const before = gridOf(reader({ 'retention.event_mode': 'share' }), 'space');
    expect(before.cells.eventHigh).toEqual(SPACE);
    expect(before.cells.eventLow).toEqual(SPACE);

    const both = withCell(withCell(before, 'eventHigh', APART), 'eventLow', APART);
    expect(draftsFor(both, before)).toEqual([['retention.event_mode', 'off']]);

    expect(draftsFor(withCell(before, 'eventHigh', APART), before)).toEqual([
      ['retention.event_quality', 'lq'],
    ]);
    expect(draftsFor(withCell(before, 'eventLow', APART), before)).toEqual([
      ['retention.event_quality', 'hq'],
    ]);

    const lowOnly = gridOf(
      reader({ 'retention.event_mode': 'share', 'retention.event_quality': 'lq' }),
      'space',
    );
    expect(lowOnly.cells.eventHigh).toEqual(APART);
    expect(lowOnly.cells.eventLow).toEqual(SPACE);
  });

  it('reads a capped cell as Up to its hours', () => {
    const grid = gridOf(
      reader({
        'retention.event_mode': 'share',
        'retention.cap_regular_lq': 36,
        'retention.cap_event_hq': 168,
      }),
      'space',
    );
    expect(grid.cells).toEqual({
      regularHigh: SPACE,
      regularLow: upTo(36),
      eventHigh: upTo(168),
      eventLow: SPACE,
    });
  });

  it('reads a stored days mode under Automatic as Max allocated and writes it back as share', () => {
    const before = gridOf(reader({ 'retention.event_mode': 'days' }), 'space');
    expect(before.cells.eventHigh).toEqual(SPACE);
    expect(before.cells.eventLow).toEqual(SPACE);
    // Only an edit to an event cell converts it.
    expect(draftsFor(before, before)).toEqual([]);
    expect(draftsFor(withCell(before, 'regularHigh', upTo(12)), before)).toEqual([
      ['retention.cap_regular_hq', 12],
    ]);
    expect(Object.fromEntries(draftsFor(withCell(before, 'eventHigh', upTo(24)), before))).toEqual({
      'retention.event_mode': 'share',
      'retention.cap_event_hq': 24,
    });
  });
});

describe('the mapping under Fixed days', () => {
  it('reads the day settings as hours, shortened by the caps', () => {
    const grid = gridOf(
      reader({
        'retention.tiered': true,
        'retention.high_quality_days': 14,
        'retention.total_days': 30,
        'retention.cap_regular_lq': 36,
        'retention.event_mode': 'days',
        'retention.event_hq_days': 30,
        'retention.event_lq_days': 40,
        'retention.cap_event_lq': 100,
      }),
      'days',
    );
    expect(grid.cells).toEqual({
      regularHigh: upTo(14 * 24),
      regularLow: upTo(36),
      eventHigh: upTo(30 * 24),
      eventLow: upTo(100),
    });
    // Untiered, the main stream keeps the total days.
    expect(gridOf(reader(), 'days').cells.regularHigh).toEqual(upTo(30 * 24));
    // Share (the built-in default) is Max allocated, and valid as it stands; off is Same as continuous.
    const share = gridOf(reader(), 'days');
    expect([share.cells.eventHigh, share.cells.eventLow]).toEqual([SPACE, SPACE]);
    expect(CELL_KEYS.map((key) => cellProblem(share, key))).toEqual([null, null, null, null]);
    expect(gridOf(reader({ 'retention.event_mode': 'off' }), 'days').cells.eventLow).toEqual(APART);
  });

  it('writes a 12 h Fixed-days cell as one day and a 12 h cap, and 48 h as two days and no cap', () => {
    const before = gridOf(reader({ 'retention.tiered': true }), 'days');
    expect(
      Object.fromEntries(draftsFor(withCell(before, 'regularHigh', upTo(12)), before)),
    ).toEqual({
      'retention.high_quality_days': 1,
      'retention.cap_regular_hq': 12,
    });
    expect(draftsFor(withCell(before, 'regularHigh', upTo(48)), before)).toEqual([
      ['retention.high_quality_days', 2],
    ]);
  });

  it('clears a stale cap when the days alone now say the hours', () => {
    const before = gridOf(
      reader({
        'retention.tiered': true,
        'retention.high_quality_days': 1,
        'retention.cap_regular_hq': 50,
      }),
      'days',
    );
    expect(before.cells.regularHigh).toEqual(upTo(24));
    expect(
      Object.fromEntries(draftsFor(withCell(before, 'regularHigh', upTo(72)), before)),
    ).toEqual({
      'retention.high_quality_days': 3,
      'retention.cap_regular_hq': null,
    });
  });

  it('turns tiered on when regular HQ is shorter than LQ and off when equal', () => {
    const untiered = gridOf(reader({ 'retention.high_quality_days': 14 }), 'days');
    expect(
      Object.fromEntries(draftsFor(withCell(untiered, 'regularHigh', upTo(240)), untiered)),
    ).toEqual({
      'retention.tiered': true,
      'retention.high_quality_days': 10,
    });

    // Lengthening the low quality turns tiered on and keeps the main stream where it was.
    expect(
      Object.fromEntries(draftsFor(withCell(untiered, 'regularLow', upTo(40 * 24)), untiered)),
    ).toEqual({
      'retention.tiered': true,
      'retention.total_days': 40,
      'retention.high_quality_days': 30,
    });

    const tiered = gridOf(
      reader({ 'retention.tiered': true, 'retention.high_quality_days': 14 }),
      'days',
    );
    // Equal: tiered off, high_quality_days left as it is.
    expect(draftsFor(withCell(tiered, 'regularHigh', upTo(30 * 24)), tiered)).toEqual([
      ['retention.tiered', false],
    ]);
  });

  it('writes event days and turns the mode to days', () => {
    const before = gridOf(reader({ 'retention.event_mode': 'off' }), 'days');
    expect(Object.fromEntries(draftsFor(withCell(before, 'eventHigh', upTo(36)), before))).toEqual({
      'retention.event_mode': 'days',
      'retention.event_quality': 'hq',
      'retention.event_hq_days': 2,
      'retention.cap_event_hq': 36,
    });
  });
});

describe('validation', () => {
  it('refuses regular HQ longer than LQ under Fixed days, naming the cell', () => {
    const grid = withCell(gridOf(reader(), 'days'), 'regularHigh', upTo(31 * 24));
    expect(cellProblem(grid, 'regularHigh')).toBe(i18next.t('retentionGrid.problem.hqOverLq'));
    expect(cellProblem(grid, 'regularLow')).toBeNull();
    // Automatic has no such rule.
    const automatic = withCell(
      withCell(gridOf(reader(), 'space'), 'regularLow', upTo(12)),
      'regularHigh',
      upTo(48),
    );
    expect(cellProblem(automatic, 'regularHigh')).toBeNull();
  });

  it('refuses mixing Up to and Max allocated in the event row under Fixed days', () => {
    const grid = withCell(
      withCell(gridOf(reader(), 'days'), 'eventHigh', upTo(48)),
      'eventLow',
      SPACE,
    );
    expect(cellProblem(grid, 'eventLow')).toBe(i18next.t('retentionGrid.problem.eventMix'));
    expect(cellProblem(grid, 'eventHigh')).toBe(i18next.t('retentionGrid.problem.eventMix'));
    // Same as continuous mixes with either.
    expect(cellProblem(withCell(grid, 'eventLow', APART), 'eventHigh')).toBeNull();
    // Automatic allows the mix.
    const automatic = withCell(
      withCell(gridOf(reader(), 'space'), 'eventHigh', upTo(48)),
      'eventLow',
      SPACE,
    );
    expect(cellProblem(automatic, 'eventLow')).toBeNull();
  });

  it('refuses Up to 0 h with the spec text', () => {
    const grid = withCell(gridOf(reader(), 'space'), 'eventLow', upTo(0));
    expect(cellProblem(grid, 'eventLow')).toBe('Up to 0 h is not a cap; choose Max allocated');
    expect(cellProblem(grid, 'eventHigh')).toBeNull();
  });

  it('refuses more than 3650 days', () => {
    const grid = gridOf(reader(), 'space');
    expect(cellProblem(withCell(grid, 'regularLow', upTo(87_600)), 'regularLow')).toBeNull();
    expect(cellProblem(withCell(grid, 'regularLow', upTo(87_601)), 'regularLow')).toBe(
      i18next.t('retentionGrid.problem.tooLong', { days: 3650 }),
    );
  });

  it('refuses a part of an hour', () => {
    const grid = withCell(gridOf(reader(), 'space'), 'regularHigh', upTo(1.5));
    expect(cellProblem(grid, 'regularHigh')).toBe(i18next.t('retentionGrid.problem.wholeHours'));
  });
});

describe('what a cell shows', () => {
  it('names the cells, the rows, the presets and the strategy', () => {
    expect(cellName('eventLow')).toBe('Events, low quality');
    expect(rowName('regular')).toBe('Continuous');
    expect(qualityName('high')).toBe('High quality');
    expect(presetName('standard')).toBe('Standard');
    expect(presetName('custom')).toBe('Custom');
    expect(strategyText('days')).toBe('By time, set on the Retention page');
  });

  it('formats hours under 48 and whole days from 48', () => {
    expect(formatCap(12)).toBe('12 h');
    expect(formatCap(47)).toBe('47 h');
    expect(formatCap(48)).toBe('2 days');
    expect(formatCap(168)).toBe('7 days');
    expect(formatCap(50)).toBe('50 h');
  });

  it('shows a capped cell as Up to with what is kept now of the cap', () => {
    const grid = withCell(
      gridOf(reader({ 'retention.event_mode': 'off' }), 'space'),
      'regularHigh',
      upTo(12),
    );
    const shown = estimates(grid, { high: 4, low: 14 }, { high: null, low: null }, null);
    expect(shown.regularHigh).toEqual({ rule: 'Up to 12 h', detail: '6 h of up to 12 h' });
    expect(shown.regularLow).toEqual({ rule: 'Max allocated', detail: '2 d, 14 d expected' });
    expect(shown.eventHigh).toEqual({ rule: 'Same as continuous', detail: null });
  });

  it('shows an event cell at least as long as its regular cell', () => {
    const grid = withCell(gridOf(reader(), 'space'), 'eventLow', upTo(168));
    const shown = estimates(grid, { high: 4, low: 14 }, { high: null, low: 7 }, null);
    expect(shown.eventLow).toEqual({ rule: 'Up to 7 days', detail: '3 d, 14 d expected' });
    // Longer than the regular footage, the event cell shows its own reach.
    const longer = withCell(grid, 'eventHigh', SPACE);
    expect(estimates(longer, { high: 4, low: 14 }, { high: 9, low: 7 }, null).eventHigh).toEqual({
      rule: 'Max allocated',
      detail: '3 d, 9 d expected',
    });
  });

  it('shows the regular row as Not kept in Events only', () => {
    const shown = estimates(
      presetGrid('eventsOnly'),
      { high: 4, low: 14 },
      { high: 9, low: 20 },
      null,
    );
    expect(shown.regularHigh).toEqual({ rule: 'Not kept (events only)', detail: null });
    expect(shown.eventLow).toEqual({ rule: 'Max allocated', detail: '3 d, 20 d expected' });
  });

  it('bounds every estimate by max_days', () => {
    const grid = withCell(
      withCell(gridOf(reader(), 'space'), 'regularHigh', upTo(12)),
      'eventLow',
      SPACE,
    );
    const shown = estimates(grid, { high: 4, low: 14 }, { high: null, low: 20 }, 3);
    expect(shown.regularHigh.detail).toBe('6 h of up to 12 h');
    expect(shown.regularLow.detail).toBe('2 d of up to 3 d');
    // Events and regular footage both held by the age limit: the event row says the cap too.
    expect(shown.eventLow.detail).toBe('up to 3 d');
  });

  it('says nothing while there is no estimate', () => {
    const shown = estimates(
      gridOf(reader(), 'space'),
      { high: null, low: null },
      { high: null, low: null },
      null,
      { regular: { high: null, low: null }, events: { high: null, low: null } },
    );
    expect(shown.regularHigh).toEqual({ rule: 'Max allocated', detail: 'Not estimated yet' });
  });
});

describe('edits write only what changed', () => {
  it("resetting one event cell keeps the other cell's rule", () => {
    const inherited = gridOf(reader({ 'retention.event_mode': 'share' }), 'space');
    const own = gridOf(
      reader({
        'retention.event_mode': 'share',
        'retention.cap_event_hq': 24,
        'retention.cap_event_lq': 168,
      }),
      'space',
    );
    const reset = resetCell(own, inherited, 'eventHigh');
    expect(reset.cells.eventHigh).toEqual(SPACE);
    expect(reset.cells.eventLow).toEqual(upTo(168));
    expect(draftsFor(reset, own)).toEqual([['retention.cap_event_hq', null]]);

    const quality = gridOf(
      reader({ 'retention.event_mode': 'share', 'retention.event_quality': 'hq' }),
      'space',
    );
    const resetLow = resetCell(quality, inherited, 'eventLow');
    expect(resetLow.cells.eventHigh).toEqual(SPACE);
    expect(resetLow.cells.eventLow).toEqual(SPACE);
    expect(draftsFor(resetLow, quality)).toEqual([['retention.event_quality', 'split']]);
  });

  it('writes nothing for a grid read and written back unchanged', () => {
    const fixtures: [Values, 'space' | 'days'][] = [
      [{}, 'space'],
      [{ 'retention.event_mode': 'days' }, 'space'],
      [
        {
          'retention.event_mode': 'share',
          'retention.event_quality': 'lq',
          'retention.cap_regular_hq': 12,
        },
        'space',
      ],
      [
        {
          'retention.tiered': true,
          'retention.high_quality_days': 1,
          'retention.cap_regular_hq': 12,
          'retention.event_mode': 'days',
        },
        'days',
      ],
      [{ 'recording.mode': 'never' }, 'space'],
    ];
    for (const [values, strategy] of fixtures) {
      const grid = gridOf(reader(values), strategy);
      expect(draftsFor(grid, grid)).toEqual([]);
      expect(draftsFor({ ...grid, cells: { ...grid.cells } }, grid)).toEqual([]);
    }
  });

  it("writes only the edited cell's paths", () => {
    const before = gridOf(reader(), 'space');
    expect(draftsFor(withCell(before, 'regularHigh', upTo(12)), before)).toEqual([
      ['retention.cap_regular_hq', 12],
    ]);
  });

  it('never writes events.hold_window', () => {
    const before = gridOf(reader({ 'retention.event_mode': 'share' }), 'space');
    const paths = draftsFor(presetGrid('eventsOnly'), before).map(([path]) => path);
    expect(paths).not.toContain('events.hold_window');
  });

  it('a grid edit on a never camera does not write recording.mode', () => {
    const before = gridOf(reader({ 'recording.mode': 'never' }), 'space');
    expect(draftsFor(withCell(before, 'regularHigh', upTo(12)), before)).toEqual([
      ['retention.cap_regular_hq', 12],
    ]);
    // Not even a preset that would set it.
    const paths = draftsFor(presetGrid('eventsOnly'), before).map(([path]) => path);
    expect(paths).not.toContain('recording.mode');
    expect(draftsFor({ ...before, regularKept: !before.regularKept }, before)).toEqual([]);
  });
});

describe('PR 524 review', () => {
  /** Saver applied under Automatic, then the strategy switched to Fixed days. */
  const saverValues: Values = {
    'retention.total_days': 30,
    'retention.cap_regular_hq': 12,
    'retention.event_mode': 'share',
    'retention.event_quality': 'hq',
    'retention.cap_event_hq': 168,
  };

  it('reads Share with an event cap under Fixed days as Up to the shorter of the days and the cap', () => {
    const grid = gridOf(reader(saverValues), 'days');
    expect(grid.cells.eventHigh).toEqual(upTo(168));
    expect(grid.cells.eventLow).toEqual(APART);
    // Without a cap, Share is still Max allocated.
    const uncapped = gridOf(reader({ 'retention.event_mode': 'share' }), 'days');
    expect(uncapped.cells.eventHigh).toEqual(SPACE);
  });

  it('an Event LQ edit under Fixed days clears the stale event cap it no longer needs', () => {
    const before = gridOf(reader(saverValues), 'days');
    const drafts = Object.fromEntries(draftsFor(withCell(before, 'eventLow', upTo(720)), before));
    expect(drafts).toEqual({
      'retention.event_mode': 'days',
      'retention.event_quality': 'split',
      'retention.event_hq_days': 7,
      'retention.cap_event_hq': null,
    });
  });

  it('writing the event row as Share under Fixed days clears both event caps', () => {
    const before = gridOf(reader(saverValues), 'days');
    const next = withCell(withCell(before, 'eventHigh', SPACE), 'eventLow', SPACE);
    expect(Object.fromEntries(draftsFor(next, before))).toEqual({
      'retention.event_quality': 'split',
      'retention.cap_event_hq': null,
    });
  });

  it('writes nothing for a grid the validation refuses', () => {
    const before = gridOf(reader(), 'days');
    const hqOverLq = withCell(before, 'regularHigh', upTo(31 * 24));
    expect(cellProblem(hqOverLq, 'regularHigh')).not.toBeNull();
    expect(draftsFor(hqOverLq, before)).toEqual([]);
    const zero = withCell(gridOf(reader(), 'space'), 'regularLow', upTo(0));
    expect(draftsFor(zero, gridOf(reader(), 'space'))).toEqual([]);
  });

  it('writes nothing for a preset applied under Fixed days', () => {
    const before = gridOf(reader(), 'days');
    expect(draftsFor(presetGrid('saver'), before)).toEqual([]);
    expect(draftsFor(presetGrid('eventsOnly'), before)).toEqual([]);
  });

  it('shows a Share event cell under Fixed days as long as its regular days', () => {
    const grid = gridOf(reader({ 'retention.event_mode': 'share' }), 'days');
    const shown = estimates(grid, { high: 40, low: 40 }, { high: 90, low: 90 }, null);
    expect(shown.eventHigh).toEqual({ rule: 'Max allocated', detail: '3 d, 30 d expected' });
  });
});

describe('PR 527 controller notes', () => {
  it("a Share event cell under Fixed days lives its stream's days without the regular cap", () => {
    // Share under Fixed days keeps event footage the stream's own days; the regular cap shortens regular footage only.
    const grid = gridOf(
      reader({ 'retention.event_mode': 'share', 'retention.cap_regular_hq': 12 }),
      'days',
    );
    expect(grid.cells.regularHigh).toEqual(upTo(12));
    const shown = estimates(grid, { high: null, low: null }, { high: null, low: null }, null);
    expect(shown.eventHigh).toEqual({ rule: 'Max allocated', detail: '3 d, 30 d expected' });
  });
});

describe('PR 530 re-review', () => {
  it('under Fixed days a regular cell shows its room only when space runs out first', () => {
    const grid = gridOf(reader(), 'days');
    const short = estimates(grid, { high: 5.1, low: 5.1 }, { high: null, low: null }, null);
    expect(short.regularLow).toEqual({
      rule: 'Up to 30 days',
      detail: '2 d, 5 d expected, space runs out first',
    });
    const roomy = estimates(grid, { high: 40, low: 40 }, { high: null, low: null }, null);
    expect(roomy.regularLow).toEqual({ rule: 'Up to 30 days', detail: '2 d of up to 30 d' });
  });
});

describe("a camera's Global choice", () => {
  const owning =
    (...paths: string[]) =>
    (path: string) =>
      paths.includes(path);

  it('is the paths the grid writes that the camera holds, never the hold window it only reads', () => {
    expect(gridOwnPaths(owning(), 'always', 'always')).toEqual([]);
    expect(
      gridOwnPaths(
        owning('retention.cap_regular_hq', 'retention.event_quality', 'events.hold_window'),
        'always',
        'always',
      ),
    ).toEqual(['retention.event_quality', 'retention.cap_regular_hq']);
  });

  it("counts the camera's recording mode only where it says another Kept than the inherited mode", () => {
    const mode = owning('recording.mode');
    expect(gridOwnPaths(mode, 'events_only', 'always')).toEqual(['recording.mode']);
    expect(gridOwnPaths(mode, 'always', 'events_only')).toEqual(['recording.mode']);
    // A camera that does not record is the Recording rows' choice: Global neither reads nor resets it.
    expect(gridOwnPaths(mode, 'never', 'always')).toEqual([]);
  });
});
