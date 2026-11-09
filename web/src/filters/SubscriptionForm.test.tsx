import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import type { FilterSubscription } from '../api/types';
import { timelineChoice } from '../screens/live/livePrefs';
import { SubscriptionForm } from './SubscriptionForm';

const LOCKED: FilterSubscription = {
  id: 's',
  userId: 'vic',
  filterId: 'door',
  channels: ['push'],
  level: 'normal',
  breakSeconds: null,
  quietHours: null,
  setBy: 'admin',
  setByUserId: 'you',
  policy: 'mandatory',
  pausedUntil: null,
  mayLeave: false,
  followsLevel: false,
  nudge: 0,
  urgency: 'normal',
};

test('a subscription that may not be left offers no Stop notifying me, and says why', () => {
  render(
    <SubscriptionForm
      value={LOCKED}
      onSave={() => Promise.resolve()}
      onLeave={() => Promise.resolve()}
    />,
  );
  expect(screen.queryByRole('button', { name: 'Stop notifying me' })).toBeNull();
  expect(
    screen.getByText('An administrator set this subscription and it may not be left.'),
  ).toBeInTheDocument();
});

test('a timeline set to a filter that is gone marks Detections', () => {
  const lists = { has: (id: string) => id === 'door' };
  expect(timelineChoice('filter:door', lists, true)).toBe('filter:door');
  expect(timelineChoice('filter:gone', lists, true)).toBe('detections');
  // Until the filters are read, the choice stands.
  expect(timelineChoice('filter:gone', lists, false)).toBe('filter:gone');
  expect(timelineChoice('off', lists, true)).toBe('off');
});
