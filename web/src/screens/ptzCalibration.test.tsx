import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { ApiError, createApiClient, type ApiClient } from '../api/client';
import { PROBLEM_PTZ_CALIBRATION_NOT_STARTED } from '../api/types';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { BUILT_IN_SHARES, calibrationLanding } from '../api/mockPtz';
import { twoCameras } from '../test/twoCameras';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { RecordingsUnavailable } from '../video/recordedPlayer';
import { Live } from './Live';
import { calibrateHref, liveHref } from './liveAddress';

/*
 * The click-to-move calibration in the one-camera view, opened by the camera's PTZ settings (`?calibrate=ptz`): the guide beside
 * the picture, the cross in its middle, a click of the picture that goes to the calibration only, and `end` whatever way it stops.
 * The mocked Yard's widest picture spans 41% of its pan range and 27% of its tilt range.
 */

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function LiveRoute() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Live path={parseRoute(hash).path} />;
}

beforeEach(() => {
  vi.stubGlobal('requestAnimationFrame', (run: FrameRequestCallback) => {
    run(0);
    return 0;
  });
  window.localStorage.clear();
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
  window.location.hash = '';
});

vi.setConfig({ testTimeout: 15_000 });
const LATE = { timeout: 5000 };

/** Opens Yard's large view with the calibration asked for, and spies on the client first. */
async function renderCalibration() {
  window.location.hash = calibrateHref('yard');
  const box = createMockControlPlane();
  const client = createApiClient({ fetch: twoCameras(box.fetch) });
  const spies = spyOn(client);
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  render(
    <ApiContext value={client}>
      <LiveSocketContext value={fakeSockets().create}>
        <FetchBytesContext
          value={() => Promise.reject(new RecordingsUnavailable('The demo has no recordings.'))}
        >
          <LiveRoute />
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  const guide = await screen.findByRole('complementary', { name: 'Calibrate click to move' }, LATE);
  await within(guide).findByText(/Note what is under the cross/, {}, LATE);
  const region = screen.getByRole('group', { name: /^Picture of Yard/ });
  region.getBoundingClientRect = () => new DOMRect(0, 0, 800, 450);
  return { box, client, spies, guide, region };
}

function spyOn(client: ApiClient) {
  const spies = {
    start: vi.spyOn(client, 'startPtzCalibration'),
    step: vi.spyOn(client, 'stepPtzCalibration'),
    point: vi.spyOn(client, 'pointPtzCalibration'),
    end: vi.spyOn(client, 'endPtzCalibration'),
    center: vi.spyOn(client, 'centerPtz'),
    stop: vi.spyOn(client, 'stopPtz'),
    caps: vi.spyOn(client, 'getPtzCapabilities'),
  };
  /** The calibration calls in the order they were made. */
  const order = () =>
    (['start', 'step', 'point', 'end'] as const)
      .flatMap((name) => spies[name].mock.invocationCallOrder.map((at) => ({ name, at })))
      .sort((a, b) => a.at - b.at)
      .map((call) => call.name);
  return { ...spies, order };
}

/** A click of the 800 × 450 picture at a point of it (0 to 1). */
function clickAt(region: HTMLElement, at: { x: number; y: number }) {
  fireEvent.click(region, { clientX: at.x * 800, clientY: at.y * 450 });
}

test('the calibration starts from the address, measures pan then tilt from two clicks, and Done ends it', async () => {
  const { spies, guide, region } = await renderCalibration();
  // Started once; the address no longer asks, so a reload would not start it again.
  expect(spies.start).toHaveBeenCalledTimes(1);
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live/yard');
  });
  expect(screen.getByTestId('ptz-calibration-cross')).toBeInTheDocument();

  // Before the camera turns, a click of the picture does nothing at all.
  clickAt(region, { x: 0.3, y: 0.5 });
  fireEvent.doubleClick(region, { clientX: 240, clientY: 225 });

  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('Click where that thing is now.');
  expect(spies.step).toHaveBeenLastCalledWith('yard', 'pan', undefined);
  clickAt(region, calibrationLanding('pan', BUILT_IN_SHARES.pan));

  await within(guide).findByText('2 of 2: up and down');
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('Click where that thing is now.');
  clickAt(region, calibrationLanding('tilt', BUILT_IN_SHARES.tilt));

  await within(guide).findByText(
    'The picture spans 41% of the pan range and 27% of the tilt range.',
  );
  const capsReads = spies.caps.mock.calls.length;
  fireEvent.click(within(guide).getByRole('button', { name: 'Done' }));

  await waitFor(() => {
    expect(spies.end).toHaveBeenCalledTimes(1);
  });
  expect(spies.order()).toEqual(['start', 'step', 'point', 'step', 'point', 'end']);
  // No click of the picture moved the camera, and the capabilities are read again.
  expect(spies.center).not.toHaveBeenCalled();
  await waitFor(() => {
    expect(spies.caps.mock.calls.length).toBeGreaterThan(capsReads);
  });
  expect(screen.queryByRole('complementary', { name: 'Calibrate click to move' })).toBeNull();
  expect(screen.queryByTestId('ptz-calibration-cross')).toBeNull();
});

test('a click on the wrong side shows which Invert setting to turn on, and "I can’t find it" turns half as far', async () => {
  const { spies, guide, region } = await renderCalibration();
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('Click where that thing is now.');

  clickAt(region, { x: 0.7, y: 0.5 });
  expect(await within(guide).findByText(/Turn on Invert left and right/)).toBeInTheDocument();
  expect(spies.center).not.toHaveBeenCalled();

  fireEvent.click(within(guide).getByRole('button', { name: 'I can’t find it' }));
  await waitFor(() => {
    expect(spies.step).toHaveBeenLastCalledWith('yard', 'pan', 0.5);
  });
});

test('Cancel ends the calibration, and so does leaving the view half-way', async () => {
  const first = await renderCalibration();
  fireEvent.click(within(first.guide).getByRole('button', { name: 'Cancel' }));
  await waitFor(() => {
    expect(first.spies.end).toHaveBeenCalledTimes(1);
  });
  expect(screen.queryByRole('complementary', { name: 'Calibrate click to move' })).toBeNull();
  cleanup();

  const second = await renderCalibration();
  fireEvent.click(within(second.guide).getByRole('button', { name: 'Turn the camera' }));
  await within(second.guide).findByText('Click where that thing is now.');
  cleanup();
  expect(second.spies.end).toHaveBeenCalledTimes(1);
  expect(second.spies.end).toHaveBeenCalledWith('yard');
  // A Stop would cut the box's lease: leaving sends only the end.
  expect(second.spies.stop).not.toHaveBeenCalled();
});

test('someone taking the camera ends the flow; a lease that ran out offers to start again', async () => {
  const first = await renderCalibration();
  fireEvent.click(within(first.guide).getByRole('button', { name: 'Turn the camera' }));
  await within(first.guide).findByText('Click where that thing is now.');
  first.box.holdPtz('yard', 'person', 30);
  clickAt(first.region, calibrationLanding('pan', BUILT_IN_SHARES.pan));
  await within(first.guide).findByText('The calibration could not go on.');
  expect(within(first.guide).getByRole('button', { name: 'Close' })).toBeInTheDocument();
  expect(within(first.guide).queryByRole('button', { name: 'Start again' })).toBeNull();
  fireEvent.click(within(first.guide).getByRole('button', { name: 'Close' }));
  // The session is gone with the camera: nothing is left to end.
  expect(first.spies.end).not.toHaveBeenCalled();
  cleanup();

  const second = await renderCalibration();
  fireEvent.click(within(second.guide).getByRole('button', { name: 'Turn the camera' }));
  await within(second.guide).findByText('Click where that thing is now.');
  // The box let the session go (its lease ran out).
  await second.client.endPtzCalibration('yard');
  clickAt(second.region, calibrationLanding('pan', BUILT_IN_SHARES.pan));
  fireEvent.click(await within(second.guide).findByRole('button', { name: 'Start again' }));
  await within(second.guide).findByText(/Note what is under the cross/);
  expect(second.spies.start).toHaveBeenCalledTimes(2);
});

/** Shows the PTZ controls and taps the pad's left arrow with the keyboard: a Stop must follow. */
async function padSendsStop(stop: { mock: { calls: unknown[] } }) {
  const user = userEvent.setup();
  const button = await screen.findByRole('button', { name: 'PTZ' }, LATE);
  if (button.getAttribute('aria-pressed') !== 'true') await user.click(button);
  const pad = await screen.findByRole('application', { name: 'PTZ pad' });
  const before = stop.mock.calls.length;
  act(() => {
    pad.focus();
  });
  await user.keyboard('{ArrowLeft>}');
  await user.keyboard('{/ArrowLeft}');
  await waitFor(() => {
    expect(stop.mock.calls.length).toBeGreaterThan(before);
  }, LATE);
}

test('after Done, and after Cancel, the pad’s Stops are sent again', async () => {
  const first = await renderCalibration();
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live/yard');
  });
  fireEvent.click(within(first.guide).getByRole('button', { name: 'Turn the camera' }));
  await within(first.guide).findByText('Click where that thing is now.');
  clickAt(first.region, calibrationLanding('pan', BUILT_IN_SHARES.pan));
  fireEvent.click(await within(first.guide).findByRole('button', { name: 'Turn the camera' }));
  await within(first.guide).findByText('Click where that thing is now.');
  clickAt(first.region, calibrationLanding('tilt', BUILT_IN_SHARES.tilt));
  fireEvent.click(await within(first.guide).findByRole('button', { name: 'Done' }));
  await padSendsStop(first.spies.stop);
  cleanup();

  const second = await renderCalibration();
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live/yard');
  });
  fireEvent.click(within(second.guide).getByRole('button', { name: 'Cancel' }));
  await padSendsStop(second.spies.stop);
});

test('Playback mid-way ends the calibration and lets the pad stop the camera again back in live', async () => {
  const { spies, guide } = await renderCalibration();
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('Click where that thing is now.');

  window.location.hash = liveHref('yard', Date.now() - 120_000);
  await waitFor(() => {
    expect(spies.end).toHaveBeenCalledTimes(1);
  }, LATE);
  expect(screen.queryByRole('complementary', { name: 'Calibrate click to move' })).toBeNull();

  window.location.hash = liveHref('yard');
  await waitFor(() => {
    expect(document.querySelector('[data-mode="live"]')).not.toBeNull();
  }, LATE);
  expect(screen.queryByRole('complementary', { name: 'Calibrate click to move' })).toBeNull();
  await padSendsStop(spies.stop);
  expect(spies.start).toHaveBeenCalledTimes(1);
});

test('another camera and back shows no guide of the last calibration', async () => {
  const { spies, guide } = await renderCalibration();
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('Click where that thing is now.');

  window.location.hash = liveHref('gate');
  await waitFor(() => {
    expect(spies.end).toHaveBeenCalledTimes(1);
  }, LATE);
  window.location.hash = liveHref('yard');
  await screen.findByRole('group', { name: /^Picture of Yard/ }, LATE);
  expect(screen.queryByRole('complementary', { name: 'Calibrate click to move' })).toBeNull();
  expect(screen.queryByTestId('ptz-calibration-cross')).toBeNull();
  expect(spies.start).toHaveBeenCalledTimes(1);
});

test('a step still moving the camera says so and keeps the step, without offering to start again', async () => {
  const { spies, guide, region } = await renderCalibration();
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('Click where that thing is now.');
  spies.point.mockRejectedValueOnce(
    new ApiError({
      type: PROBLEM_PTZ_CALIBRATION_NOT_STARTED,
      title: 'The camera is still moving',
      status: 409,
      detail: 'A step is still moving the camera. Click when it has stopped.',
      moving: true,
    }),
  );
  clickAt(region, { x: 0.3, y: 0.5 });
  expect(await within(guide).findByText(/Click when it has stopped/)).toBeInTheDocument();
  expect(within(guide).getByText('Click where that thing is now.')).toBeInTheDocument();
  expect(within(guide).queryByRole('button', { name: 'Start again' })).toBeNull();

  // The next click is measured as usual.
  clickAt(region, calibrationLanding('pan', BUILT_IN_SHARES.pan));
  await within(guide).findByText('2 of 2: up and down');
});
