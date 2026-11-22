import { render, screen, within } from '@testing-library/react';
import { expect, test } from 'vitest';
import { ErrorBlock } from './ErrorBlock';

test('one hint is a sentence under the title, never a one-item list', () => {
  render(<ErrorBlock title="Recording cannot start yet" hints={['Main stream: no picture.']} />);
  const alert = screen.getByRole('alert');
  expect(within(alert).queryByRole('list')).toBeNull();
  expect(within(alert).getByTestId('error-block-body')).toHaveTextContent(
    'Main stream: no picture.',
  );
});

test('two or more hints are steps, a list', () => {
  render(<ErrorBlock title="Failed" hints={['First step.', 'Second step.']} />);
  expect(within(screen.getByRole('alert')).getAllByRole('listitem')).toHaveLength(2);
});

test('a title alone has no body', () => {
  render(<ErrorBlock title="Something went wrong in the app" />);
  expect(screen.queryByTestId('error-block-body')).toBeNull();
});
