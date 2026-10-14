import type { ReactNode } from 'react';
import type { SettingData } from '../../api/types';
import { Checkbox } from '../../components/Checkbox';
import { NumberField } from '../../components/NumberField';
import { RadioGroup } from '../../components/Radio';
import { SegmentedControl } from '../../components/SegmentedControl';
import { SettingRow, SettingSource } from '../../components/SettingRow';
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

/** How a value reads in "Inherits: …". */
export function describeValue(value: SettingData | null, unit: string): string {
  if (value === null) return 'not set';
  if (typeof value === 'boolean') return value ? 'On' : 'Off';
  if (typeof value === 'number') {
    if (unit === 'days') return plural(value, 'day');
    if (unit === 'seconds') return `${value} s`;
    if (unit === 'percent') return `${value} %`;
    return String(value);
  }
  if (typeof value === 'string') return CHOICE_WORDS[value] ?? value;
  return `${value.length} entries`;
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
};

/** "Default" / "Set here" at the global layer; "Inherits: 30 days" / "Set for this camera" on a camera. */
export function Source({
  scope,
  layer,
  path,
  label,
  format,
}: {
  scope: SettingsScope;
  layer: Layer;
  path: string;
  label: string;
  /** How the inherited value reads; defaults to the unit's words. */
  format?: (value: SettingData | null) => string;
}) {
  const stored = scope.stored(path);
  if (!stored) return null;
  const words = format ?? ((value: SettingData | null) => describeValue(value, stored.unit));
  const own = stored.source === layer;
  const text =
    layer === 'global'
      ? own
        ? 'Set here'
        : 'Default'
      : own
        ? 'Set for this camera'
        : `Inherits: ${words(stored.value)}`;
  return (
    <SettingSource
      text={text}
      disabled={scope.pending}
      onReset={
        own
          ? () => {
              scope.reset(path);
            }
          : undefined
      }
      resetLabel={
        layer === 'global' ? `Reset “${label}” to the default` : `Reset “${label}” to inherit`
      }
      resetText={layer === 'global' ? 'Reset' : 'Inherit'}
    />
  );
}

const parseNumber = (text: string) =>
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
  children,
}: FieldProps & { unit: string; min?: number; max?: number; step?: number | 'any' }) {
  const stored = scope.stored(path);
  if (!stored) return null;
  const edit = scope.draft[path];
  const text = edit?.text ?? (typeof stored.value === 'number' ? String(stored.value) : '');
  return (
    <>
      <SettingRow
        label={label}
        info={info ?? stored.description}
        badge={badge}
        note={<Source scope={scope} layer={layer} path={path} label={label} />}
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
            error={scope.errors[path]}
            describedBy={ids.noteId}
            onChange={(next) => {
              const value = parseNumber(next);
              scope.setDraft(path, { text: next, wire: value, complete: value !== null });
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
  children,
}: FieldProps & { choices: readonly Choice[]; look?: 'segmented' | 'radios' }) {
  const stored = scope.stored(path);
  if (!stored) return null;
  const value = choiceText(current(scope, path));
  const set = (next: string) => {
    scope.setDraft(path, { wire: next, complete: true });
  };
  return (
    <>
      <SettingRow
        label={label}
        labelFor="group"
        info={info ?? stored.description}
        badge={badge}
        note={
          <>
            {scope.errors[path] && <span className={styles.error}>{scope.errors[path]}</span>}
            <Source scope={scope} layer={layer} path={path} label={label} />
          </>
        }
      >
        {look === 'segmented' ? (
          <SegmentedControl
            label={label}
            variant="track"
            options={choices}
            value={value}
            onChange={set}
          />
        ) : (
          <RadioGroup label={label} options={choices} value={value} onChange={set} />
        )}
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
}: FieldProps & { look?: 'switch' | 'checkbox'; checkboxLabel?: string }) {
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
        note={<Source scope={scope} layer={layer} path={path} label={label} />}
      >
        {(ids) =>
          look === 'switch' ? (
            <Switch
              label={label}
              hideLabel
              checked={on}
              aria-describedby={ids.noteId}
              onChange={set}
            />
          ) : (
            <Checkbox
              id={checkboxLabel ? undefined : ids.controlId}
              label={checkboxLabel ?? ''}
              checked={on}
              aria-describedby={ids.noteId}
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
