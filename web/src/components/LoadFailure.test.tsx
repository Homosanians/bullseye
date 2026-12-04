import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test } from 'vitest';
import { ApiError } from '../api/client';
import { PROBLEM_LOGS_OFF } from '../api/types';
import { LoadFailure } from './LoadFailure';

const REASON = 'It has schema version 31 and this release knows 30: a newer release wrote it.';

// Review of PR 571: faces, events and smart search each load through LoadFailure, and a refused event log is one clear message there.
test('an event log that is off is one clear message, its reason in the (i), not the screen own error', async () => {
  const user = userEvent.setup();
  render(
    <LoadFailure
      error={
        new ApiError({
          type: PROBLEM_LOGS_OFF,
          title: 'The event log is unavailable',
          status: 503,
          detail: REASON,
        })
      }
      onRetry={() => undefined}
    >
      <p>The people could not be loaded</p>
    </LoadFailure>,
  );

  expect(screen.getByText('Event log unavailable')).toBeInTheDocument();
  expect(screen.queryByText('The people could not be loaded')).not.toBeInTheDocument();
  await user.hover(screen.getByRole('button', { name: 'More about Event log unavailable' }));
  expect(screen.getByRole('tooltip', { hidden: true })).toHaveTextContent(REASON);
});

test('where data is shown beside it (quiet), the event log being off adds nothing', () => {
  render(
    <LoadFailure
      quiet
      error={
        new ApiError({
          type: PROBLEM_LOGS_OFF,
          title: 'The event log is unavailable',
          status: 503,
          detail: REASON,
        })
      }
      onRetry={() => undefined}
    >
      <p>Could not load more</p>
    </LoadFailure>,
  );

  expect(screen.queryByText('Event log unavailable')).not.toBeInTheDocument();
  expect(screen.queryByText('Could not load more')).not.toBeInTheDocument();
});
