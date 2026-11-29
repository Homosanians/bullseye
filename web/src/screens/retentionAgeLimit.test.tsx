import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane, type MockControlPlane } from '../api/mock';
import { ageLimitEffect } from './settings/retentionNumbers';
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

test('the effect is the room against the limit, and nothing without a room or a limit', () => {
  expect(ageLimitEffect(12, 7)).toEqual({ days: 12, capped: true, same: false });
  expect(ageLimitEffect(12, 30)).toEqual({ days: 12, capped: false, same: false });
  expect(ageLimitEffect(null, 7)).toBeNull();
  expect(ageLimitEffect(12, null)).toBeNull();
});

test('the one format decides whether the limit cuts: never "Room for 7 d, capped at 7 d"', () => {
  // "7 d" and "10 d" as the one format rounds them: the same as the limit, so not cut.
  expect(ageLimitEffect(7.4, 7)).toEqual({ days: 7.4, capped: false, same: true });
  expect(ageLimitEffect(10.4, 10)).toEqual({ days: 10.4, capped: false, same: true });
  expect(ageLimitEffect(7.6, 7)).toEqual({ days: 7.6, capped: true, same: false });
  expect(ageLimitEffect(10.6, 10)).toEqual({ days: 10.6, capped: true, same: false });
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
        .getByRole('button', { name: /^Continuous, low quality/ })
        .getAttribute('aria-label') ?? '';
    const numbers = /, ([^,]+)$/.exec(name)?.[1] ?? '';
    return numbers.includes(' of ') ? (numbers.split(' of ').at(-1) ?? '') : numbers;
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
