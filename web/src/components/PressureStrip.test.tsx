import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { PressureStrip } from './PressureStrip';
import { cssClass } from '../test/cssClass';
import styles from './PressureStrip.module.css';

test('the strip names the current wait', () => {
  render(<PressureStrip label="CPU pressure" values={[2, 12, 40, 34]} now={34} />);

  expect(screen.getByText('CPU pressure')).toBeInTheDocument();
  expect(screen.getByText('34% waiting')).toBeInTheDocument();
});

test('a missing reading reads Not measured yet', () => {
  render(<PressureStrip label="Memory pressure" values={[null, null]} now={null} />);

  expect(screen.getByText('Not measured yet')).toBeInTheDocument();
  expect(screen.queryByText(/waiting/)).not.toBeInTheDocument();
});

test('a cell is coloured by how long work waited, and a gap is not measured', () => {
  const { container } = render(
    <PressureStrip label="I/O pressure" values={[0, 7.4, 8, 25, 25.6, null]} now={1} />,
  );

  const cells = [...container.querySelectorAll(`.${cssClass(styles, 'cell')}`)].map(
    (cell) => cell.className,
  );
  expect(cells).toHaveLength(6);
  expect(cells[0]).toContain(cssClass(styles, 'low'));
  expect(cells[1]).toContain(cssClass(styles, 'low'));
  expect(cells[2]).toContain(cssClass(styles, 'some'));
  expect(cells[3]).toContain(cssClass(styles, 'some'));
  expect(cells[4]).toContain(cssClass(styles, 'high'));
  expect(cells[5]).toContain(cssClass(styles, 'missing'));
});

test('a cell and the words agree on the rounded share: 7.6 is 8% waiting, a warning', () => {
  const { container } = render(
    <PressureStrip label="CPU pressure" values={[7.4, 7.6]} now={7.6} />,
  );
  expect(screen.getByText('8% waiting')).toBeInTheDocument();
  const cells = [...container.querySelectorAll(`.${cssClass(styles, 'cell')}`)].map(
    (cell) => cell.className,
  );
  expect(cells).toEqual([
    `${cssClass(styles, 'cell')} ${cssClass(styles, 'low')}`,
    `${cssClass(styles, 'cell')} ${cssClass(styles, 'some')}`,
  ]);
});
