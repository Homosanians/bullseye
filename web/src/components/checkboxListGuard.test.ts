import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import ts from 'typescript';
import { expect, test } from 'vitest';

/*
 * One checkbox list: a list of ticks is a
 * `CheckboxTree`, never `<Checkbox>`es drawn by a screen's own `.map(...)`. A screen that needs a
 * count, a trailing choice or a group asks the tree for it (`count`, `trailing`, `below`).
 */

const SRC = resolve(import.meta.dirname, '..');

/**
 * Where a `<Checkbox>` in a `.map(...)` is still allowed: by file (relative to `src/`), how many
 * such maps it may hold (never more), and why. Not a place to add to: a new list is a CheckboxTree.
 */
const ALLOWED_CHECKBOX_MAPS: Readonly<Record<string, { maps: number; why: string }>> = {
  'components/CheckboxTree.tsx': { maps: 1, why: 'the shared tree draws its rows' },
  'designSystem/DesignSystemPage.tsx': {
    maps: 1,
    why: 'the DS page\'s "Don\'t": the old hand-made Devices list, drawn to show what not to build',
  },
  // A select box per row of something that is not a list of ticks: a table's or a card's own pick.
  'screens/AdoptModal.tsx': { maps: 1, why: 'a found camera\'s "Select" box in its result row' },
  'screens/AdoptMany.tsx': { maps: 1, why: "a camera's trust box beside its certificate" },
  // Hand-made lists not yet moved onto CheckboxTree. Each is a follow-up;
  // the count only goes down.
  'filters/FilterFields.tsx': { maps: 1, why: "TODO: a rule's object, source and kind lists" },
  'filters/FilterEditor.tsx': { maps: 1, why: "TODO: a fact condition's zone picker" },
  'filters/NotifyMe.tsx': { maps: 1, why: 'TODO: the notify channels (the delivery work owns it)' },
  'filters/SubscriptionForm.tsx': {
    maps: 1,
    why: 'TODO: the subscription channels (the delivery work owns it)',
  },
  'screens/settings/fields.tsx': {
    maps: 1,
    why: 'TODO: ChecklistSetting (the settings work owns it)',
  },
  'screens/timeline/EventMarks.tsx': { maps: 1, why: "TODO: the timeline marks' kind list" },
};

/** The lines (1-based) of every `<Checkbox>` inside a `.map(...)` callback of a TSX source. */
export function checkboxMapsIn(source: string): number[] {
  const file = ts.createSourceFile(
    'x.tsx',
    source,
    ts.ScriptTarget.Latest,
    true,
    ts.ScriptKind.TSX,
  );
  const lines: number[] = [];
  const visit = (node: ts.Node) => {
    if (
      (ts.isJsxSelfClosingElement(node) || ts.isJsxOpeningElement(node)) &&
      node.tagName.getText(file) === 'Checkbox'
    ) {
      for (let up = node.parent as ts.Node | undefined; up !== undefined; up = up.parent) {
        if (
          ts.isCallExpression(up) &&
          ts.isPropertyAccessExpression(up.expression) &&
          up.expression.name.text === 'map'
        ) {
          lines.push(file.getLineAndCharacterOfPosition(node.getStart(file)).line + 1);
          break;
        }
      }
    }
    ts.forEachChild(node, visit);
  };
  visit(file);
  return lines;
}

function sources(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return sources(path);
    return path.endsWith('.tsx') && !path.includes('.test.') ? [path] : [];
  });
}

test('the guard finds a hand-made checkbox list (the old Devices filter group)', () => {
  const old = `
    export function FilterGroup({ options, onToggle }) {
      return (
        <ul>
          {options.map((option) => (
            <li key={option.value}>
              <Checkbox label={option.label} checked={option.checked} onChange={() => onToggle(option.value)} />
            </li>
          ))}
        </ul>
      );
    }`;
  expect(checkboxMapsIn(old)).toEqual([7]);
  // One checkbox in a form is not a list.
  expect(
    checkboxMapsIn('const a = <Checkbox label="Remember me" checked onChange={f} />;'),
  ).toEqual([]);
});

test('no screen draws a list of checkboxes by hand: a list of ticks is a CheckboxTree', () => {
  const found = sources(SRC)
    .map((path) => ({
      file: relative(SRC, path).replaceAll('\\', '/'),
      lines: checkboxMapsIn(readFileSync(path, 'utf8')),
    }))
    .filter(({ file, lines }) => lines.length > (ALLOWED_CHECKBOX_MAPS[file]?.maps ?? 0))
    .map(({ file, lines }) => `${file}:${lines.join(',')}`);
  expect(found, 'use CheckboxTree (count, trailing, below) instead').toEqual([]);
});
