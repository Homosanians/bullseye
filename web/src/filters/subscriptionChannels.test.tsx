import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { FilterSubscription, FilterSubscriptionDraft } from '../api/types';
import { SubscriptionForm, subscriptionWords } from './SubscriptionForm';

/*
 * A subscription's channels (urgency plus visible exceptions): as in Settings
 * for its level by default, said with the channels, or custom for this filter, said too. A
 * critical override keeps its last channel.
 */

const MINE: FilterSubscription = {
  id: 's',
  userId: 'you',
  filterId: 'door',
  channels: ['email'],
  level: 'normal',
  breakSeconds: null,
  quietHours: null,
  setBy: 'self',
  setByUserId: null,
  policy: 'may_leave',
  pausedUntil: null,
  mayLeave: true,
  followsLevel: false,
  nudge: 0,
  urgency: 'normal',
};

function show(
  value: FilterSubscription | null,
  onSave = vi.fn<(draft: FilterSubscriptionDraft) => Promise<void>>(() => Promise.resolve()),
) {
  const api = createApiClient({ fetch: createMockControlPlane(Date.now()).fetch });
  render(
    <ApiContext value={api}>
      <SubscriptionForm value={value} onSave={onSave} />
    </ApiContext>,
  );
  return onSave;
}

test('a new subscription follows the level and says by which channels', async () => {
  const onSave = show(null);

  expect(await screen.findByText('As in Settings (Push, E-mail)')).toBeVisible();
  expect(screen.getByRole('switch', { name: 'Custom for this filter' })).toHaveAttribute(
    'aria-checked',
    'false',
  );
  await userEvent.setup().click(screen.getByRole('button', { name: 'Notify me' }));
  await waitFor(() => {
    expect(onSave).toHaveBeenCalled();
  });
  const draft = onSave.mock.calls[0]?.[0];
  expect(draft?.channels).toBeNull();
});

test('an override is shown as custom with its ticks, and in its words', () => {
  show(MINE);

  expect(screen.getByRole('switch', { name: 'Custom for this filter' })).toHaveAttribute(
    'aria-checked',
    'true',
  );
  expect(screen.getByRole('checkbox', { name: 'E-mail' })).toBeChecked();
  expect(screen.getByRole('checkbox', { name: 'Push' })).not.toBeChecked();
  expect(subscriptionWords(MINE)).toBe('Normal, custom: E-mail');
  expect(subscriptionWords({ ...MINE, followsLevel: true })).toBe('Normal');
});

test('a critical override keeps its last channel: that tick cannot be cleared and says why', async () => {
  show({ ...MINE, level: 'critical', urgency: 'critical' });

  const email = screen.getByRole('checkbox', { name: 'E-mail' });
  expect(email).toBeDisabled();
  expect(email.closest('[title]')).toHaveAttribute(
    'title',
    'Critical notices keep at least one channel.',
  );
  await userEvent.setup().click(screen.getByRole('checkbox', { name: 'Push' }));
  expect(email).toBeEnabled();
});
