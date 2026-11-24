import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, expect, test } from 'vitest';
import type { SettingData, SettingValue } from '../../api/types';
import { NumberSetting } from './fields';
import type { SettingsScope } from './useSettingsScope';

afterEach(cleanup);

/** A scope holding one global setting, set at the global layer, whose default is `inherited`. */
function scopeOf(stored: SettingValue, inherited: SettingData): SettingsScope {
  return {
    settings: null,
    stored: (path: string) => (path === stored.path ? stored : undefined),
    draft: {},
    setDraft: () => undefined,
    discard: () => undefined,
    errors: {},
    errorEntries: [],
    notice: null,
    focusNotice: false,
    pending: false,
    savedCount: 0,
    changed: () => [],
    complete: () => true,
    save: () => undefined,
    reset: () => undefined,
    inherited: () => inherited,
    followsInherited: () => false,
    requestFocus: () => undefined,
  } as unknown as SettingsScope;
}

test('a scaled value is shown rounded, in the field and in its reset caption', () => {
  const stored: SettingValue = {
    path: 'faces.match_threshold',
    value: 0.29,
    source: 'global',
    unit: 'score',
    description: '',
  };
  render(
    <NumberSetting
      scope={scopeOf(stored, 0.28)}
      layer="global"
      path={stored.path}
      label="Match threshold"
      unit="%"
      scale={0.01}
    />,
  );

  // 0.29 / 0.01 and 0.28 / 0.01 are 28.999999999999996 and 28.000000000000004 in floating point.
  expect(screen.getByRole('spinbutton', { name: 'Match threshold' })).toHaveValue(29);
  expect(
    screen.getByRole('button', { name: 'Reset Match threshold to default: 28 %' }),
  ).toBeTruthy();
  expect(screen.queryByText(/0000000/)).toBeNull();
});

test('an unscaled float is shown as stored', () => {
  const stored: SettingValue = {
    path: 'detection.weak_floor',
    value: 0.15,
    source: 'global',
    unit: 'score',
    description: '',
  };
  render(
    <NumberSetting
      scope={scopeOf(stored, 0.2)}
      layer="global"
      path={stored.path}
      label="Weak floor"
      unit=""
      step="any"
    />,
  );

  expect(screen.getByRole('spinbutton', { name: 'Weak floor' })).toHaveValue(0.15);
});
