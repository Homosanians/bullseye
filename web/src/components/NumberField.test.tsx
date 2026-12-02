import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { NumberField } from './NumberField';

/*
 * On touch the controls grow to 44 px and a number field hides its steppers (the number is typed
 * on the numeric keyboard): it gives their room back, so it is no wider than with a mouse for
 * what it shows. jsdom applies no media query, so the rule is read from the style sheet.
 */

const css = (file: string) => readFileSync(resolve(import.meta.dirname, file), 'utf8');

/** The body of `selector`'s rule inside `@media (pointer: coarse)`, or '' without one. */
function coarseRule(sheet: string, selector: string): string {
  const media = /@media \(pointer: coarse\) \{([\s\S]*?)\n\}/g;
  for (const block of sheet.matchAll(media)) {
    const rule = new RegExp(`\\${selector} \\{([^}]*)\\}`).exec(block[1] ?? '');
    if (rule) return rule[1] ?? '';
  }
  return '';
}

test('a number field shows its steppers with a mouse', () => {
  render(<NumberField label="Frames a second" unit="fps" value="5" onChange={() => undefined} />);
  expect(screen.getByRole('button', { name: 'Increase Frames a second' })).toBeInTheDocument();
});

test('on touch a number field hides its steppers and gives their room back', () => {
  const sheet = css('NumberField.module.css');
  expect(coarseRule(sheet, '.steppers')).toContain('display: none');
  expect(coarseRule(sheet, '.number')).toMatch(
    /width: calc\(var\(--number-field-width, 160px\) - var\(--space-6\) - var\(--border-width\)\)/,
  );
});

test('a screen does not size a number field for touch itself: NumberField does it everywhere', () => {
  expect(coarseRule(css('../screens/settings/settings.module.css'), '.settingCell')).toBe('');
});
