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
  /** The label is read out only: a settings row's label names the field. */
  hideLabel?: boolean;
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
  hideLabel = false,
}: DurationFieldProps) {
  const [unit, setUnit] = useState<DurationUnit>(() =>
    seconds === null || seconds === 0 ? DURATION_UNITS[1] : durationUnitOf(seconds),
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
        hideLabel={hideLabel}
        placeholder={emptyMeans}
        onChange={(next) => {
          set(next, unit);
        }}
      />
      <Select
        label={`${label} unit`}
        hideLabel
        options={DURATION_UNITS}
        value={unit.value}
        onChange={(event) => {
          const next = DURATION_UNITS.find((one) => one.value === event.target.value);
          if (next) set(text, next);
        }}
      />
    </div>
  );
}
