import { fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import { installFakeMicrophone } from './fakeMicrophone';
import { TALK_SETTINGS, TalkSettingsButton } from './TalkSettingsButton';
import { KEPT_HERE } from './TalkSettingsPanel';
import { resetTalkSettingsForTests } from './talkSettings';

afterEach(() => {
  window.localStorage.clear();
  resetTalkSettingsForTests();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

test('the button beside "Hold to talk" opens the talk settings, and Escape closes them', () => {
  installFakeMicrophone();
  render(<TalkSettingsButton />);
  const button = screen.getByRole('button', { name: TALK_SETTINGS });
  expect(button).toHaveAttribute('aria-expanded', 'false');

  fireEvent.click(button);

  const dialog = screen.getByRole('dialog', { hidden: true });
  expect(dialog).toHaveAttribute('aria-label', TALK_SETTINGS);
  expect(dialog).toHaveTextContent(KEPT_HERE);
  expect(button).toHaveAttribute('aria-expanded', 'true');

  fireEvent.keyDown(document.activeElement ?? dialog, { key: 'Escape' });
  expect(screen.queryByRole('dialog', { hidden: true })).toBeNull();
});

test('Escape with the microphone list open closes the list only; the next one closes the panel', () => {
  installFakeMicrophone();
  render(<TalkSettingsButton />);
  fireEvent.click(screen.getByRole('button', { name: TALK_SETTINGS }));
  // Inside a popover jsdom never places, so read by role only (hidden).
  const [list] = screen.getAllByRole('combobox', { hidden: true });
  if (!list) throw new Error('no microphone list');
  fireEvent.click(list);
  expect(list).toHaveAttribute('aria-expanded', 'true');

  fireEvent.keyDown(list, { key: 'Escape' });

  expect(list).toHaveAttribute('aria-expanded', 'false');
  expect(screen.getByRole('dialog', { hidden: true })).toBeInTheDocument();

  fireEvent.keyDown(list, { key: 'Escape' });
  expect(screen.queryByRole('dialog', { hidden: true })).toBeNull();
});
