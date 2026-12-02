import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FlaskConical } from 'lucide-react';
import { expect, test, vi } from 'vitest';
import { Badge } from './Badge';
import { Breadcrumb } from './Breadcrumb';
import { Chip, ChipField } from './Chip';
import { Icon } from './Icon';
import { StatusDot } from './StatusDot';
import { cssClass } from '../test/cssClass';
import badgeStyles from './Badge.module.css';
import dotStyles from './StatusDot.module.css';
import iconStyles from './Icon.module.css';

test('badge: solid by default, with an optional icon', () => {
  render(<Badge icon={FlaskConical}>Labs</Badge>);

  const badge = screen.getByText('Labs');
  expect(badge).toHaveClass(cssClass(badgeStyles, 'badge'));
  expect(badge).not.toHaveClass(cssClass(badgeStyles, 'subtle'));
  expect(badge.querySelector('svg')).toHaveAttribute('aria-hidden', 'true');
});

test('badge: subtle variant', () => {
  render(<Badge variant="subtle">New</Badge>);

  expect(screen.getByText('New')).toHaveClass(cssClass(badgeStyles, 'subtle'));
});

test('chip: shows its label, and no button without a remove handler', () => {
  render(<Chip label="Ada" />);

  expect(screen.getByText('Ada')).toBeInTheDocument();
  expect(screen.queryByRole('button')).not.toBeInTheDocument();
});

test('chip: the remove button is named after the chip and works by click and keyboard', async () => {
  const user = userEvent.setup();
  const onRemove = vi.fn();
  render(
    <ChipField>
      <Chip label="Ada" avatar onRemove={onRemove} />
    </ChipField>,
  );

  await user.click(screen.getByRole('button', { name: 'Remove Ada' }));
  expect(onRemove).toHaveBeenCalledTimes(1);

  await user.keyboard('{Enter}');
  await user.keyboard(' ');
  expect(onRemove).toHaveBeenCalledTimes(3);
});

test.each(['success', 'warning', 'danger'] as const)('status dot: %s tone', (tone) => {
  render(<StatusDot tone={tone} label="State" />);

  expect(screen.getByRole('img', { name: 'State' })).toHaveClass(
    cssClass(dotStyles, 'dot'),
    cssClass(dotStyles, tone),
  );
});

test('status dot: decorative without a label', () => {
  const { container } = render(<StatusDot />);

  expect(container.firstChild).toHaveAttribute('aria-hidden', 'true');
  expect(container.firstChild).toHaveClass(cssClass(dotStyles, 'success'));
  expect(screen.queryByRole('img')).not.toBeInTheDocument();
});

test('breadcrumb: parents are links, the last item is the current page', () => {
  render(
    <Breadcrumb
      items={[
        { label: 'Rules', href: '#/rules' },
        { label: 'Devices', href: '#/d' },
        { label: 'New' },
      ]}
    />,
  );

  const nav = screen.getByRole('navigation', { name: 'Breadcrumb' });
  expect(nav).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Rules' })).toHaveAttribute('href', '#/rules');
  expect(screen.getAllByRole('link')).toHaveLength(2);
  expect(screen.getByText('New')).toHaveAttribute('aria-current', 'page');
  // One separator between each pair of items.
  expect(nav.querySelectorAll('svg')).toHaveLength(2);
});

test('breadcrumb: links are reached with Tab', async () => {
  const user = userEvent.setup();
  render(<Breadcrumb items={[{ label: 'Rules', href: '#/rules' }, { label: 'New' }]} />);

  await user.tab();

  expect(screen.getByRole('link', { name: 'Rules' })).toHaveFocus();
});

test.each(['xs', 'sm', 'md', 'rail'] as const)('icon: %s size is decorative', (size) => {
  const { container } = render(<Icon icon={FlaskConical} size={size} />);

  const svg = container.querySelector('svg');
  expect(svg).toHaveClass(cssClass(iconStyles, 'icon'), cssClass(iconStyles, size));
  expect(svg).toHaveAttribute('aria-hidden', 'true');
});
