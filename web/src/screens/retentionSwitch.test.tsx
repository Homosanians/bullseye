import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockControlPlane } from '../api/mock';
import { applyThemeChoice } from '../theme';
import { openSpaceSplit } from '../test/spaceSplit';
import { Settings } from './Settings';

/* Leaving the automatic retention, what a camera keeps of its own, and the estimate with a camera's own share. */

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

beforeEach(() => {
  window.location.hash = '#/settings/storage/retention';
});

afterEach(() => {
  applyThemeChoice('system');
});

function renderSettings(box: MockControlPlane) {
  render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <Routed />
    </ApiContext>,
  );
}

const retention = async () =>
  openSpaceSplit(await screen.findByRole('form', { name: 'Retention' }));

test('choosing Fixed days asks first when it would delete older footage, and says about how much', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateSettings({
    values: { 'retention.total_days': 3 },
  });
  renderSettings(box);
  const form = await retention();

  await user.click(
    within(within(form).getByRole('radiogroup', { name: 'Keep footage' })).getByText('By time', {
      exact: true,
    }),
  );

  const dialog = await screen.findByRole('dialog', { name: 'Delete older footage?' });
  expect(dialog).toHaveTextContent(
    /Footage older than 3 days, about [\d.]+ [GT]B, will be deleted at the next pass/,
  );
  // Cancel keeps the automatic retention, and nothing is unsaved.
  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect(
    within(within(form).getByRole('radiogroup', { name: 'Keep footage' })).getByRole('radio', {
      name: 'By space',
    }),
  ).toBeChecked();
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();

  await user.click(
    within(within(form).getByRole('radiogroup', { name: 'Keep footage' })).getByText('By time', {
      exact: true,
    }),
  );
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Delete older footage?' })).getByRole(
      'button',
      { name: 'Use By time' },
    ),
  );
  expect(
    within(within(form).getByRole('radiogroup', { name: 'Keep footage' })).getByRole('radio', {
      name: 'By time',
    }),
  ).toBeChecked();
  expect(screen.getByRole('button', { name: 'Save' })).toBeVisible();
});

test('choosing Fixed days asks nothing when no footage is older than the days', async () => {
  const user = userEvent.setup();
  renderSettings(createMockControlPlane());
  const form = await retention();

  await user.click(
    within(within(form).getByRole('radiogroup', { name: 'Keep footage' })).getByText('By time', {
      exact: true,
    }),
  );

  expect(screen.queryByRole('dialog')).toBeNull();
  expect(
    within(within(form).getByRole('radiogroup', { name: 'Keep footage' })).getByRole('radio', {
      name: 'By time',
    }),
  ).toBeChecked();
});

test('a camera that has its own share keeps it in the estimate the slider gives', async () => {
  const box = createMockControlPlane();
  renderSettings(box);
  // The global timeline is the estimate (look C, Task 7).
  const timeline = (form: HTMLElement) =>
    within(form)
      .getByRole('img', { name: /^Kept footage over time/ })
      .getAttribute('aria-label');
  const first = await retention();
  await waitFor(() => {
    expect(timeline(first)).not.toMatch(/not estimated yet/);
  });
  const before = timeline(first);
  cleanup();

  await createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
    values: { 'retention.high_quality_share': 80 },
  });
  renderSettings(box);
  const again = await retention();

  await waitFor(() => {
    expect(timeline(again)).not.toBe(before);
  });
});

test('the camera panel counts what applies under the strategy, and offers to reset the rest', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  await createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
    values: { 'retention.total_days': 7, 'retention.high_quality_share': 70 },
  });
  window.location.hash = '#/settings/cameras';
  renderSettings(box);
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  const form = openSpaceSplit(await within(panel).findByRole('form', { name: 'Gate settings' }));

  expect(within(panel).getByText(/1 set for this camera/)).toBeInTheDocument();
  expect(within(panel).getByText(/1 by-time override not used now/)).toBeInTheDocument();

  await user.click(within(panel).getByRole('button', { name: 'Reset by-time overrides' }));
  await user.click(within(panel).getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(within(panel).queryByText(/not used now/)).toBeNull();
  });
  expect(within(form).getByRole('slider', { name: 'HQ share' })).toHaveAttribute(
    'aria-valuenow',
    '70',
  );
});
