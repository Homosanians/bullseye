import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { Card } from './Card';
import { Collapsible } from './Collapsible';
import { TitleCount } from './TitleCount';

test('the title, then the count in its own muted element: never in brackets', () => {
  render(
    <h2>
      <TitleCount title="Cameras" count={10} />
    </h2>,
  );

  const heading = screen.getByRole('heading', { name: 'Cameras 10' });
  expect(heading).not.toHaveTextContent('(');
  const count = screen.getByText('10');
  expect(count).toHaveClass('count');
  expect(screen.getByText('Cameras')).not.toHaveClass('count');
});

test('a count that goes on is "50+", after the title, and a big one has its thousands marked', () => {
  const { rerender } = render(<TitleCount title="Results" count="50+" />);
  expect(screen.getByText('50+')).toHaveClass('count');

  rerender(<TitleCount title="Results" count={1000} />);
  expect(screen.getByText('1,000')).toHaveClass('count');
});

test('a part of the whole is "3 of 10" in the count', () => {
  render(<TitleCount title="Cameras" count={3} of={10} />);
  expect(screen.getByText('3 of 10')).toHaveClass('count');
});

test('no count yet: the title alone', () => {
  const { container } = render(<TitleCount title="Health" />);
  expect(container).toHaveTextContent(/^Health$/);
  expect(container.querySelector('.count')).toBeNull();
});

test('a zero is said, unless the caller asks it not to be: then the title alone', () => {
  const { container, rerender } = render(<TitleCount title="Cameras" count={0} />);
  expect(container).toHaveTextContent(/^Cameras 0$/);

  rerender(<TitleCount title="Health" count={0} hideZero />);
  expect(container).toHaveTextContent(/^Health$/);
  expect(container.querySelector('.count')).toBeNull();

  rerender(<TitleCount title="Health" count={2} hideZero />);
  expect(container).toHaveTextContent(/^Health 2$/);
});

test('a card with nothing to count and hideZero is named by its title alone', () => {
  render(
    <Card title="Health" count={0} hideZero>
      rows
    </Card>,
  );
  expect(screen.getByRole('region', { name: 'Health' })).toBeInTheDocument();
});

test('a card and a collapsible say their count with the part, in their heading', () => {
  render(
    <>
      <Card title="Health" count={3}>
        rows
      </Card>
      <Collapsible title="Advanced" count={8}>
        rows
      </Collapsible>
    </>,
  );

  expect(screen.getByRole('region', { name: 'Health 3' })).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'Health 3' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Advanced 8' })).toBeInTheDocument();
  expect(screen.getByText('3')).toHaveClass('count');
  expect(screen.getByText('8')).toHaveClass('count');
});
