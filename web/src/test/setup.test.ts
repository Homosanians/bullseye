import { expect, test } from 'vitest';
import styles from '../components/Button.module.css';

// Guards the other tests: with CSS modules left unprocessed every `styles.x` is
// undefined, and `toHaveClass(undefined)` passes without checking anything.
test('CSS modules resolve to class names in tests', () => {
  expect(styles.primary).toBe('primary');
  expect(styles.button).toBe('button');
});
