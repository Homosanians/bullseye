import { useEffect, useRef, useState, type ReactNode } from 'react';
import type { SettingData } from '../../api/types';
import { Checkbox } from '../../components/Checkbox';
import { InfoTip } from '../../components/InfoTip';
import { NumberField } from '../../components/NumberField';
import { RadioGroup } from '../../components/Radio';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import {
  SettingMark,
  SettingResetButton,
  SettingRow,
  type SettingReset,
} from '../../components/SettingRow';
import { Switch } from '../../components/Switch';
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
  /** More rows that belong to this one, shown under it (a choice that reveals rows). */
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
  const edit = scope.draft[path];
  if (edit?.inherit) {
    return {
      description:
        layer === 'global'
          ? 'Returns to the default when saved.'
          : 'Follows the global setting again when saved.',
      marked: false,
    };
  }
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
  children,
}: FieldProps & {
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
  const text = edit?.text ?? (typeof stored.value === 'number' ? String(stored.value / scale) : '');
  const format =
    scale === 1
      ? undefined
      : (value: SettingData | null) =>
          typeof value === 'number'
            ? `${String(value / scale)} ${unit}`
            : describeValue(value, stored.unit);
  return (
    <>
      <SettingRow
        label={label}
        info={info ?? stored.description}
        badge={badge}
        path={path}
        error={scope.errors[path]}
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
  /** An (i) about this choice alone, on its line (radios only): a model's licence and training data. */
  info?: ReactNode;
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
}) {
  const stored = scope.stored(path);
  if (!stored) return null;
  const value = (shownAs ?? ((text: string) => text))(choiceText(current(scope, path)));
  const set = (next: string) => {
    if (onChoose && !onChoose(next)) return;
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
        wide={look === 'radios'}
        {...caption(scope, layer, path, label)}
      >
        {(ids) => {
          const control =
            look === 'segmented' ? (
              <SegmentedControl
                label={label}
                variant="track"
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

/** An on/off setting: a pill switch (default) or a checkbox. */
export function OnOffSetting({
  scope,
  layer,
  path,
  label,
  info,
  badge,
  look = 'switch',
  checkboxLabel,
  children,
}: FieldProps & {
  look?: 'switch' | 'checkbox';
  /** A word beside the checkbox; without it the checkbox is named by the row's label. */
  checkboxLabel?: string;
}) {
  const stored = scope.stored(path);
  if (!stored) return null;
  const on = current(scope, path) === true;
  const set = (next: boolean) => {
    scope.setDraft(path, { wire: next, complete: true });
  };
  return (
    <>
      <SettingRow
        label={label}
        labelFor={look === 'checkbox' && !checkboxLabel ? 'field' : 'group'}
        info={info ?? stored.description}
        badge={badge}
        path={path}
        error={scope.errors[path]}
        {...caption(scope, layer, path, label)}
      >
        {(ids) =>
          look === 'switch' ? (
            <Switch
              label={label}
              hideLabel
              checked={on}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              onChange={set}
            />
          ) : (
            <Checkbox
              id={checkboxLabel ? undefined : ids.controlId}
              label={checkboxLabel ?? ''}
              checked={on}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              onChange={(event) => {
                set(event.target.checked);
              }}
            />
          )
        }
      </SettingRow>
      {on && children}
    </>
  );
}

/** The control of some of a few: a checkbox per choice on one line (`ChecklistSetting`, and the design-system page). */
export function Checklist({
  labelledBy,
  describedBy,
  invalid = false,
  choices,
  ticked,
  onTick,
}: {
  labelledBy: string;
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
      {shown.marked && <SettingMark />}
      {children}
      {shown.reset && <SettingResetButton reset={shown.reset} />}
      <span id={describedBy} className="sr-only">
        {[shown.description, error].filter(Boolean).join(' ')}
      </span>
    </span>
  );
}

/** How long a typed number waits before a cell writes it, so "10" is not written as "1" first. */
export const TYPING_SAVE_MS = 500;

/**
 * Writes a layer's edits as they are made, for settings in table cells (no save bar): a choice at
 * once, a typed number once typing stops. The same edits are sent once: a refused value stays
 * marked at its cell until it is changed, and is never sent again on its own.
 */
export function useSaveAtOnce(scope: SettingsScope) {
  const changed = scope.changed();
  const edits = JSON.stringify(changed.map((path) => [path, scope.draft[path]]));
  const typing = changed.some((path) => scope.draft[path]?.text !== undefined);
  const latest = useRef(scope);
  const sent = useRef<string | null>(null);
  useEffect(() => {
    latest.current = scope;
  });
  const pending = scope.pending;
  const blocked = scope.notice !== null;
  useEffect(() => {
    if (edits === '[]' || pending || blocked || edits === sent.current) return;
    const timer = setTimeout(
      () => {
        if (!latest.current.complete()) return;
        sent.current = edits;
        latest.current.save();
      },
      typing ? TYPING_SAVE_MS : 0,
    );
    return () => {
      clearTimeout(timer);
    };
  }, [edits, typing, pending, blocked]);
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
}: FieldProps & { choices: readonly Choice[] }) {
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
    const next = choices
      .map((one) => one.value)
      .filter((one) => (one === choice ? on : ticked.has(one)));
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

/** The units a duration can be typed in. */
export const DURATION_UNITS = [
  { value: 's', label: 'sec', seconds: 1 },
  { value: 'min', label: 'min', seconds: 60 },
  { value: 'h', label: 'hours', seconds: 3600 },
] as const;

export type DurationUnit = (typeof DURATION_UNITS)[number];

/** The largest unit that shows a number of seconds whole: 600 is 10 min, 90 stays 90 sec. */
export function durationUnitOf(seconds: number): DurationUnit {
  for (let index = DURATION_UNITS.length - 1; index > 0; index--) {
    const unit = DURATION_UNITS[index];
    if (unit && seconds >= unit.seconds && seconds % unit.seconds === 0) return unit;
  }
  return DURATION_UNITS[0];
}

/** Seconds in words, in their largest whole unit: "10 min", "90 sec", "2 hours". */
export function formatDuration(seconds: number): string {
  const unit = durationUnitOf(seconds);
  return `${String(seconds / unit.seconds)} ${unit.label}`;
}

/**
 * A duration kept in seconds, typed as a number and a unit (sec, min, hours). The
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
  children,
}: FieldProps & {
  /** The shortest and longest the server takes, in seconds. */
  min: number;
  max: number;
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
    (typing ? picked : null) ?? (seconds === null ? DURATION_UNITS[1] : durationUnitOf(seconds));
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
  const index = DURATION_UNITS.indexOf(unit);
  const rollTo = (direction: 1 | -1): { text: string; unit: DurationUnit } | null => {
    const value = parseNumber(text);
    const smaller = DURATION_UNITS[index - 1];
    const larger = DURATION_UNITS[index + 1];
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
    typeof value === 'number' ? formatDuration(value) : describeValue(value, stored.unit);
  return (
    <>
      <SettingRow
        label={label}
        info={info ?? stored.description}
        badge={badge}
        path={path}
        error={scope.errors[path]}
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
              options={DURATION_UNITS}
              value={unit.value}
              describedBy={ids.describedBy}
              onChange={(event) => {
                const next = DURATION_UNITS.find((one) => one.value === event.target.value);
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
