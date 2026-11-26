import { useCallback, useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { SettingData } from '../../api/types';
import {
  choiceLocked,
  readAloneOrSome,
  toggleChoice,
  writeAloneOrSome,
  type AloneOrSomeRule,
} from '../../components/checklistRules';
import { Checkbox } from '../../components/Checkbox';
import { Popover } from '../../components/Popover';
import { useDismiss } from '../useDismiss';
import { InfoTip } from '../../components/InfoTip';
import { NumberField } from '../../components/NumberField';
import { RadioGroup } from '../../components/Radio';
import { RankedList } from '../../components/RankedList';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select, SelectField } from '../../components/Select';
import {
  DURATION_UNITS,
  durationUnitOf,
  formatDuration,
  type DurationUnit,
  type DurationUnits,
} from '../../components/DurationField';
import {
  SettingMark,
  SettingResetButton,
  SettingRow,
  type SettingReset,
} from '../../components/SettingRow';
import { Switch } from '../../components/Switch';
import { TextInput } from '../../components/TextInput';
import { useTwelveHour } from '../../time/boxTime';
import { clockText, parseClockText } from '../search/timeRange';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

/** Which layer a form edits: the words for where a value comes from differ. */
export type Layer = 'global' | 'camera';

export interface FieldProps {
  scope: SettingsScope;
  layer: Layer;
  path: string;
  label: string;
  /** The (i) text; defaults to the server's description of the setting. */
  info?: ReactNode;
  badge?: ReactNode;
  /**
   * More rows that belong to this one, shown under it (a choice that reveals rows). Never a note:
   * children sit outside the row, at the card's edge; a line about the control is `note`, a why is
   * the (i) (design-system `components.md`, SettingRow).
   */
  children?: ReactNode;
}

/** A choice's value as text: a string as it is, anything else as nothing. */
export const choiceText = (value: SettingData | null) =>
  typeof value === 'string' ? value : typeof value === 'number' ? String(value) : '';

/** The value a field shows: the edit if there is one, else what the server sent. */
export function current(scope: SettingsScope, path: string): SettingData | null {
  const edit = scope.draft[path];
  return edit !== undefined ? edit.wire : (scope.stored(path)?.value ?? null);
}

const plural = (value: number, unit: string) => `${value} ${unit}${value === 1 ? '' : 's'}`;

/** How a value reads in a caption: "30 days", "Always". */
export function describeValue(value: SettingData | null, unit: string): string {
  if (value === null) return 'not set';
  if (typeof value === 'boolean') return value ? 'on' : 'off';
  if (typeof value === 'number') {
    if (unit === 'days') return plural(value, 'day');
    if (unit === 'seconds') return `${value} s`;
    if (unit === 'percent') return `${value} %`;
    return String(value);
  }
  if (typeof value === 'string') return CHOICE_WORDS[value] ?? value;
  return `${value.length} ${value.length === 1 ? 'entry' : 'entries'}`;
}

const CHOICE_WORDS: Record<string, string> = {
  always: 'Always',
  events_only: 'Events only',
  never: 'Never',
  both: 'Both streams',
  main: 'Main only',
  sub: 'Sub only',
  protect_low_quality: 'Protect low quality',
  protect_high_quality: 'Protect high quality',
  equal: 'Equal',
  indefinite: 'Indefinitely',
  none: 'No preset',
  trust_on_first_use: 'Trust on first use',
  require_trusted: 'Require a trusted certificate',
  box: 'Sync from the server',
  ntp: 'Use NTP server',
  off: 'Off',
  '24h': '24-hour',
  '12h': '12-hour',
  dmy: 'Day, month, year',
  mdy: 'Month, day, year',
  ymd: 'Year, month, day',
  joystick: 'Joystick',
  buttons: 'Buttons',
};

export interface Caption {
  /** The reset button after the label; absent when there is nothing to reset. */
  reset?: SettingReset;
  /** Read out with the control, not shown. */
  description?: string;
  /** The value is this camera's own: the row gets the accent mark. */
  marked: boolean;
}

const sameValue = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b);

/**
 * Where a value comes from, said only where it helps: nothing visible for a default or an
 * inherited value (it is read out with the control instead). The reset button shows only when
 * it would change something: globally when the value differs from the built-in default (a stored
 * value equal to it does not count), on a camera whenever the camera has its own value, even one
 * equal to the global value, because an override pins the value against later global changes.
 */
export function caption(
  scope: SettingsScope,
  layer: Layer,
  path: string,
  label: string,
  format?: (value: SettingData | null) => string,
): Caption {
  const stored = scope.stored(path);
  if (!stored) return { marked: false };
  const words = format ?? ((value: SettingData | null) => describeValue(value, stored.unit));
  const draft = scope.draft[path];
  // On a camera, an edit back to the value it inherits anyway is no override: no mark, no reset.
  const back = draft !== undefined && !draft.inherit && scope.followsInherited(path, draft.wire);
  if (draft?.inherit || (back && stored.source === layer)) {
    return {
      description:
        layer === 'global'
          ? 'Returns to the default when saved.'
          : 'Follows the global setting again when saved.',
      marked: false,
    };
  }
  const edit = back ? undefined : draft;
  const own = edit !== undefined || stored.source === layer;
  const inherited = scope.inherited(path);
  const effective = edit !== undefined ? edit.wire : stored.value;
  const hasReset =
    layer === 'global' ? own && (inherited === undefined || !sameValue(effective, inherited)) : own;
  if (!hasReset) {
    return {
      description:
        layer === 'global'
          ? 'Default value.'
          : own
            ? undefined
            : `Follows the global setting: ${words(stored.value)}.`,
      marked: layer === 'camera' && own,
    };
  }
  const detail = inherited === undefined ? '' : `: ${words(inherited)}`;
  const lead = layer === 'global' ? 'Reset to default' : 'Use the global value';
  return {
    reset: {
      text: `${lead}${detail}`,
      name:
        layer === 'global'
          ? `Reset ${label} to default${detail}`
          : `Use the global value for ${label}${detail}`,
      disabled: scope.pending,
      onReset: () => {
        scope.reset(path);
        // The button goes with the reset; the field it reset takes the focus.
        scope.requestFocus(path);
      },
    },
    description: layer === 'global' ? 'Set here.' : 'Set for this camera.',
    marked: layer === 'camera',
  };
}

/** A value in words as a phone's summary row shows it ("None", not "none"). */
const asSummary = (words: string) => words.charAt(0).toUpperCase() + words.slice(1);

export const parseNumber = (text: string) =>
  text.trim() !== '' && Number.isFinite(Number(text)) ? Number(text) : null;

/** A number setting: days, seconds, a percent. */
export function NumberSetting({
  scope,
  layer,
  path,
  label,
  info,
  badge,
  unit,
  min,
  max,
  step = 1,
  scale = 1,
  placeholder,
  note,
  children,
}: FieldProps & {
  /** A short live value or a warning under the field ("≈ 4 days or more"), never help text. */
  note?: ReactNode;
  unit: string;
  min?: number;
  max?: number;
  step?: number | 'any';
  /** Stored units per shown unit: 60 shows a value kept in seconds as minutes (`min`, `max` and `unit` are the shown ones). */
  scale?: number;
  /** What an unset (optional) value stands for, in the empty field: "0.25, built in". */
  placeholder?: string;
}) {
  const stored = scope.stored(path);
  if (!stored) return null;
  const edit = scope.draft[path];
  // Rounded, so a stored 0.26 shown in hundredths reads 26, not 26.000000000000004.
  const shown = (value: number) => String(Math.round((value / scale) * 1e6) / 1e6);
  const text = edit?.text ?? (typeof stored.value === 'number' ? shown(stored.value) : '');
  const format =
    scale === 1
      ? undefined
      : (value: SettingData | null) =>
          typeof value === 'number' ? `${shown(value)} ${unit}` : describeValue(value, stored.unit);
  return (
    <>
      <SettingRow
        label={label}
        info={info ?? stored.description}
        badge={badge}
        path={path}
        error={scope.errors[path]}
        note={note}
        {...caption(scope, layer, path, label, format)}
      >
        {(ids) => (
          <NumberField
            id={ids.controlId}
            label={label}
            externalLabel
            unit={unit}
            min={min}
            max={max}
            step={step}
            value={text}
            placeholder={placeholder}
            invalid={ids.invalid}
            describedBy={ids.describedBy}
            onChange={(next) => {
              const value = parseNumber(next);
              const wire =
                value === null || scale === 1 ? value : Math.round(value * scale * 1000) / 1000;
              scope.setDraft(path, { text: next, wire, complete: value !== null });
            }}
          />
        )}
      </SettingRow>
      {children}
    </>
  );
}

export interface Choice {
  value: string;
  label: string;
  disabled?: boolean;
  /** An (i) about this choice alone, on its line (radios only): why a model is refused. A choice with nothing to explain has none. */
  info?: ReactNode;
  /** Why a disabled choice cannot be changed, read out with it (checklists only): "At least one source stays on…". */
  reason?: string;
}

/**
 * Whether a segmented choice is short enough to sit beside its label on a phone (`compact`): two
 * segments of a few words, 16 characters together at most ("By time | By space", "Main | Sub").
 * Three or more, or two long ones ("Automatic (by space) | Fixed days"), are a `choice`, a sheet
 * there. Decided by the choices, never by measuring, so the same choice is always placed alike.
 */
export function shortSegments(choices: readonly { label: string }[]): boolean {
  return choices.length <= 2 && choices.reduce((sum, one) => sum + one.label.length, 0) <= 16;
}

/** One of a few: a segmented capsule (default) or a row of radios. */
export function ChoiceSetting({
  scope,
  layer,
  path,
  label,
  info,
  badge,
  choices,
  look = 'segmented',
  shownAs,
  after,
  onChoose,
  note,
  children,
}: FieldProps & {
  choices: readonly Choice[];
  look?: 'segmented' | 'radios';
  /** Beside the control: an (i) about a disabled choice. */
  after?: ReactNode;
  /** Asked before a choice is taken; false keeps the old one (the page asks the user, and sets it itself when told to). */
  onChoose?: (next: string) => boolean;
  /** The choice to show as taken for the value in force (a value this place cannot take is shown as the one the box uses instead). */
  shownAs?: (value: string) => string;
  /** A short live line under the control (a value or a warning), as `NumberSetting` has. */
  note?: ReactNode;
}) {
  const stored = scope.stored(path);
  if (!stored) return null;
  const value = (shownAs ?? ((text: string) => text))(choiceText(current(scope, path)));
  const set = (next: string) => {
    if (onChoose && !onChoose(next)) return;
    scope.setDraft(path, { wire: next, complete: true });
  };
  const kind =
    look === 'radios' || !shortSegments(choices)
      ? {
          kind: 'choice' as const,
          summary: choices.find((choice) => choice.value === value)?.label ?? value,
        }
      : {};
  return (
    <>
      <SettingRow
        label={label}
        labelFor="group"
        info={info ?? stored.description}
        badge={badge}
        path={path}
        error={scope.errors[path]}
        {...kind}
        note={note}
        {...caption(scope, layer, path, label)}
      >
        {(ids) => {
          const control =
            look === 'segmented' ? (
              <SegmentedControl
                label={label}
                options={choices}
                value={value}
                onChange={set}
                invalid={ids.invalid}
                describedBy={ids.describedBy}
              />
            ) : (
              <RadioGroup
                label={label}
                options={choices.map((choice) => ({
                  ...choice,
                  after:
                    choice.info === undefined ? undefined : (
                      <InfoTip about={choice.label} placement="bottom" align="start">
                        {choice.info}
                      </InfoTip>
                    ),
                }))}
                value={value}
                onChange={set}
                invalid={ids.invalid}
                describedBy={ids.describedBy}
              />
            );
          return after ? (
            <div className={styles.withInfo}>
              {control}
              {after}
            </div>
          ) : (
            control
          );
        }}
      </SettingRow>
      {children}
    </>
  );
}

/** An on/off setting: a pill switch, named by its row (design-system `components.md`: on/off that acts at once or in settings). */
export function OnOffSetting({
  scope,
  layer,
  path,
  label,
  info,
  badge,
  note,
  disabled = false,
  ownOnly = false,
  children,
}: FieldProps & {
  /** A short live value under the switch (a module's state: "On for 2 cameras"), never help text. */
  note?: ReactNode;
  /** Not changeable now (a module that is not licensed): `note` says why. */
  disabled?: boolean;
  /** On only where this layer sets it (an experimental camera's autotrack): an "on" it would inherit shows off. */
  ownOnly?: boolean;
}) {
  const stored = scope.stored(path);
  if (!stored) return null;
  const own = scope.draft[path] !== undefined || stored.source === 'camera';
  const on = current(scope, path) === true && (!ownOnly || own);
  const set = (next: boolean) => {
    scope.setDraft(path, { wire: next, complete: true });
  };
  return (
    <>
      <SettingRow
        label={label}
        labelFor="group"
        info={info ?? stored.description}
        badge={badge}
        path={path}
        error={scope.errors[path]}
        note={note}
        {...caption(scope, layer, path, label)}
      >
        {(ids) => (
          <Switch
            label={label}
            hideLabel
            checked={on}
            disabled={disabled}
            invalid={ids.invalid}
            describedBy={ids.describedBy}
            onChange={set}
          />
        )}
      </SettingRow>
      {on && children}
    </>
  );
}

/** The control of some of a few: a checkbox per choice on one line (`ChecklistSetting`, `AloneOrSome`, and the design-system page). */
export function Checklist({
  labelledBy,
  label,
  describedBy,
  invalid = false,
  choices,
  ticked,
  onTick,
}: {
  /** The id of the text that names the group (a settings row's label)... */
  labelledBy?: string;
  /** ...or its name where no text names it alone (the boxes under "When woken by"). */
  label?: string;
  describedBy?: string;
  invalid?: boolean;
  choices: readonly Choice[];
  ticked: ReadonlySet<string>;
  onTick: (choice: string, on: boolean) => void;
}) {
  return (
    <div
      role="group"
      aria-labelledby={labelledBy}
      aria-label={labelledBy === undefined ? label : undefined}
      aria-describedby={describedBy}
      className={styles.checklist}
    >
      {choices.map((choice) => (
        <Checkbox
          key={choice.value}
          label={choice.label}
          checked={ticked.has(choice.value)}
          disabled={choice.disabled}
          invalid={invalid}
          describedBy={describedBy}
          aria-description={choice.disabled ? choice.reason : undefined}
          onChange={(event) => {
            onTick(choice.value, event.target.checked);
          }}
        />
      ))}
    </div>
  );
}

/**
 * One setting in a cell of a dense table, drawn as a settings row draws it on one line: the accent
 * mark for the layer's own value, the control, and the reset after it; where the value comes from
 * (and a refusal) is read out with the control through `describedBy`. `shown` is `caption()`'s.
 * The mark's place is held when it is not shown, so a change never moves the control off the
 * line of its column.
 * It only edits the layer's draft: the screen's Save bar saves it, as every other setting
 *.
 */
export function SettingCell({
  shown,
  describedBy,
  error,
  path,
  children,
}: {
  shown: Caption;
  describedBy: string;
  error?: string;
  path?: string;
  children: ReactNode;
}) {
  return (
    <span className={styles.settingCell} data-setting-path={path}>
      <SettingMark shown={shown.marked} />
      {children}
      {shown.reset && <SettingResetButton reset={shown.reset} />}
      <span id={describedBy} className="sr-only">
        {[shown.description, error].filter(Boolean).join(' ')}
      </span>
    </span>
  );
}

/**
 * Some of a few, as a list of words on the wire (`detection.labels`): a checkbox per choice on the
 * control's line, in the order of `choices`. Ticking none is a value of its own (an empty list).
 */
export function ChecklistSetting({
  scope,
  layer,
  path,
  label,
  info,
  badge,
  choices,
  children,
}: FieldProps & {
  choices: readonly Choice[];
}) {
  const stored = scope.stored(path);
  if (!stored) return null;
  const value = current(scope, path);
  const ticked = new Set(Array.isArray(value) ? value.map(String) : []);
  const format = (shown: SettingData | null) =>
    Array.isArray(shown)
      ? shown.length === 0
        ? 'none'
        : choices
            .filter((choice) => shown.map(String).includes(choice.value))
            .map((choice) => choice.label)
            .join(', ')
      : describeValue(shown, stored.unit);
  const set = (choice: string, on: boolean) => {
    const next = toggleChoice(
      choices.map((one) => one.value),
      ticked,
      choice,
      on,
      {},
    );
    if (next !== null) scope.setDraft(path, { wire: next, complete: true });
  };
  return (
    <>
      <SettingRow
        label={label}
        labelFor="group"
        info={info ?? stored.description}
        badge={badge}
        path={path}
        error={scope.errors[path]}
        kind="choice"
        summary={asSummary(format(value))}
        {...caption(scope, layer, path, label, format)}
      >
        {(ids) => (
          <Checklist
            labelledBy={ids.labelId}
            describedBy={ids.describedBy}
            invalid={ids.invalid}
            choices={choices}
            ticked={ticked}
            onTick={set}
          />
        )}
      </SettingRow>
      {children}
    </>
  );
}

/**
 * What a setting that is one choice alone or a set of the others shows (`detection.wake`): the
 * alone choice and the words for the set ("When woken by") as two radios, the set's choices as the
 * boxes under them, and the wire rule that joins them (`AloneOrSomeRule`).
 */
export interface AloneOrSomeShape {
  rule: AloneOrSomeRule;
  /** The alone choice's words ("Always"). */
  aloneLabel: string;
  /** The words of the radio over the boxes ("When woken by"), which also name the boxes. */
  someLabel: string;
  /** The choices of the set, in `rule.order`. */
  choices: readonly Choice[];
  /** At least one box stays ticked while the set is chosen. */
  keepOne?: boolean;
  /** Why the last ticked box is disabled, read out with it (with `keepOne`). */
  keepOneReason?: string;
}

/**
 * One choice alone, or a set of the others, as two choices ("Always" is
 * exclusive and the others combine, so it is never a box among them): a `RadioGroup` of the alone
 * choice and the set, and under it the set's `Checklist`, enabled only while the set is chosen.
 * Leaving the alone choice brings back the set ticked before it, or the rule's `otherwise`. The
 * one control of a settings row (`AloneOrSomeSetting`) and of a table cell's popover
 * (`AloneOrSomeCell`).
 */
export function AloneOrSome({
  shape,
  label,
  labelledBy,
  value,
  onChange,
  invalid = false,
  describedBy,
}: {
  shape: AloneOrSomeShape;
  /** Names the radios where no text on screen does ("Woken by on Gate" in a popover)... */
  label: string;
  /** ...or the id of the text that does (a settings row's label): the one name of the radios. */
  labelledBy?: string;
  /** The wire value: a list of words. */
  value: SettingData | null;
  onChange: (wire: string[]) => void;
  invalid?: boolean;
  describedBy?: string;
}) {
  const { rule } = shape;
  const read = readAloneOrSome(value, rule);
  // The set to bring back when Always is left: remembered with the very value this control wrote
  // for Always, so a Discard, a reset or a value from elsewhere (a different list) forgets it and
  // the set is the rule's `otherwise`, never an older one.
  const [kept, setKept] = useState<{ wire: SettingData | null; some: readonly string[] } | null>(
    null,
  );
  const lastSome = kept !== null && kept.wire === value ? kept.some : rule.otherwise;
  const ticked = new Set(read.some);
  const rules = { keepOne: shape.keepOne ?? false };
  return (
    <div className={styles.aloneOrSome}>
      <RadioGroup
        label={label}
        labelledBy={labelledBy}
        options={[
          { value: 'alone', label: shape.aloneLabel },
          { value: 'some', label: shape.someLabel },
        ]}
        value={read.alone ? 'alone' : 'some'}
        invalid={invalid}
        describedBy={describedBy}
        onChange={(mode) => {
          if (mode === 'alone') {
            const wire = writeAloneOrSome(true, [], rule);
            setKept(read.some.length > 0 ? { wire, some: read.some } : null);
            onChange(wire);
          } else {
            onChange(writeAloneOrSome(false, lastSome, rule));
          }
        }}
      />
      <div className={styles.aloneOrSomeSet}>
        <Checklist
          label={shape.someLabel}
          invalid={invalid}
          describedBy={describedBy}
          choices={shape.choices.map((choice) => {
            const last = !read.alone && choiceLocked(choice.value, ticked, rules);
            return {
              ...choice,
              disabled: choice.disabled || read.alone || last,
              reason: last ? shape.keepOneReason : choice.reason,
            };
          })}
          ticked={read.alone ? new Set() : ticked}
          onTick={(choice, on) => {
            const next = toggleChoice(rule.order, ticked, choice, on, rules);
            if (next !== null) onChange(writeAloneOrSome(false, next, rule));
          }}
        />
      </div>
    </div>
  );
}

/** The value of an `AloneOrSome` setting in words: "Always", "Motion, camera events, sound", or `none`. */
export function aloneOrSomeWords(value: unknown, shape: AloneOrSomeShape, none: string): string {
  const read = readAloneOrSome(value, shape.rule);
  if (read.alone) return shape.aloneLabel;
  const words = shape.choices
    .filter((choice) => read.some.includes(choice.value))
    .map((choice, index) => (index === 0 ? choice.label : choice.label.toLowerCase()));
  return words.length === 0 ? none : words.join(', ');
}

/**
 * The value of an `AloneOrSome` setting in words that fit one line of a table cell: one source by
 * its name ("Motion"), every one `all` ("All sources"), some of them a count (`count`: "2 sources"),
 * the alone choice ("Always") or `none`. Never cut short. The whole is `aloneOrSomeWords`, for the
 * cell's title and its name.
 */
export function aloneOrSomeShort(
  value: unknown,
  shape: AloneOrSomeShape,
  words: { none: string; all: string; count: (count: number) => string },
): string {
  const read = readAloneOrSome(value, shape.rule);
  if (read.alone) return shape.aloneLabel;
  const labels = shape.choices
    .filter((choice) => read.some.includes(choice.value))
    .map((choice) => choice.label);
  const [first] = labels;
  if (first === undefined) return words.none;
  if (labels.length === 1) return first;
  if (labels.length === shape.choices.length) return words.all;
  return words.count(labels.length);
}

/** One choice alone or a set of the others, as a settings row: `AloneOrSome` as its control, stacked. */
export function AloneOrSomeSetting({
  scope,
  layer,
  path,
  label,
  info,
  badge,
  shape,
  format,
  children,
}: FieldProps & {
  shape: AloneOrSomeShape;
  /** The value in words, for the caption ("Global value: Always"). */
  format: (value: SettingData | null) => string;
}) {
  const stored = scope.stored(path);
  if (!stored) return null;
  return (
    <>
      <SettingRow
        label={label}
        labelFor="group"
        info={info ?? stored.description}
        badge={badge}
        path={path}
        error={scope.errors[path]}
        kind="choice"
        summary={asSummary(format(current(scope, path)))}
        {...caption(scope, layer, path, label, format)}
      >
        {(ids) => (
          <AloneOrSome
            shape={shape}
            label={label}
            labelledBy={ids.labelId}
            value={current(scope, path)}
            invalid={ids.invalid}
            describedBy={ids.describedBy}
            onChange={(wire) => {
              scope.setDraft(path, { wire, complete: true });
            }}
          />
        )}
      </SettingRow>
      {children}
    </>
  );
}

/**
 * One choice alone or a set of the others in a dense table's cell: the value in short words on one
 * line of a field that looks and opens as a `Select` does (`SelectField`, its chevron), the whole
 * in its title and its name, so the row keeps the table's height; it opens a `Popover` holding the same `AloneOrSome` as the settings row.
 * A change edits the draft at once, as every cell does; the page's Save bar saves it. A refusal
 * marks the field and the controls. Escape, a press outside, or Tab past the last control (or
 * Shift+Tab before the first) closes it; the focus goes into it on open and back to the field.
 */
export function AloneOrSomeCell({
  shape,
  label,
  value,
  shown,
  words,
  onChange,
  invalid = false,
  describedBy,
}: {
  shape: AloneOrSomeShape;
  /** The setting's name with its place ("Woken by on Gate"): the button's and the popover's name. */
  label: string;
  value: SettingData | null;
  /** The value in words that fit one line ("All sources", `aloneOrSomeShort`): the field's text. */
  shown: string;
  /** The whole value in words ("Motion, camera events, sound"): the field's title and name. */
  words: string;
  onChange: (wire: string[]) => void;
  invalid?: boolean;
  describedBy?: string;
}) {
  const boxId = useId();
  const root = useRef<HTMLSpanElement>(null);
  const body = useRef<HTMLDivElement>(null);
  const [trigger, setTrigger] = useState<HTMLButtonElement | null>(null);
  const [open, setOpen] = useState(false);
  const close = useCallback(
    (byKeyboard: boolean) => {
      setOpen(false);
      if (byKeyboard) trigger?.focus();
    },
    [trigger],
  );
  useDismiss(open, root, close);
  useEffect(() => {
    if (open) body.current?.focus();
  }, [open]);
  return (
    <span ref={root} className={styles.aloneOrSomeCell}>
      <SelectField
        ref={setTrigger}
        shown={shown}
        title={words}
        invalid={invalid}
        aria-label={`${label}: ${words}`}
        aria-invalid={invalid || undefined}
        aria-describedby={describedBy}
        aria-expanded={open}
        aria-controls={open ? boxId : undefined}
        aria-haspopup="dialog"
        onClick={() => {
          setOpen((was) => !was);
        }}
      />
      {open && (
        <Popover
          anchor={trigger}
          id={boxId}
          placement="bottom-start"
          role="dialog"
          aria-label={label}
          className={styles.aloneOrSomePopover}
          onTabOut={() => {
            close(true);
          }}
        >
          <div ref={body} tabIndex={-1} className={styles.aloneOrSomeBody}>
            <AloneOrSome
              shape={shape}
              label={label}
              value={value}
              invalid={invalid}
              describedBy={describedBy}
              onChange={onChange}
            />
          </div>
        </Popover>
      )}
    </span>
  );
}

/**
 * An ordered preference list (the wanted codecs): `RankedList` as the row's control,
 * most wanted first. Empty, a value of its own, is said in `empty`'s words.
 */
export function RankedListSetting({
  scope,
  layer,
  path,
  label,
  info,
  badge,
  choices,
  empty,
  children,
}: FieldProps & { choices: readonly Choice[]; empty: string }) {
  const stored = scope.stored(path);
  if (!stored) return null;
  const value = current(scope, path);
  const values = Array.isArray(value) ? value.map(String) : [];
  const format = (shown: SettingData | null) =>
    Array.isArray(shown)
      ? shown.length === 0
        ? 'none'
        : shown
            .map(String)
            .map((one) => choices.find((choice) => choice.value === one)?.label ?? one)
            .join(', then ')
      : describeValue(shown, stored.unit);
  return (
    <>
      <SettingRow
        label={label}
        labelFor="group"
        info={info ?? stored.description}
        badge={badge}
        path={path}
        error={scope.errors[path]}
        kind="block"
        {...caption(scope, layer, path, label, format)}
      >
        {(ids) => (
          <RankedList
            label={label}
            labelledBy={ids.labelId}
            describedBy={ids.describedBy}
            invalid={ids.invalid}
            choices={choices}
            values={values}
            empty={empty}
            onChange={(next) => {
              scope.setDraft(path, { wire: next, complete: true });
            }}
          />
        )}
      </SettingRow>
      {children}
    </>
  );
}

/**
 * A number revealed by a choice ("Its own number of days" → the days): a row of its own under
 * the choice, with the setting's refusal when the number is what was refused.
 */
export function RevealedNumber({
  scope,
  path,
  label,
  unit,
  min,
  max,
  text,
  onText,
}: {
  scope: SettingsScope;
  path: string;
  label: string;
  unit: string;
  min?: number;
  max?: number;
  text: string;
  onText: (text: string) => void;
}) {
  return (
    <SettingRow label={label} path={path} error={scope.errors[path]}>
      {(ids) => (
        <NumberField
          id={ids.controlId}
          label={label}
          externalLabel
          unit={unit}
          min={min}
          max={max}
          value={text}
          invalid={ids.invalid}
          describedBy={ids.describedBy}
          onChange={onText}
        />
      )}
    </SettingRow>
  );
}

// One duration's units and words, shared with the controlled `DurationField` (components).
export {
  DURATION_UNITS,
  LONG_DURATION_UNITS,
  durationUnitOf,
  formatDuration,
  type DurationUnit,
  type DurationUnits,
} from '../../components/DurationField';

/**
 * A duration kept in seconds, typed as a number and a unit (sec, min, hours; hours and days for a
 * length counted in days, `units={LONG_DURATION_UNITS}`). The
 * unit shown is the largest that shows the value whole; while it is being edited the unit picked
 * stays, and picking another unit keeps the number, so "10" and "sec" is ten seconds.
 */
export function DurationSetting({
  scope,
  layer,
  path,
  label,
  info,
  badge,
  min,
  max,
  units = DURATION_UNITS,
  children,
}: FieldProps & {
  /** The shortest and longest the server takes, in seconds. */
  min: number;
  max: number;
  /** The units offered, smallest first: sec, min and hours unless the length is counted in days. */
  units?: DurationUnits;
}) {
  const [picked, setPicked] = useState<DurationUnit | null>(null);
  const stored = scope.stored(path);
  const edit = scope.draft[path];
  // Typing keeps the unit picked. A revert drops the edit, and a reset's edit carries the value
  // it returns to (its text in seconds): either way the unit is the value's own again.
  const typing = edit !== undefined && edit.inherit !== true;
  if (!typing && picked !== null) setPicked(null);
  if (!stored) return null;
  const shown = edit?.inherit ? edit.wire : stored.value;
  const seconds = typeof shown === 'number' ? shown : null;
  const unit =
    (typing ? picked : null) ??
    (seconds === null ? (units[1] ?? units[0]) : durationUnitOf(seconds, units));
  const text =
    (typing ? edit.text : undefined) ?? (seconds === null ? '' : String(seconds / unit.seconds));
  const set = (nextText: string, nextUnit: DurationUnit) => {
    setPicked(nextUnit);
    const value = parseNumber(nextText);
    scope.setDraft(path, {
      text: nextText,
      wire: value === null ? null : Math.round(value * nextUnit.seconds * 1000) / 1000,
      complete: value !== null,
    });
  };
  // The steppers and arrow keys roll into the next unit: 1 min down is 59 sec,
  // 1 hour down is 59 min, and 59 up is 1 of the larger unit. Typing never rolls.
  const index = units.indexOf(unit);
  const rollTo = (direction: 1 | -1): { text: string; unit: DurationUnit } | null => {
    const value = parseNumber(text);
    const smaller = units[index - 1];
    const larger = units[index + 1];
    if (direction === -1 && value === 1 && smaller) {
      const next = unit.seconds / smaller.seconds - 1;
      return next * smaller.seconds >= min ? { text: String(next), unit: smaller } : null;
    }
    if (direction === 1 && larger && value === larger.seconds / unit.seconds - 1) {
      return larger.seconds <= max ? { text: '1', unit: larger } : null;
    }
    return null;
  };
  const roll = (direction: 1 | -1) => {
    const next = rollTo(direction);
    if (next) set(next.text, next.unit);
    return next !== null;
  };
  const format = (value: SettingData | null) =>
    typeof value === 'number' ? formatDuration(value, units) : describeValue(value, stored.unit);
  return (
    <>
      <SettingRow
        label={label}
        info={info ?? stored.description}
        badge={badge}
        path={path}
        error={scope.errors[path]}
        kind="choice"
        summary={text === '' ? asSummary(format(shown ?? null)) : `${text} ${unit.label}`}
        {...caption(scope, layer, path, label, format)}
      >
        {(ids) => (
          <div className={styles.duration}>
            <NumberField
              id={ids.controlId}
              label={label}
              externalLabel
              min={Math.max(1, Math.ceil(min / unit.seconds))}
              max={Math.floor(max / unit.seconds)}
              onStep={roll}
              canStep={(direction) => rollTo(direction) !== null}
              value={text}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              onChange={(next) => {
                set(next, unit);
              }}
            />
            <Select
              label={`${label} unit`}
              hideLabel
              options={units}
              value={unit.value}
              describedBy={ids.describedBy}
              onChange={(event) => {
                const next = units.find((one) => one.value === event.target.value);
                if (next) set(text, next);
              }}
            />
          </div>
        )}
      </SettingRow>
      {children}
    </>
  );
}

/**
 * A time of day (`HH:MM`, box-local): typed on the box's clock ("01:00", or "1:00 AM" on a 12-hour
 * clock) in a text field, stored as `HH:MM`. Words that are no time are said under the field and
 * not saved. The night of the analysis budget (`analysis.overnight_from`, `_to`; 1f Task 19).
 */
export function ClockSetting({ scope, layer, path, label, info, badge, children }: FieldProps) {
  const { t } = useTranslation('core');
  const twelve = useTwelveHour();
  const stored = scope.stored(path);
  if (!stored) return null;
  const edit = scope.draft[path];
  const value = typeof stored.value === 'string' ? stored.value : '';
  const text = edit?.inherit
    ? clockText(typeof edit.wire === 'string' ? edit.wire : '', twelve)
    : (edit?.text ?? clockText(value, twelve));
  const example = clockText('01:00', twelve);
  const parsed = parseClockText(text);
  const refusal =
    edit !== undefined && edit.inherit !== true && (parsed === null || parsed === '')
      ? t('searchTime.notATime', { example })
      : undefined;
  const format = (shown: SettingData | null) =>
    typeof shown === 'string' ? clockText(shown, twelve) : describeValue(shown, stored.unit);
  return (
    <>
      <SettingRow
        label={label}
        info={info ?? stored.description}
        badge={badge}
        path={path}
        error={scope.errors[path] ?? refusal}
        {...caption(scope, layer, path, label, format)}
      >
        {(ids) => (
          <TextInput
            id={ids.controlId}
            label={label}
            hideLabel
            className={styles.clock}
            placeholder={example}
            value={text}
            invalid={ids.invalid}
            aria-describedby={ids.describedBy}
            onChange={(event) => {
              const next = parseClockText(event.target.value);
              scope.setDraft(path, {
                text: event.target.value,
                wire: next === null || next === '' ? null : next,
                complete: next !== null && next !== '',
              });
            }}
          />
        )}
      </SettingRow>
      {children}
    </>
  );
}
