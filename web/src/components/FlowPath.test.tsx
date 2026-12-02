import { render, screen, within } from '@testing-library/react';
import { expect, test } from 'vitest';
import { FlowPath, type FlowStage } from './FlowPath';
import { cssClass } from '../test/cssClass';
import styles from './FlowPath.module.css';

const stages: readonly FlowStage[] = [
  { label: 'Camera', value: '25 fps', detail: '8.1 Mb/s sent', rate: 25, state: 'ok' },
  { label: 'Received', value: '25 fps', detail: 'none lost', rate: 25, state: 'ok' },
  {
    label: 'Decoded',
    value: '20 fps',
    detail: 'hardware',
    rate: 20,
    state: 'warning',
    lost: { rate: 5, label: '5 fps lost while busy' },
  },
  { label: 'Analysed', value: '20 fps', detail: 'of 25 asked', rate: 20, state: 'none' },
];

test('FlowPath draws a branch only where frames are lost, labelled', () => {
  const { container } = render(<FlowPath title="Dune" stages={stages} max={25} />);

  expect(container.querySelectorAll(`path.${cssClass(styles, 'branch')}`)).toHaveLength(1);
  const items = screen.getAllByRole('listitem');
  expect(items).toHaveLength(4);
  expect(within(items[2] as HTMLElement).getByText('5 fps lost while busy')).toBeInTheDocument();
  expect(screen.getAllByText(/lost while busy/)).toHaveLength(1);
});

test('FlowPath text has no arrow or middle dot characters', () => {
  const { container } = render(<FlowPath title="Dune" stages={stages} max={25} />);

  expect(container.textContent).not.toMatch(/[→·]/);
});

test('FlowPath is a named list of stages, and its picture is hidden from assistive technology', () => {
  const { container } = render(<FlowPath title="Dune" stages={stages} max={25} />);

  expect(screen.getByRole('list', { name: 'Dune' })).toBeInTheDocument();
  expect(container.querySelector('svg')).toHaveAttribute('aria-hidden', 'true');
});

test('a stage says its state in words, not by colour alone', () => {
  const failing: FlowStage[] = [
    { label: 'Camera', value: '25 fps', detail: 'sent', rate: 25, state: 'ok' },
    { label: 'Recorded', value: '0 fps', detail: 'disk full', rate: 0, state: 'problem' },
    { label: 'Analysed', value: 'Off', detail: 'not asked', rate: 0, state: 'none' },
  ];
  render(<FlowPath title="Gantry" stages={failing} max={25} />);

  const [camera, recorded, analysed] = screen.getAllByRole('listitem');
  expect(within(recorded as HTMLElement).getByText('problem')).toHaveClass('sr-only');
  expect(within(camera as HTMLElement).getByText('ok')).toHaveClass('sr-only');
  expect(analysed?.querySelector('.sr-only')).toBeNull();
});

test('FlowPath draws a hairline, never NaN, when nothing can be scaled', () => {
  const empty: FlowStage[] = stages.map((stage) => ({ ...stage, rate: Number.NaN }));
  const { container } = render(<FlowPath title="Dune" stages={empty} max={0} />);

  const shapes = [...container.querySelectorAll('path')].map((p) => p.getAttribute('d') ?? '');
  expect(shapes.length).toBeGreaterThan(0);
  expect(shapes.join(' ')).not.toMatch(/NaN|Infinity/);
  // Frames are still lost there: the branch stays, at its least height.
  expect(container.querySelectorAll(`path.${cssClass(styles, 'branch')}`)).toHaveLength(1);
  expect(container.querySelector(`path.${cssClass(styles, 'hairline')}`)).not.toBeNull();
});
