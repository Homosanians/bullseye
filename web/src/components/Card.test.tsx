import { render, screen, within } from '@testing-library/react';
import { Bell } from 'lucide-react';
import { expect, test } from 'vitest';
import { Card } from './Card';

test('with a title it is a region named by its header', () => {
  render(
    <Card title="Trigger" icon={Bell} action={<a href="#all">Select all</a>}>
      <p>Content</p>
    </Card>,
  );

  const card = screen.getByRole('region', { name: 'Trigger' });
  expect(card).toHaveClass('card');
  expect(screen.getByRole('heading', { name: 'Trigger', level: 2 })).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Select all' })).toBeInTheDocument();
  expect(card).toHaveTextContent('Content');
  expect(card.querySelector('svg')).toHaveAttribute('aria-hidden', 'true');
});

test('without a title it is a plain container', () => {
  const { container } = render(<Card>Content</Card>);

  expect(screen.queryByRole('heading')).not.toBeInTheDocument();
  expect(container.firstChild).toHaveClass('card');
  expect(container.firstChild).not.toHaveAttribute('aria-labelledby');
});

test('renders the focused and the tight state', () => {
  const { container, rerender } = render(<Card focused>Content</Card>);
  expect(container.firstChild).toHaveClass('focused');
  expect(container.firstChild).not.toHaveClass('tight');

  rerender(<Card tight>Content</Card>);
  expect(container.firstChild).toHaveClass('tight');
  expect(container.firstChild).not.toHaveClass('focused');
});

test('a card header can link its title to the card page and carry a status mark', () => {
  render(
    <Card
      title="Recent detections"
      href="#/timeline"
      status={<span role="img" aria-label="Warning" />}
      action={<button type="button">Dismiss</button>}
    >
      Body
    </Card>,
  );
  const region = screen.getByRole('region', { name: 'Recent detections' });
  expect(within(region).getByRole('link', { name: 'Recent detections' })).toHaveAttribute(
    'href',
    '#/timeline',
  );
  expect(within(region).getByRole('img', { name: 'Warning' })).toBeInTheDocument();
  expect(within(region).getByRole('button', { name: 'Dismiss' })).toBeInTheDocument();
});
