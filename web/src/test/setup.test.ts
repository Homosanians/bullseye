import { expect, test } from 'vitest';
import buttonStyles from '../components/Button.module.css';
import collapsibleStyles from '../components/Collapsible.module.css';
import topBarStyles from '../components/TopBar.module.css';

// Guards the other tests: with CSS modules left unprocessed every `styles.x` is
// undefined, and `toHaveClass(undefined)` passes without checking anything.
test('CSS modules resolve to class names in tests', () => {
  expect(buttonStyles.primary).toMatch(/primary/);
  expect(buttonStyles.button).toMatch(/button/);
});

// Scoped per file, as in a build: two modules' same short name are two classes, so one module's
// rules never land on another's element in jsdom (Collapsible's `.end` once made the top bar's
// View options unclickable there only). A test asserts with `styles.x`, never the bare word.
test('CSS module class names are scoped to their file, as in a build', () => {
  expect(buttonStyles.primary).not.toBe('primary');
  expect(collapsibleStyles.end).not.toBe(topBarStyles.end);
});
