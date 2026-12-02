import { render } from '@testing-library/react';
import { expect, test } from 'vitest';
import { CellStack } from './CellStack';
import { cssClass } from '../test/cssClass';
import styles from './CellStack.module.css';

test('the value and its detail are two lines, the detail smaller and muted, read out as one phrase', () => {
  const { container } = render(<CellStack value="43.6 GB" detail="≈ 3.1 days" />);

  const lines = [...container.querySelectorAll('[data-cell-line]')];
  expect(lines.map((line) => line.textContent)).toEqual(['43.6 GB', '≈ 3.1 days']);
  expect(lines[0]).toHaveClass(cssClass(styles, 'cellStackValue'));
  expect(lines[1]).toHaveClass(cssClass(styles, 'cellStackDetail'));
  expect(container.textContent).toBe('43.6 GB, ≈ 3.1 days');
});

test('a whole value is a name that wraps instead of being cut', () => {
  const { container } = render(
    <CellStack value="siglip2-b16-224-image" detail="Version 1" whole />,
  );
  const [value, detail] = [...container.querySelectorAll('[data-cell-line]')];
  expect(value).toHaveClass(cssClass(styles, 'cellStackWhole'));
  expect(detail).not.toHaveClass(cssClass(styles, 'cellStackWhole'));
});

test('with no detail it is the value alone', () => {
  const { container } = render(<CellStack value="10.0 GB" />);

  expect(container.querySelectorAll('[data-cell-line]')).toHaveLength(1);
  expect(container.textContent).toBe('10.0 GB');
});
