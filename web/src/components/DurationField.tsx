import { useState } from 'react';
import { NumberField } from './NumberField';
import { Select } from './Select';
import styles from './DurationField.module.css';

/** The units a duration can be typed in. */
export const DURATION_UNITS = [
  { value: 's', label: 'sec', seconds: 1 },
  { value: 'min', label: 'min', seconds: 60 },
  { value: 'h', label: 'hours', seconds: 3600 },
] as const;

/**
 * The units a length counted in days is typed in (how long a session lasts): hours and days. A
 * setting opts in (`DurationSetting` `units`); every other length keeps sec, min and hours.
 */
export const LONG_DURATION_UNITS = [
  { value: 'h', label: 'hours', seconds: 3600 },
  { value: 'd', label: 'days', seconds: 86_400 },
] as const;

export interface DurationUnit {
  readonly value: string;
  readonly label: string;
  readonly seconds: number;
}

/** A field's units, smallest first. */
export type DurationUnits = readonly [DurationUnit, ...DurationUnit[]];

/** The largest unit that shows a number of seconds whole: 600 is 10 min, 90 stays 90 sec. */
export function durationUnitOf(
  seconds: number,
  units: DurationUnits = DURATION_UNITS,
): DurationUnit {
  for (let index = units.length - 1; index > 0; index--) {
    const unit = units[index];
    if (unit && seconds >= unit.seconds && seconds % unit.seconds === 0) return unit;
  }
  return units[0];
}

/** Seconds in words, in their largest whole unit: "10 min", "90 sec", "2 hours", "30 days". */
export function formatDuration(seconds: number, units: DurationUnits = DURATION_UNITS): string {
  const unit = durationUnitOf(seconds, units);
  return `${String(seconds / unit.seconds)} ${unit.label}`;
}

export interface DurationFieldProps {
  label: string;
  /** In seconds; null is empty (the field's `emptyMeans`). */
  seconds: number | null;
  onChange: (seconds: number | null) => void;
  /** The shortest and longest the server takes, in seconds. */
  min: number;
  max: number;
  /** What an empty field means, said as its placeholder ("The camera's"). */
  emptyMeans?: string;
  disabled?: boolean;
  invalid?: boolean;
  /** The id of the text that describes the number (its problem, under it). */
  describedBy?: string;
  /** The label is read out only: a settings row's label names the field. */
  hideLabel?: boolean;
  /** The units offered, smallest first: sec, min and hours unless the length is counted in days. */
  units?: DurationUnits;
}

/**
 * A duration kept in seconds, typed as a number and a unit (sec, min, hours), out of a settings
 * row: the filter editor's "Stays at least" and a subscription's break. `DurationSetting` is the
 * same field bound to a setting (`screens/settings/fields.tsx`).
 */
export function DurationField({
  label,
  seconds,
  onChange,
  min,
  max,
  emptyMeans,
  disabled,
  invalid,
  describedBy,
  hideLabel = false,
  units = DURATION_UNITS,
}: DurationFieldProps) {
  const [unit, setUnit] = useState<DurationUnit>(() =>
    seconds === null || seconds === 0 ? (units[1] ?? units[0]) : durationUnitOf(seconds, units),
  );
  const [text, setText] = useState(seconds === null ? '' : String(seconds / unit.seconds));
  const set = (nextText: string, nextUnit: DurationUnit) => {
    setText(nextText);
    setUnit(nextUnit);
    const value = nextText.trim() === '' ? null : Number(nextText);
    onChange(
      value === null || !Number.isFinite(value) ? null : Math.round(value * nextUnit.seconds),
    );
  };
  return (
    <div
      className={styles.durationField}
      data-empty-means={emptyMeans === undefined ? undefined : ''}
    >
      <NumberField
        label={label}
        min={Math.max(0, Math.ceil(min / unit.seconds))}
        max={Math.floor(max / unit.seconds)}
        step={1}
        value={text}
        disabled={disabled}
        invalid={invalid}
        describedBy={describedBy}
        hideLabel={hideLabel}
        placeholder={emptyMeans}
        onChange={(next) => {
          set(next, unit);
        }}
      />
      <Select
        label={`${label} unit`}
        hideLabel
        options={units}
        value={unit.value}
        onChange={(event) => {
          const next = units.find((one) => one.value === event.target.value);
          if (next) set(text, next);
        }}
      />
    </div>
  );
}
