import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { TurnedNote } from './TurnedNote';

test('a result seen while the PTZ camera was turned carries the note on a muted line of its own', () => {
  render(<TurnedNote turned className="muted" />);

  const note = screen.getByText('Camera was turned; the zone was not checked');
  expect(note).toHaveClass('muted');
  expect(note.textContent).not.toContain('·');
});

test('a result seen at home draws no note', () => {
  const { container } = render(<TurnedNote turned={false} className="muted" />);

  expect(container).toBeEmptyDOMElement();
});
