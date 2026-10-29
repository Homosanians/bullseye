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
import { FetchBytesContext, LiveSocketContext, PictureFrameContext } from '../video/context';
import { FRAME_HEIGHT, FRAME_WIDTH, type GrayFrame } from '../video/imageShift';
import { noiseFrame, texturedScene, viewOf } from '../test/scene';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { RecordingsUnavailable } from '../video/recordedPlayer';
import { Live } from './Live';
import {
  AUTO_SCALE,
  CalibrationTimingContext,
  type CalibrationTiming,
} from './ptz/usePtzCalibration';
import { calibrateHref, liveHref } from './liveAddress';

/*
 * The click-to-move calibration in the one-camera view, opened by the camera's PTZ settings (`?calibrate=ptz`): the guide beside
 * the picture, each turn measured from the picture or, when that fails, by two clicks on one thing, a click of the picture that goes to
 * the calibration only, and `end` whatever way it stops. The mocked Yard's widest picture spans 41% of its pan range and 27% of its
 * tilt range. jsdom's videos have no frame to read, so unless a test passes frames of its own each turn is measured by hand.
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

/**
 * The waits of the measurement from the picture in these tests: a read every 5 ms, a bound of 200 ms, so that no test waits in real
 * time on the picture (the frames are synthetic and answer at once).
 */
const QUICK: CalibrationTiming = { everyMs: 5, limitMs: 200 };

/** The textured scene the synthetic camera looks at, made once for the file. */
const SCENE = texturedScene(11);

/** Opens Yard's large view with the calibration asked for, and spies on the client first. */
async function renderCalibration(
  frames?: (spies: ReturnType<typeof spyOn>) => () => GrayFrame | null,
  timing: CalibrationTiming = QUICK,
) {
  window.location.hash = calibrateHref('yard');
  const box = createMockControlPlane();
  const client = createApiClient({ fetch: twoCameras(box.fetch) });
  const spies = spyOn(client);
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const read = frames?.(spies);
  render(
    <CalibrationTimingContext value={timing}>
      <PictureFrameContext value={read ? () => read() : () => null}>
        <ApiContext value={client}>
          <LiveSocketContext value={fakeSockets().create}>
            <FetchBytesContext
              value={() => Promise.reject(new RecordingsUnavailable('The demo has no recordings.'))}
            >
              <LiveRoute />
            </FetchBytesContext>
          </LiveSocketContext>
        </ApiContext>
      </PictureFrameContext>
    </CalibrationTimingContext>,
  );
  const guide = await screen.findByRole('complementary', { name: 'Calibrate click to move' }, LATE);
  await within(guide).findByText(READY, {}, LATE);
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

const READY = 'Bullseye turns the camera and measures the turn from the picture.';
const MARK = 'Click something easy to recognise.';
const AGAIN = 'Click the same thing again.';

/** A click of the 800 × 450 picture at a point of it (0 to 1). */
function clickAt(region: HTMLElement, at: { x: number; y: number }) {
  fireEvent.click(region, { clientX: at.x * 800, clientY: at.y * 450 });
}

/** Where a thing marked at `mark` is after a turn that moved the old middle to `landing`. */
const moved = (mark: { x: number; y: number }, landing: { x: number; y: number }) => ({
  x: mark.x + landing.x - 0.5,
  y: mark.y + landing.y - 0.5,
});

/**
 * Turns the camera for one axis by hand, the picture having no frame to read: "Turn the camera", a click on something (at
 * `mark`), "Turn the camera" again; then the guide asks for the same thing again.
 */
async function turnByHand(guide: HTMLElement, region: HTMLElement, mark = { x: 0.5, y: 0.5 }) {
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK);
  clickAt(region, mark);
  await waitFor(() => {
    expect(within(guide).getByRole('button', { name: 'Turn the camera' })).toBeEnabled();
  });
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(AGAIN);
}

/** The axis and the point of the n-th point sent. */
function sentPoint(spies: ReturnType<typeof spyOn>, n: number) {
  const call = spies.point.mock.calls[n];
  if (!call) throw new Error('no such point was sent');
  return { axis: call[1], point: call[2] };
}

/**
 * The live picture of a camera looking at a textured scene, for the measurement from the picture: the view at the start, or,
 * while a step has turned the camera (the last calibration call is a step), the view after that turn. `turned` gives the frame
 * after a turn on an axis (`views` holds the frames of a true turn); by default the scene seen from where the mocked box turned the
 * camera for the automatic measurement. `resting` gives the frame while the camera is not turned (`read` counts the reads).
 */
function cameraFrames(
  turned?: (
    axis: 'pan' | 'tilt',
    start: GrayFrame,
    views: Record<'pan' | 'tilt', GrayFrame>,
  ) => GrayFrame | null,
  resting?: (read: number, start: GrayFrame) => GrayFrame | null,
): (spies: ReturnType<typeof spyOn>) => () => GrayFrame | null {
  const start = viewOf(SCENE, 300, 200, { noise: 0.01, seed: 1 });
  const pan = calibrationLanding('pan', BUILT_IN_SHARES.pan, AUTO_SCALE);
  const tilt = calibrationLanding('tilt', BUILT_IN_SHARES.tilt, AUTO_SCALE);
  // What was at the middle moved by (landing − 0.5) of the picture: the camera looks the other way by as much.
  const views = {
    pan: viewOf(SCENE, 300 - (pan.x - 0.5) * FRAME_WIDTH, 200, { noise: 0.01, seed: 2 }),
    tilt: viewOf(SCENE, 300, 200 - (tilt.y - 0.5) * FRAME_HEIGHT, { noise: 0.01, seed: 3 }),
  };
  return (spies) => {
    let reads = 0;
    return () => {
      reads += 1;
      const calls = spies.order();
      if (calls.at(-1) !== 'step') return resting ? resting(reads, start) : start;
      const axis = spies.step.mock.lastCall?.[1] ?? 'pan';
      return turned ? turned(axis, start, views) : views[axis];
    };
  };
}

test('each turn is measured from the picture, and the old middle’s new place is sent', async () => {
  const { spies, guide } = await renderCalibration(cameraFrames());
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('2 of 2: up and down', {}, LATE);
  expect(await within(guide).findByText('Measured from the picture.')).toBeInTheDocument();
  const pan = calibrationLanding('pan', BUILT_IN_SHARES.pan, AUTO_SCALE);
  const { axis: panAxis, point: panPoint } = sentPoint(spies, 0);
  expect(panAxis).toBe('pan');
  // The camera turned right: what was at the middle is now left of it.
  expect(panPoint.x).toBeLessThan(0.5);
  expect(Math.abs(panPoint.x - pan.x)).toBeLessThan(0.005);
  expect(Math.abs(panPoint.y - 0.5)).toBeLessThan(0.005);

  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(
    'The picture spans 41% of the pan range and 27% of the tilt range.',
    {},
    LATE,
  );
  const tilt = calibrationLanding('tilt', BUILT_IN_SHARES.tilt, AUTO_SCALE);
  const { axis: tiltAxis, point: tiltPoint } = sentPoint(spies, 1);
  expect(tiltAxis).toBe('tilt');
  expect(Math.abs(tiltPoint.y - tilt.y)).toBeLessThan(0.005);
  expect(Math.abs(tiltPoint.x - 0.5)).toBeLessThan(0.005);
  // Nothing was asked of the person, and no mark was put on the picture.
  expect(screen.queryByTestId('ptz-calibration-mark')).toBeNull();
  fireEvent.click(within(guide).getByRole('button', { name: 'Done' }));
  await waitFor(() => {
    expect(spies.end).toHaveBeenCalledTimes(1);
  });
  expect(spies.order()).toEqual(['start', 'step', 'point', 'step', 'point', 'end']);
  expect(spies.center).not.toHaveBeenCalled();
});

test('a turn the picture can’t measure goes back to the start and is measured by hand on any point', async () => {
  // After the turn the picture shows something unrelated: nothing matches.
  const { spies, guide, region } = await renderCalibration(cameraFrames(() => noiseFrame(5)));
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK, {}, LATE);
  expect(
    await within(guide).findByText(
      'Couldn’t measure it from the picture: the two pictures don’t match clearly enough.',
    ),
  ).toBeInTheDocument();
  // The camera went back to the start (end, then start again) before the person's first click; nothing was measured.
  expect(spies.order()).toEqual(['start', 'step', 'end', 'start']);
  expect(spies.point).not.toHaveBeenCalled();

  const mark = { x: 0.62, y: 0.41 };
  clickAt(region, mark);
  expect(await screen.findByTestId('ptz-calibration-mark')).toBeInTheDocument();
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(AGAIN);
  const pan = calibrationLanding('pan', BUILT_IN_SHARES.pan);
  clickAt(region, moved(mark, pan));
  await within(guide).findByText('2 of 2: up and down');
  const { point } = sentPoint(spies, 0);
  // The middle moved as the marked thing did.
  expect(point.x).toBeCloseTo(pan.x, 6);
  expect(point.y).toBeCloseTo(0.5, 6);
  expect(spies.order()).toEqual(['start', 'step', 'end', 'start', 'step', 'point']);
  expect(spies.center).not.toHaveBeenCalled();
});

test('a picture that can’t be read sends no turn: the person measures by hand from the start', async () => {
  const { spies, guide, region } = await renderCalibration(() => () => null);
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK);
  expect(
    await within(guide).findByText(
      'Couldn’t measure it from the picture: the picture can’t be read.',
    ),
  ).toBeInTheDocument();
  expect(spies.step).not.toHaveBeenCalled();
  expect(within(guide).getByRole('button', { name: 'Turn the camera' })).toBeDisabled();

  clickAt(region, { x: 0.3, y: 0.7 });
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(AGAIN);
  clickAt(region, moved({ x: 0.3, y: 0.7 }, calibrationLanding('pan', BUILT_IN_SHARES.pan)));
  await within(guide).findByText('2 of 2: up and down');
  expect(spies.order()).toEqual(['start', 'step', 'point']);
});

test('Cancel while the turn is measured ends the calibration and sends no point', async () => {
  // The picture never catches up with the turn, and the wait has no bound to run out within the test.
  const { spies, guide } = await renderCalibration(
    cameraFrames((_, start) => start),
    {
      everyMs: 5,
      limitMs: 60_000,
    },
  );
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('Measuring the turn from the picture…');
  // Once the camera has turned (the picture before it held still at once).
  await waitFor(() => {
    expect(spies.step).toHaveBeenCalledTimes(1);
  }, LATE);
  fireEvent.click(within(guide).getByRole('button', { name: 'Cancel' }));
  await waitFor(() => {
    expect(spies.end).toHaveBeenCalledTimes(1);
  });
  // Long enough for the measurement to have looked at the picture again, many times.
  await new Promise((resolve) => setTimeout(resolve, 200));
  expect(spies.order()).toEqual(['start', 'step', 'end']);
  expect(screen.queryByRole('complementary', { name: 'Calibrate click to move' })).toBeNull();
});

test('the calibration starts from the address, measures pan then tilt by hand, and Done ends it', async () => {
  const { spies, guide, region } = await renderCalibration();
  // Started once; the address no longer asks, so a reload would not start it again.
  expect(spies.start).toHaveBeenCalledTimes(1);
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live/yard');
  });
  // No mark until the person clicks something.
  expect(screen.queryByTestId('ptz-calibration-mark')).toBeNull();

  // Before the camera turns, a click of the picture does nothing at all.
  clickAt(region, { x: 0.3, y: 0.5 });
  fireEvent.doubleClick(region, { clientX: 240, clientY: 225 });
  expect(screen.queryByTestId('ptz-calibration-mark')).toBeNull();

  await turnByHand(guide, region);
  expect(screen.getByTestId('ptz-calibration-mark')).toBeInTheDocument();
  expect(spies.step).toHaveBeenLastCalledWith('yard', 'pan', undefined);
  clickAt(region, calibrationLanding('pan', BUILT_IN_SHARES.pan));

  await within(guide).findByText('2 of 2: up and down');
  await turnByHand(guide, region);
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
  expect(screen.queryByTestId('ptz-calibration-mark')).toBeNull();
});

test('a click on the wrong side shows which Invert setting to turn on, and "I can’t find it" turns half as far', async () => {
  const { spies, guide, region } = await renderCalibration();
  await turnByHand(guide, region);

  clickAt(region, { x: 0.7, y: 0.5 });
  expect(await within(guide).findByText(/Turn on Invert left and right/)).toBeInTheDocument();
  expect(spies.center).not.toHaveBeenCalled();

  fireEvent.click(within(guide).getByRole('button', { name: 'I can’t find it' }));
  await waitFor(() => {
    expect(spies.step).toHaveBeenLastCalledWith('yard', 'pan', 0.5);
  });
  // The thing stays marked: the person looks for it again.
  expect(within(guide).getByText(AGAIN)).toBeInTheDocument();
  expect(screen.getByTestId('ptz-calibration-mark')).toBeInTheDocument();
});

test('an inverted answer to a measurement from the picture is no verdict: the person measures by hand', async () => {
  // The picture moved the way an inverted pan moves it (or as a shift past half the picture folds round): the middle went right.
  const { spies, guide, region } = await renderCalibration(
    cameraFrames(() => viewOf(SCENE, 300 - 30, 200, { noise: 0.01, seed: 2 })),
  );
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK, {}, LATE);
  expect(sentPoint(spies, 0).point.x).toBeGreaterThan(0.5);
  expect(
    await within(guide).findByText(
      'Couldn’t measure it from the picture: Bullseye couldn’t use what it measured.',
    ),
  ).toBeInTheDocument();
  expect(within(guide).queryByText(/Turn on Invert/)).toBeNull();
  expect(spies.order()).toEqual(['start', 'step', 'point', 'end', 'start']);

  // By hand, the box's answer to the person's clicks is shown as it is.
  clickAt(region, { x: 0.5, y: 0.5 });
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(AGAIN);
  clickAt(region, { x: 0.7, y: 0.5 });
  expect(await within(guide).findByText(/Turn on Invert left and right/)).toBeInTheDocument();
});

test('the picture before the turn is taken once it holds still', async () => {
  // The first reads still show the camera coming back from somewhere else: a frame taken then would measure a wrong turn.
  let readsBeforeStep = 0;
  const { spies, guide } = await renderCalibration((spied) => {
    const read = cameraFrames(undefined, (count, start) =>
      count <= 4 ? viewOf(SCENE, 300 + (count % 2 === 0 ? 20 : 40), 200, { noise: 0.01 }) : start,
    )(spied);
    return () => {
      if (spied.step.mock.calls.length === 0) readsBeforeStep += 1;
      return read();
    };
  });
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('2 of 2: up and down', {}, LATE);
  // Four moving frames, then three still ones (two still pairs) before the turn.
  expect(readsBeforeStep).toBeGreaterThanOrEqual(7);
  const pan = calibrationLanding('pan', BUILT_IN_SHARES.pan, AUTO_SCALE);
  expect(Math.abs(sentPoint(spies, 0).point.x - pan.x)).toBeLessThan(0.005);
});

test('a picture that never catches up with the turn is measured by hand', async () => {
  // After the turn the picture still shows the start, for longer than the wait's bound.
  const { spies, guide } = await renderCalibration(cameraFrames((_, start) => start));
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK, {}, LATE);
  expect(
    await within(guide).findByText(
      'Couldn’t measure it from the picture: the picture didn’t hold still.',
    ),
  ).toBeInTheDocument();
  expect(spies.order()).toEqual(['start', 'step', 'end', 'start']);
});

test('tilt falls back to the hand after pan was measured from the picture, and the result has both', async () => {
  const { spies, guide, region } = await renderCalibration(
    cameraFrames((axis, _, views) => (axis === 'pan' ? views.pan : noiseFrame(9))),
  );
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('2 of 2: up and down', {}, LATE);
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK, {}, LATE);
  expect(within(guide).getByText('2 of 2: up and down')).toBeInTheDocument();
  clickAt(region, { x: 0.4, y: 0.3 });
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(AGAIN);
  clickAt(region, moved({ x: 0.4, y: 0.3 }, calibrationLanding('tilt', BUILT_IN_SHARES.tilt)));
  await within(guide).findByText(
    'The picture spans 41% of the pan range and 27% of the tilt range.',
  );
  expect(spies.order()).toEqual([
    'start',
    'step',
    'point',
    'step',
    'end',
    'start',
    'step',
    'point',
  ]);
});

/** Holds the next start of the calibration until the returned function is called; it then answers as the box would. */
function holdNextStart(spies: ReturnType<typeof spyOn>) {
  let release: () => void = () => undefined;
  spies.start.mockImplementationOnce(
    () =>
      new Promise((resolve) => {
        release = () => {
          resolve({ panShare: 0.25, tiltShare: 0.15, panCalibrated: false, tiltCalibrated: false });
        };
      }),
  );
  return () => {
    release();
  };
}

test('Cancel between going back and starting again sends nothing more, and a late start is ended', async () => {
  const { spies, guide } = await renderCalibration(cameraFrames(() => noiseFrame(5)));
  const release = holdNextStart(spies);
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await waitFor(() => {
    expect(spies.start).toHaveBeenCalledTimes(2);
  }, LATE);
  expect(within(guide).getByText('Turning the camera back…')).toBeInTheDocument();
  fireEvent.click(within(guide).getByRole('button', { name: 'Cancel' }));
  // No session is held meanwhile: Cancel sends no end of its own.
  expect(spies.order()).toEqual(['start', 'step', 'end', 'start']);
  release();
  await waitFor(() => {
    expect(spies.order()).toEqual(['start', 'step', 'end', 'start', 'end']);
  });
  expect(spies.point).not.toHaveBeenCalled();
  expect(screen.queryByRole('complementary', { name: 'Calibrate click to move' })).toBeNull();
  expect(screen.queryByTestId('ptz-calibration-mark')).toBeNull();
});

test('leaving the view between going back and starting again ends the late start', async () => {
  const { spies, guide } = await renderCalibration(cameraFrames(() => noiseFrame(5)));
  const release = holdNextStart(spies);
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await waitFor(() => {
    expect(spies.start).toHaveBeenCalledTimes(2);
  }, LATE);
  cleanup();
  expect(spies.order()).toEqual(['start', 'step', 'end', 'start']);
  release();
  await waitFor(() => {
    expect(spies.order()).toEqual(['start', 'step', 'end', 'start', 'end']);
  });
  expect(spies.point).not.toHaveBeenCalled();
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
  await turnByHand(second.guide, second.region);
  cleanup();
  expect(second.spies.end).toHaveBeenCalledTimes(1);
  expect(second.spies.end).toHaveBeenCalledWith('yard');
  // A Stop would cut the box's lease: leaving sends only the end.
  expect(second.spies.stop).not.toHaveBeenCalled();
});

test('someone taking the camera ends the flow; a lease that ran out offers to start again', async () => {
  const first = await renderCalibration();
  await turnByHand(first.guide, first.region);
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
  await turnByHand(second.guide, second.region);
  // The box let the session go (its lease ran out).
  await second.client.endPtzCalibration('yard');
  clickAt(second.region, calibrationLanding('pan', BUILT_IN_SHARES.pan));
  fireEvent.click(await within(second.guide).findByRole('button', { name: 'Start again' }));
  await within(second.guide).findByText(READY);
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
  await turnByHand(first.guide, first.region);
  clickAt(first.region, calibrationLanding('pan', BUILT_IN_SHARES.pan));
  await within(first.guide).findByText('2 of 2: up and down');
  await turnByHand(first.guide, first.region);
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
  const { spies, guide, region } = await renderCalibration();
  await turnByHand(guide, region);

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
  const { spies, guide, region } = await renderCalibration();
  await turnByHand(guide, region);

  window.location.hash = liveHref('gate');
  await waitFor(() => {
    expect(spies.end).toHaveBeenCalledTimes(1);
  }, LATE);
  window.location.hash = liveHref('yard');
  await screen.findByRole('group', { name: /^Picture of Yard/ }, LATE);
  expect(screen.queryByRole('complementary', { name: 'Calibrate click to move' })).toBeNull();
  expect(screen.queryByTestId('ptz-calibration-mark')).toBeNull();
  expect(spies.start).toHaveBeenCalledTimes(1);
});

test('a step still moving the camera says so and keeps the step, without offering to start again', async () => {
  const { spies, guide, region } = await renderCalibration();
  await turnByHand(guide, region);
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
  expect(within(guide).getByText(AGAIN)).toBeInTheDocument();
  expect(within(guide).queryByRole('button', { name: 'Start again' })).toBeNull();

  // The next click is measured as usual.
  clickAt(region, calibrationLanding('pan', BUILT_IN_SHARES.pan));
  await within(guide).findByText('2 of 2: up and down');
});
