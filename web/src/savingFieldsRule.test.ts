import { Linter } from 'eslint';
import { expect, test } from 'vitest';
import { savingFieldsRule } from '../scripts/savingFieldsRule.js';

/* The lint rule that finds a field whose typing may be lost while its form saves. */

const linter = new Linter();
const found = (code: string) =>
  linter.verify(code, {
    languageOptions: { parserOptions: { ecmaFeatures: { jsx: true } } },
    plugins: { bullseye: { rules: { 'saving-fields': savingFieldsRule } } },
    rules: { 'bullseye/saving-fields': 'error' },
  } as Linter.Config).length;

test('a field beside a button that waits for an answer is found', () => {
  expect(
    found('function Form() { return <form><TextInput /><Button busy={busy} /></form>; }'),
  ).toBe(1);
  // One report a form, however many fields it has.
  expect(
    found('function Form() { return <><Select /><RightsField /><Button waiting={on} /></>; }'),
  ).toBe(1);
  expect(
    found('function Form() { return <><TextInput /><Button disabled={busy || off} /></>; }'),
  ).toBe(1);
});

test('a field in SavingFields is right', () => {
  expect(
    found(
      'function Form() { return <><SavingFields busy={busy}><div><TextInput /></div></SavingFields><Button busy={busy} /></>; }',
    ),
  ).toBe(0);
});

test('a form that keeps what was changed since is right', () => {
  expect(
    found(
      'function Card() { const end = () => set((now) => changedSince(now, sent, stored)); return <><TextInput /><Button busy={busy} /></>; }',
    ),
  ).toBe(0);
});

test('a field with no such button, one that is only shown and a search are no form', () => {
  expect(found('function Row() { return <><TextInput /><Button disabled={empty} /></>; }')).toBe(0);
  expect(
    found('function Link() { return <><TextInput readOnly /><Button busy={busy} /></>; }'),
  ).toBe(0);
  expect(found('function List() { return <><SearchField /><Button busy={busy} /></>; }')).toBe(0);
});
