import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { ageLimitEffect } from './settings/retentionPreview';
import { AGE_LIMIT_CAMERA_INFO, AGE_LIMIT_INFO } from './settings/retentionText';
import { Settings } from './Settings';

/*
 * The age limit under the automatic retention (retention.max_days): the only age that strategy
 * knows (RetentionPlanner Targets.Of), for high quality, low quality and event footage alike. Its
 * tip says so, and on a camera the line under it says what the limit does to that camera.
 */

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

function renderSettings() {
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane().fetch })}>
      <Routed />
    </ApiContext>,
  );
}

async function openGate(user: ReturnType<typeof userEvent.setup>) {
  window.location.hash = '#/settings/cameras';
  const table = await screen.findByRole('table', { name: 'Cameras' });
  await user.click(await within(table).findByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('tab', { name: 'Settings' }));
  return within(panel).findByRole('form', { name: 'Gate settings' });
}

test('the tip says the limit takes every quality and event footage, frees space for the others, and does nothing below it', () => {
  for (const info of [AGE_LIMIT_INFO, AGE_LIMIT_CAMERA_INFO]) {
    expect(info).toMatch(/high quality, low quality and event footage alike/);
    expect(info).toMatch(/goes to the other cameras/);
    expect(info).toMatch(/keeps less than this/);
    expect(info).not.toMatch(/·|the box/);
  }
  expect(AGE_LIMIT_INFO).toMatch(/privacy/);
  expect(AGE_LIMIT_INFO).toMatch(/less important camera/);
  expect(AGE_LIMIT_CAMERA_INFO).toMatch(/less important camera/);
});

test('the effect is the longest history against the limit, and nothing without an estimate or a limit', () => {
  expect(ageLimitEffect({ high: 4, low: 12 }, 7)).toEqual({ days: 12, capped: true });
  expect(ageLimitEffect({ high: 4, low: 12 }, 30)).toEqual({ days: 12, capped: false });
  // A camera with high quality only: its one stream is its history.
  expect(ageLimitEffect({ high: 9, low: null }, 7)).toEqual({ days: 9, capped: true });
  expect(ageLimitEffect({ high: null, low: null }, 7)).toBeNull();
  expect(ageLimitEffect(null, 7)).toBeNull();
  expect(ageLimitEffect({ high: 4, low: 12 }, null)).toBeNull();
});

test("on a camera, the line under the age limit says how long it keeps now and what the limit cuts it to", async () => {
  const user = userEvent.setup();
  renderSettings();
  const form = await openGate(user);
  const estimate = await within(form).findByText(/^High quality ≈ .*, low quality ≈ /);
  const low = /low quality ≈ (.+)$/.exec(estimate.textContent ?? '')?.[1];
  expect(low).toBeTruthy();
  // Off: no line.
  expect(within(form).queryByText(/ now, /)).toBeNull();

  await user.click(within(form).getByRole('switch', { name: 'Never keep footage longer than' }));
  const days = within(form).getByRole('spinbutton', { name: 'Age limit in days' });
  await user.clear(days);
  await user.type(days, '1');
  expect(await within(form).findByText(`About ${low} now, capped at 1 day`)).toBeVisible();

  await user.clear(days);
  await user.type(days, '3650');
  expect(await within(form).findByText(`About ${low} now, less than the limit`)).toBeVisible();

  await user.click(within(form).getByRole('button', { name: 'More about Age limit' }));
  expect(await screen.findByText(AGE_LIMIT_CAMERA_INFO)).toBeVisible();
});

test('the global page draws no such line: the cameras each keep their own history', async () => {
  const user = userEvent.setup();
  renderSettings();
  const form = await screen.findByRole('form', { name: 'Retention' });
  await user.click(within(form).getByRole('switch', { name: 'Never keep footage longer than' }));
  expect(within(form).queryByText(/ now, (capped at|less than the limit)/)).toBeNull();
});
