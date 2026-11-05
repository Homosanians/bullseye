import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { MenuButton } from './MenuButton';

const OPTIONS = [
  { value: 'why', label: 'Why is this here?' },
  { value: 'mute', label: 'Mute this rule for 1 h' },
];

test('a click opens the menu of commands and a pick closes it and says which', async () => {
  const onChoose = vi.fn();
  render(<MenuButton label="More" menuLabel="Alert" options={OPTIONS} onChoose={onChoose} />);
  const button = screen.getByRole('button', { name: 'More' });
  expect(button).toHaveAttribute('aria-haspopup', 'menu');
  await userEvent.click(button);
  expect(button).toHaveAttribute('aria-expanded', 'true');
  const menu = screen.getByRole('menu', { name: 'Alert' });
  // Plain commands: none of them checked.
  expect(screen.getAllByRole('menuitem').map((item) => item.textContent)).toEqual([
    'Why is this here?',
    'Mute this rule for 1 h',
  ]);
  expect(menu).toHaveAttribute('data-side', 'below');
  await userEvent.click(screen.getByRole('menuitem', { name: 'Mute this rule for 1 h' }));
  expect(onChoose).toHaveBeenCalledWith('mute');
  expect(screen.queryByRole('menu')).toBeNull();
});

test('a press outside closes the menu and escape gives the focus back to the button', async () => {
  render(
    <>
      <MenuButton label="More" menuLabel="Alert" options={OPTIONS} onChoose={vi.fn()} />
      <p>Outside</p>
    </>,
  );
  const button = screen.getByRole('button', { name: 'More' });
  await userEvent.click(button);
  await userEvent.click(screen.getByText('Outside'));
  expect(screen.queryByRole('menu')).toBeNull();
  // From the keyboard the menu takes the focus; Escape shuts it and the button has it again.
  button.focus();
  await userEvent.keyboard('{Enter}');
  expect(screen.getByRole('menuitem', { name: 'Why is this here?' })).toHaveFocus();
  await userEvent.keyboard('{Escape}');
  expect(screen.queryByRole('menu')).toBeNull();
  expect(button).toHaveFocus();
});
