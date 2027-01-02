import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, expect, test } from 'vitest';
import { Avatar, initials } from './Avatar';
import { UserMenu } from '../screens/UserMenu';

afterEach(cleanup);

test('initials are the first letters of the first two words', () => {
  expect(initials('Ann Lee')).toBe('AL');
  expect(initials('  polina ')).toBe('P');
  expect(initials('élodie marie claire')).toBe('ÉM');
});

test('an avatar shows the initials at its size', () => {
  const { container } = render(<Avatar name="Ann Lee" size="sm" />);
  const avatar = container.querySelector('[data-avatar]');
  expect(avatar).toHaveTextContent('AL');
  expect(avatar).toHaveAttribute('data-size', 'sm');
});

test("the top bar's account button shows the user's initials, as the Users table does", () => {
  render(
    <UserMenu
      userName="homosanians"
      onSignOut={() => undefined}
      ownPassword={{
        late: null,
        forget: () => undefined,
        formOpened: () => () => undefined,
        send: () => () => undefined,
      }}
    />,
  );
  const button = screen.getByRole('button', { name: 'Signed in as homosanians' });
  expect(button.querySelector('[data-avatar]')).toHaveTextContent('H');
});
