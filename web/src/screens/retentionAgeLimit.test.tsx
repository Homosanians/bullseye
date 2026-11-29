import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockControlPlane } from '../api/mock';
import { ageLimitEffect } from './settings/retentionPreview';
import { AGE_LIMIT_CAMERA_INFO, AGE_LIMIT_INFO } from './settings/retentionText';
import { openSpaceSplit } from '../test/spaceSplit';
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

function renderSettings(box: MockControlPlane = createMockControlPlane()) {
  render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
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
  return within(panel).findByRole('form', { name: 'Gate settings' }).then(openSpaceSplit);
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

test('the shown days decide whether the limit cuts: never "about 7 days, capped at 7 days"', () => {
  // formatHistory shows 7.04 as "7 days" and 10.4 as "10 days": the same as the limit, so not cut.
  expect(ageLimitEffect({ high: 2, low: 7.04 }, 7)).toEqual({ days: 7.04, capped: false });
  expect(ageLimitEffect({ high: 3, low: 10.4 }, 10)).toEqual({ days: 10.4, capped: false });
  expect(ageLimitEffect({ high: 2, low: 7.06 }, 7)).toEqual({ days: 7.06, capped: true });
  expect(ageLimitEffect({ high: 3, low: 10.6 }, 10)).toEqual({ days: 10.6, capped: true });
});

test('the camera tip speaks of room for footage, not of what the camera keeps now', () => {
  expect(AGE_LIMIT_CAMERA_INFO).toMatch(/how many days its space has room for/);
  expect(AGE_LIMIT_CAMERA_INFO).not.toMatch(/keeps now/);
});

test('on a camera with its own age limit, the line under it says how many days its space has room for and what the limit cuts it to', async () => {
  const user = userEvent.setup();
  const box = createMockControlPlane();
  // The row is there only while the camera has its own limit (retention grid plan, Task 6).
  await createApiClient({ fetch: box.fetch }).updateCameraSettings('gate', {
    values: { 'retention.max_days': 3650 },
  });
  renderSettings(box);
  const form = await openGate(user);
  // One source (look C, PR 533 review): the room is the low quality row's "fits", in the same format.
  const fitsOf = () => {
    const name =
      within(form)
        .getByRole('button', { name: /^Regular, low quality/ })
        .getAttribute('aria-label') ?? '';
    const numbers = /, ([^,]+)$/.exec(name)?.[1] ?? '';
    return numbers.includes(' / ') ? (numbers.split(' / ').at(-1) ?? '') : numbers;
  };
  await waitFor(() => {
    expect(fitsOf()).toMatch(/^\d+ [hd]$/);
  });
  const low = fitsOf();
  expect(await within(form).findByText(`Room for ${low}, less than the limit`)).toBeVisible();

  const days = within(form).getByRole('spinbutton', { name: 'Age limit in days' });
  await user.clear(days);
  await user.type(days, '1');
  expect(await within(form).findByText(`Room for ${low}, capped at 1 d`)).toBeVisible();

  await user.clear(days);
  await user.type(days, '3650');
  expect(await within(form).findByText(`Room for ${low}, less than the limit`)).toBeVisible();

  // A limit the field refuses is no limit to compare: no line.
  await user.clear(days);
  await user.type(days, '4000');
  expect(within(form).queryByText(/^Room for /)).toBeNull();
  await user.clear(days);
  await user.type(days, '0');
  expect(within(form).queryByText(/^Room for /)).toBeNull();

  await user.click(within(form).getByRole('button', { name: 'More about Age limit' }));
  expect(await screen.findByText(AGE_LIMIT_CAMERA_INFO)).toBeVisible();
});

test('the global page draws no such line: the cameras each keep their own history', async () => {
  const user = userEvent.setup();
  renderSettings();
  const form = openSpaceSplit(await screen.findByRole('form', { name: 'Retention' }));
  await user.click(within(form).getByRole('switch', { name: 'Never keep footage longer than' }));
  expect(within(form).queryByText(/^Room for /)).toBeNull();
});
