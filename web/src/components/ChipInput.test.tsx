import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { ChipInput } from './ChipInput';

test('a refused chip field says why under it, as a text field does: marked and described', () => {
  render(
    <ChipInput label="Plates" values={[]} onChange={() => undefined} error="Enter a plate." />,
  );
  const input = screen.getByRole('textbox', { name: 'Plates' });
  expect(input).toHaveAttribute('aria-invalid', 'true');
  expect(input).toHaveAccessibleDescription('Enter a plate.');
});

test('without an error the field says nothing under it', () => {
  render(<ChipInput label="Plates" values={['KT3030']} onChange={() => undefined} />);
  const input = screen.getByRole('textbox', { name: 'Plates' });
  expect(input).not.toHaveAttribute('aria-invalid');
  expect(input).not.toHaveAttribute('aria-describedby');
});
