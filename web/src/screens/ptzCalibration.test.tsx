import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { ApiError, createApiClient, type ApiClient } from '../api/client';
import {
  PROBLEM_PTZ_CALIBRATION_NOT_STARTED,
  PROBLEM_PTZ_CALIBRATION_NO_ROOM,
  PROBLEM_PTZ_CALIBRATION_INVERTED,
} from '../api/types';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { BUILT_IN_SHARES, calibrationLanding } from '../api/mockPtz';
import { twoCameras } from '../test/twoCameras';
import { FetchBytesContext, LiveSocketContext, PictureFrameContext } from '../video/context';
import { FRAME_HEIGHT, FRAME_WIDTH, MIN_PEAK_SCORE, type GrayFrame } from '../video/imageShift';
import { noiseFrame, texturedScene, viewOf } from '../test/scene';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { RecordingsUnavailable } from '../video/recordedPlayer';
import { Live } from './Live';
import {
  AUTO_SCALE,
  FINE_SCALE,
  CalibrationMethodsContext,
  CalibrationTimingContext,
  directionOf,
  priorOf,
  wayOf,
  wayToward,
  type CalibrationTiming,
} from './ptz/usePtzCalibration';
import { calibrateHref, liveHref } from './liveAddress';

/*
 * The click-to-move calibration in the one-camera view, opened by the camera's PTZ settings (`?calibrate=ptz`) on a choice of
 * method (Automatic, or By hand with the fine measurement offered), with Calibrate again on the result: the guide beside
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

const LATE = { timeout: 5000 };

/**
 * The waits of the measurement from the picture in these tests: a read every 5 ms, a bound of 200 ms, so that no test waits in real
 * time on the picture (the frames are synthetic and answer at once).
 */
const QUICK: CalibrationTiming = { everyMs: 5, limitMs: 200 };

/** The textured scene the synthetic camera looks at, made once for the file. */
const SCENE = texturedScene(11);

/** The picture of Yard, with a size for its clicks. */
function pictureRegion() {
  const region = screen.getByRole('group', { name: /^Picture of Yard/ });
  region.getBoundingClientRect = () => new DOMRect(0, 0, 800, 450);
  return region;
}

/** Opens Yard's large view with the calibration asked for, spies on the client first, and picks `method` on the choice (none when null). */
async function renderCalibration(
  frames?: (spies: ReturnType<typeof spyOn>) => () => GrayFrame | null,
  timing: CalibrationTiming = QUICK,
  method: 'auto' | 'hand' | null = 'auto',
  /** The automatic measurement offered: on for every test written for it; off is what the app does now. */
  automatic = true,
) {
  window.location.hash = calibrateHref('yard');
  const box = createMockControlPlane();
  const client = createApiClient({ fetch: twoCameras(box.fetch) });
  const spies = spyOn(client);
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const read = frames?.(spies);
  render(
    <CalibrationMethodsContext value={{ automatic }}>
      <CalibrationTimingContext value={timing}>
        <PictureFrameContext value={read ? () => read() : () => null}>
          <ApiContext value={client}>
            <LiveSocketContext value={fakeSockets().create}>
              <FetchBytesContext
                value={() =>
                  Promise.reject(new RecordingsUnavailable('The demo has no recordings.'))
                }
              >
                <LiveRoute />
              </FetchBytesContext>
            </LiveSocketContext>
          </ApiContext>
        </PictureFrameContext>
      </CalibrationTimingContext>
    </CalibrationMethodsContext>,
  );
  const guide = await screen.findByRole('complementary', { name: 'Calibrate click to move' }, LATE);
  if (!automatic) return { box, client, spies, guide, region: pictureRegion() };
  await within(guide).findByText(CHOOSE, {}, LATE);
  if (method !== null) {
    fireEvent.click(
      within(guide).getByRole('button', { name: method === 'auto' ? 'Automatic' : 'By hand' }),
    );
    await within(guide).findByText(method === 'auto' ? READY : MARK, {}, LATE);
  }
  const region = pictureRegion();
  return { box, client, spies, guide, region };
}

function spyOn(client: ApiClient) {
  /** The client's own step, for a test that refuses some steps and passes the others on. */
  const real = { step: client.stepPtzCalibration.bind(client) };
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
  return { ...spies, order, real };
}

const READY = 'Bullseye turns the camera and measures the turn from the video.';
const CHOOSE = 'How should the turns be measured?';
const MARK = 'Click something easy to recognise in the picture.';
const NO_POINT = 'Click a point in the picture first';
const AGAIN = 'Click the same thing again.';
/** The turn by hand, whatever way its label names. */
const TURN = /^Turn the camera( (left|right|up|down))?$/;

/**
 * Where the old middle lands after a turn by hand from a point marked at the middle: the turn goes toward the half the point is
 * in, and the middle counts as the right half and the lower one, so pan turns right and tilt turns down.
 */
const handLanding = (axis: 'pan' | 'tilt', share: number, scale = 1) =>
  calibrationLanding(axis, share, scale, axis === 'pan' ? 'positive' : 'negative');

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
    expect(within(guide).getByRole('button', { name: TURN })).toBeEnabled();
  });
  fireEvent.click(within(guide).getByRole('button', { name: TURN }));
  await within(guide).findByText(AGAIN);
}

/** The axis and the point of the n-th point sent. */
function sentPoint(spies: ReturnType<typeof spyOn>, n: number) {
  const call = spies.point.mock.calls[n];
  if (!call) throw new Error('no such point was sent');
  return { axis: call[1], point: call[2] };
}

/** The shares the mocked box turns the camera by now: the last one each axis's point stored, else the built-in one. */
function sharesInUse(spies: ReturnType<typeof spyOn>): Record<'pan' | 'tilt', number> {
  const shares = { ...BUILT_IN_SHARES };
  spies.point.mock.settledResults.forEach((result, index) => {
    const axis = spies.point.mock.calls[index]?.[1];
    if (result.type === 'fulfilled' && axis) shares[axis] = result.value.share;
  });
  return shares;
}

/** The scale of the n-th step sent (1 when none was sent). */
const sentScale = (spies: ReturnType<typeof spyOn>, n: number) =>
  spies.step.mock.calls[n]?.[2] ?? 1;

/**
 * The live picture of a camera looking at a textured scene, for the measurement from the picture: the view at the start, or,
 * while a step has turned the camera (the last calibration call is a step), the view after that turn. The true view after a turn
 * is the scene seen from where the mocked box turned the camera: by the step's scale and the share it used then. `turned` gives
 * the frame after a turn instead (given the axis, the frame at the start, the true view, the step's scale and how far the old
 * middle truly moved along the axis, a share of the picture). `resting` gives
 * the frame while the camera is not turned (`read` counts the reads).
 */
function cameraFrames(
  turned?: (
    axis: 'pan' | 'tilt',
    start: GrayFrame,
    view: GrayFrame,
    scale: number,
    shift: number,
  ) => GrayFrame | null,
  resting?: (read: number, start: GrayFrame) => GrayFrame | null,
): (spies: ReturnType<typeof spyOn>) => () => GrayFrame | null {
  const start = viewOf(SCENE, 300, 200, { noise: 0.01, seed: 1 });
  const views = new Map<string, GrayFrame>();
  return (spies) => {
    let reads = 0;
    return () => {
      reads += 1;
      const calls = spies.order();
      if (calls.at(-1) !== 'step') return resting ? resting(reads, start) : start;
      const last = spies.step.mock.lastCall;
      const axis = last?.[1] ?? 'pan';
      const scale = last?.[2] ?? 1;
      // The mocked box turns up the range when no way is asked.
      const direction = last?.[4] ?? 'positive';
      const assumed = sharesInUse(spies)[axis];
      const key = `${axis} ${String(scale)} ${String(assumed)} ${direction}`;
      // What was at the middle moved by (landing − 0.5) of the picture: the camera looks the other way by as much.
      const landing = calibrationLanding(axis, assumed, scale, direction);
      const shift = axis === 'pan' ? landing.x - 0.5 : landing.y - 0.5;
      let view = views.get(key);
      if (!view) {
        view =
          axis === 'pan'
            ? viewOf(SCENE, 300 - (landing.x - 0.5) * FRAME_WIDTH, 200, { noise: 0.01, seed: 2 })
            : viewOf(SCENE, 300, 200 - (landing.y - 0.5) * FRAME_HEIGHT, { noise: 0.01, seed: 3 });
        views.set(key, view);
      }
      return turned ? turned(axis, start, view, scale, shift) : view;
    };
  };
}

// The guide's message line is filled a moment after its step is drawn, so that a screen reader says it: the tests wait for it.
test('each turn is measured from the picture twice, the second finely, and the old middle’s new place is sent', async () => {
  const { spies, guide } = await renderCalibration(cameraFrames());
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('2 of 2: up and down', {}, LATE);
  expect(await within(guide).findByText('Measured automatically.')).toBeInTheDocument();
  const pan = calibrationLanding('pan', BUILT_IN_SHARES.pan, AUTO_SCALE);
  const { axis: panAxis, point: panPoint } = sentPoint(spies, 0);
  expect(panAxis).toBe('pan');
  // The camera turned right: what was at the middle is now left of it.
  expect(panPoint.x).toBeLessThan(0.5);
  expect(Math.abs(panPoint.x - pan.x)).toBeLessThan(0.005);
  expect(Math.abs(panPoint.y - 0.5)).toBeLessThan(0.005);
  // The fine turn, sized from the share the first stored, once each way: the old middle lands a quarter times FINE_SCALE of the
  // picture away, on one side and then the other, and the second is sent with the first's share for the box to average.
  const fine = sentPoint(spies, 1);
  expect(fine.axis).toBe('pan');
  expect(Math.abs(fine.point.x - (0.5 - 0.25 * FINE_SCALE))).toBeLessThan(0.005);
  expect(Math.abs(sentPoint(spies, 2).point.x - (0.5 + 0.25 * FINE_SCALE))).toBeLessThan(0.005);
  expect(spies.point.mock.calls[0]?.[3]).toMatchObject({ stage: 1, direction: 'positive' });
  expect(spies.point.mock.calls[1]?.[3]).toMatchObject({ stage: 2, direction: 'positive' });
  expect(spies.point.mock.calls[2]?.[3]).toMatchObject({ stage: 2, direction: 'negative' });
  expect(spies.point.mock.calls[1]?.[4]).toBeUndefined();
  expect(spies.point.mock.calls[2]?.[4]).toBeCloseTo(0.41, 2);
  expect(spies.step.mock.calls.map((call) => call[4])).toEqual([undefined, 'positive', 'negative']);

  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(
    'The picture spans 41% of the pan range and 27% of the tilt range.',
    {},
    LATE,
  );
  const tilt = calibrationLanding('tilt', BUILT_IN_SHARES.tilt, AUTO_SCALE);
  const { axis: tiltAxis, point: tiltPoint } = sentPoint(spies, 3);
  expect(tiltAxis).toBe('tilt');
  expect(Math.abs(tiltPoint.y - tilt.y)).toBeLessThan(0.005);
  expect(Math.abs(tiltPoint.x - 0.5)).toBeLessThan(0.005);
  expect(Math.abs(sentPoint(spies, 4).point.y - (0.5 + 0.25 * FINE_SCALE))).toBeLessThan(0.005);
  expect(Math.abs(sentPoint(spies, 5).point.y - (0.5 - 0.25 * FINE_SCALE))).toBeLessThan(0.005);
  expect([0, 1, 2, 3, 4, 5].map((n) => sentScale(spies, n))).toEqual([
    AUTO_SCALE,
    FINE_SCALE,
    FINE_SCALE,
    AUTO_SCALE,
    FINE_SCALE,
    FINE_SCALE,
  ]);
  // Nothing was asked of the person, and no mark was put on the picture.
  expect(screen.queryByTestId('ptz-calibration-mark')).toBeNull();
  fireEvent.click(within(guide).getByRole('button', { name: 'Done' }));
  await waitFor(() => {
    expect(spies.end).toHaveBeenCalledTimes(1);
  });
  expect(spies.order()).toEqual([
    'start',
    ...['step', 'point', 'step', 'point', 'step', 'point'],
    ...['step', 'point', 'step', 'point', 'step', 'point'],
    'end',
  ]);
  // Nothing was refused: the end tells the box nothing more.
  expect(spies.end).toHaveBeenCalledWith('yard');
  expect(spies.center).not.toHaveBeenCalled();
});

test('a first measurement by hand is followed by a fine one from the picture', async () => {
  // The small first turn can't be measured from the picture; the larger ones can.
  const { spies, guide, region } = await renderCalibration(
    cameraFrames((_, __, view, scale) => (scale === AUTO_SCALE ? noiseFrame(5) : view)),
  );
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK, {}, LATE);
  clickAt(region, { x: 0.5, y: 0.5 });
  fireEvent.click(within(guide).getByRole('button', { name: TURN }));
  await within(guide).findByText(AGAIN);
  clickAt(region, handLanding('pan', BUILT_IN_SHARES.pan));
  await within(guide).findByText('2 of 2: up and down', {}, LATE);
  expect(await within(guide).findByText('Measured automatically.')).toBeInTheDocument();
  expect(spies.order()).toEqual([
    'start',
    'step',
    'end',
    'start',
    ...['step', 'point', 'step', 'point', 'step', 'point'],
  ]);
  expect(sentScale(spies, 2)).toBe(FINE_SCALE);
  expect(sentScale(spies, 3)).toBe(FINE_SCALE);
  // The click's point carries no measurement; the fine one's does.
  expect(spies.point.mock.calls[0]).toHaveLength(3);
  expect(spies.point.mock.calls[1]?.[3]).toMatchObject({ stage: 2 });
  expect(Math.abs(sentPoint(spies, 1).point.x - (0.5 - 0.25 * FINE_SCALE))).toBeLessThan(0.005);
});

test('a fine measurement that disagrees with the first is kept, and the person is told', async () => {
  // The fine turn on pan shows the picture moved only 0.6 of what it truly did: the share it gives is far larger.
  // Each turn's picture is made once, as cameraFrames makes its own: a frame per read kept a full run past LATE.
  const short = new Map<number, GrayFrame>();
  const { spies, guide } = await renderCalibration(
    cameraFrames((axis, _, view, scale, shift) => {
      if (axis !== 'pan' || scale !== FINE_SCALE) return view;
      let frame = short.get(shift);
      if (!frame) {
        frame = viewOf(SCENE, 300 - shift * 0.6 * FRAME_WIDTH, 200, { noise: 0.01, seed: 2 });
        short.set(shift, frame);
      }
      return frame;
    }),
  );
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('2 of 2: up and down', {}, LATE);
  expect(
    await within(guide).findByText(
      /^The two measurements disagreed \(41%, then 6\d%\)\. Kept the second, the more precise one\.$/,
    ),
  ).toBeInTheDocument();
  expect(spies.order()).toEqual(['start', 'step', 'point', 'step', 'point', 'step', 'point']);
});

test('the fine measurement turns both ways and keeps the mean, and says so when the two ways disagree', async () => {
  // Turned back (negative), the pan picture moves only 0.7 of what it truly did: that way measures a share a good deal larger.
  const { spies, guide } = await renderCalibration(
    cameraFrames((axis, _, view, scale, shift) => {
      if (axis !== 'pan' || scale !== FINE_SCALE || shift < 0) return view;
      return viewOf(SCENE, 300 - shift * 0.7 * FRAME_WIDTH, 200, { noise: 0.01, seed: 2 });
    }),
  );
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('2 of 2: up and down', {}, LATE);
  expect(
    await within(guide).findByText(
      /^The two directions disagreed \(41% and 5\d%\)\. Kept the average, \d\d%\.$/,
    ),
  ).toBeInTheDocument();
  expect(spies.point.mock.calls[2]?.[4]).toBeCloseTo(0.41, 2);
  expect(sharesInUse(spies).pan).toBeGreaterThan(0.45);
  expect(sharesInUse(spies).pan).toBeLessThan(0.55);
});

/** A refusal of a step that asks for a way the camera has no room for. */
const noRoomError = () =>
  new ApiError({
    type: PROBLEM_PTZ_CALIBRATION_NO_ROOM,
    title: 'No room to turn this way',
    status: 422,
    detail: 'The camera is at the end of its turn this way. Turn the other way.',
  });

test('a way of the fine measurement with no room is skipped and the other way’s share is kept alone', async () => {
  const { spies, guide } = await renderCalibration(cameraFrames());
  const realStep = spies.real.step;
  spies.step.mockImplementation((...args) => {
    if (args[1] === 'pan' && args[4] === 'negative') return Promise.reject(noRoomError());

    return realStep(...args);
  });
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('2 of 2: up and down', {}, LATE);
  expect(await within(guide).findByText('Measured automatically.')).toBeInTheDocument();
  // Nothing moved for the refused way: no point for it, and no share to average with.
  expect(spies.order()).toEqual(['start', 'step', 'point', 'step', 'point', 'step']);
  expect(spies.point).toHaveBeenCalledTimes(2);
  expect(spies.point.mock.calls[1]?.[4]).toBeUndefined();
  expect(sharesInUse(spies).pan).toBeCloseTo(0.41, 2);
});

test('a fine measurement with no room either way keeps the first and says why', async () => {
  const { spies, guide } = await renderCalibration(cameraFrames());
  const realStep = spies.real.step;
  spies.step.mockImplementation((...args) => {
    if (args[1] === 'pan' && args[4] !== undefined) return Promise.reject(noRoomError());

    return realStep(...args);
  });
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('2 of 2: up and down', {}, LATE);
  expect(
    await within(guide).findByText('Kept the first measurement: the camera had no room to turn.'),
  ).toBeInTheDocument();
  expect(spies.order()).toEqual(['start', 'step', 'point', 'step', 'step']);
});
test('a turn the picture can’t measure goes back to the start, is measured by hand on any point, and a failed fine one keeps it', async () => {
  // After the turn the picture shows something unrelated: nothing matches.
  const { spies, guide, region } = await renderCalibration(cameraFrames(() => noiseFrame(5)));
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK, {}, LATE);
  expect(
    await within(guide).findByText(
      'Couldn’t measure it automatically: the two pictures don’t match clearly enough.',
    ),
  ).toBeInTheDocument();
  // The camera went back to the start (end, then start again) before the person's first click; nothing was measured. The end
  // tells the box why, for its log.
  expect(spies.order()).toEqual(['start', 'step', 'end', 'start']);
  expect(spies.point).not.toHaveBeenCalled();
  expect(spies.end.mock.calls[0]?.[1]).toMatchObject({
    reason: 'low_confidence',
    axis: 'pan',
    stage: 1,
  });
  expect(spies.end.mock.calls[0]?.[1]?.confidence).toBeLessThan(MIN_PEAK_SCORE);

  const mark = { x: 0.62, y: 0.41 };
  clickAt(region, mark);
  expect(await screen.findByTestId('ptz-calibration-mark')).toBeInTheDocument();
  // The point is in the right half: the camera turns right, so the picture slides it toward the middle.
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera right' }));
  await within(guide).findByText(AGAIN);
  const pan = calibrationLanding('pan', BUILT_IN_SHARES.pan);
  clickAt(region, moved(mark, pan));
  await within(guide).findByText('2 of 2: up and down');
  const { point } = sentPoint(spies, 0);
  // The middle moved as the marked thing did.
  expect(point.x).toBeCloseTo(pan.x, 6);
  expect(point.y).toBeCloseTo(0.5, 6);
  // The fine turn can't be measured either way: the camera goes back after each, and the click's share is kept, with no clicks
  // asked again.
  expect(
    await within(guide).findByText(
      'Kept the first measurement: the two pictures don’t match clearly enough.',
    ),
  ).toBeInTheDocument();
  expect(spies.order()).toEqual([
    'start',
    'step',
    'end',
    'start',
    'step',
    'point',
    'step',
    'end',
    'start',
    'step',
    'end',
    'start',
  ]);
  expect(spies.step.mock.calls[2]?.[2]).toBe(FINE_SCALE);
  expect(spies.end.mock.calls[1]?.[1]).toMatchObject({
    reason: 'low_confidence',
    stage: 2,
    direction: 'positive',
  });
  expect(spies.end.mock.calls[2]?.[1]).toMatchObject({
    reason: 'low_confidence',
    stage: 2,
    direction: 'negative',
  });
  expect(spies.center).not.toHaveBeenCalled();
});

test('a picture that can’t be read sends no turn: the person measures by hand from the start', async () => {
  const { spies, guide, region } = await renderCalibration(() => () => null);
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK);
  expect(
    await within(guide).findByText('Couldn’t measure it automatically: the picture can’t be read.'),
  ).toBeInTheDocument();
  expect(spies.step).not.toHaveBeenCalled();
  expect(within(guide).getByRole('button', { name: 'Turn the camera' })).toBeDisabled();

  // A click counts once the measurement's request has settled, a moment after the step is shown. The point is in the left half,
  // so the camera turns left.
  await waitFor(() => {
    clickAt(region, { x: 0.3, y: 0.7 });
    expect(within(guide).getByRole('button', { name: 'Turn the camera left' })).toBeEnabled();
  });
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera left' }));
  await within(guide).findByText(AGAIN);
  const left = calibrationLanding('pan', BUILT_IN_SHARES.pan, 1, 'negative');
  clickAt(region, moved({ x: 0.3, y: 0.7 }, left));
  await within(guide).findByText('2 of 2: up and down');
  expect(spies.order()).toEqual(['start', 'step', 'point']);
  // The refusal went with the turn by hand; the fine measurement could not read the picture either, so the click's share stays.
  expect(spies.step).toHaveBeenCalledWith(
    'yard',
    'pan',
    undefined,
    { reason: 'unreadable', axis: 'pan', stage: 1 },
    'negative',
  );
  expect(
    await within(guide).findByText('Kept the first measurement: the picture can’t be read.'),
  ).toBeInTheDocument();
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
  await within(guide).findByText('Measuring the turn from the video…');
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
  expect(spies.step).toHaveBeenLastCalledWith(
    'yard',
    'pan',
    undefined,
    { reason: 'unreadable', axis: 'pan', stage: 1 },
    'positive',
  );
  clickAt(region, handLanding('pan', BUILT_IN_SHARES.pan));

  await within(guide).findByText('2 of 2: up and down');
  await turnByHand(guide, region);
  clickAt(region, handLanding('tilt', BUILT_IN_SHARES.tilt));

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
  // Half as far, the same way: the other way could push the marked thing out of the picture.
  await waitFor(() => {
    expect(spies.step).toHaveBeenLastCalledWith('yard', 'pan', 0.5, undefined, 'positive');
  });
  // The thing stays marked: the person looks for it again.
  expect(within(guide).getByText(AGAIN)).toBeInTheDocument();
  expect(screen.getByTestId('ptz-calibration-mark')).toBeInTheDocument();
});

test('a picture that moved the other way to the turn is off the prior: nothing is sent, the person measures by hand', async () => {
  // The picture moved the way an inverted pan moves it: the middle went right, outside where the turn should have put it.
  const { spies, guide } = await renderCalibration(
    cameraFrames(() => viewOf(SCENE, 300 - 30, 200, { noise: 0.01, seed: 2 })),
  );
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK, {}, LATE);
  expect(
    await within(guide).findByText(
      'Couldn’t measure it automatically: the picture didn’t move as the camera turned.',
    ),
  ).toBeInTheDocument();
  expect(spies.point).not.toHaveBeenCalled();
  expect(spies.order()).toEqual(['start', 'step', 'end', 'start']);
  expect(spies.end.mock.calls[0]?.[1]).toMatchObject({
    reason: 'off_prior',
    stage: 1,
    direction: 'positive',
  });
});

test('an inverted answer to a measurement from the picture is no verdict: the person measures by hand', async () => {
  const { spies, guide, region } = await renderCalibration(cameraFrames());
  spies.point.mockRejectedValueOnce(
    new ApiError({
      type: PROBLEM_PTZ_CALIBRATION_INVERTED,
      title: 'The camera turned the other way',
      status: 422,
      detail: 'Turn on Invert left and right in this camera’s PTZ settings, then calibrate again.',
    }),
  );
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK, {}, LATE);
  expect(
    await within(guide).findByText(
      'Couldn’t measure it automatically: Bullseye couldn’t use what it measured.',
    ),
  ).toBeInTheDocument();
  expect(within(guide).queryByText(/Turn on Invert/)).toBeNull();
  expect(spies.order()).toEqual(['start', 'step', 'point', 'end', 'start']);
  expect(spies.end.mock.calls[0]?.[1]).toMatchObject({ reason: 'refused_point', stage: 1 });

  // By hand, the box's answer to the person's clicks is shown as it is.
  clickAt(region, { x: 0.5, y: 0.5 });
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera right' }));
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

test('a middle with nothing to find again is refused as patch_weak and measured by hand', async () => {
  // The middle of the picture before the turn is flat: the whole picture still matches, its middle can't be found again.
  const { spies, guide } = await renderCalibration(
    cameraFrames(undefined, (_, start) => {
      const flat = { ...start, data: Float32Array.from(start.data) };
      for (let y = 96; y < 160; y++) {
        for (let x = 196; x < 316; x++) flat.data[y * FRAME_WIDTH + x] = 0.5;
      }
      return flat;
    }),
  );
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK, {}, LATE);
  expect(
    await within(guide).findByText(
      'Couldn’t measure it automatically: the middle of the picture couldn’t be found again.',
    ),
  ).toBeInTheDocument();
  expect(spies.order()).toEqual(['start', 'step', 'end', 'start']);
  expect(spies.end.mock.calls[0]?.[1]).toMatchObject({
    reason: 'patch_weak',
    axis: 'pan',
    stage: 1,
  });
});

test('a picture that never catches up with the turn is measured by hand', async () => {
  // After the turn the picture still shows the start, for longer than the wait's bound.
  const { spies, guide } = await renderCalibration(cameraFrames((_, start) => start));
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK, {}, LATE);
  expect(
    await within(guide).findByText(
      'Couldn’t measure it automatically: the picture didn’t hold still.',
    ),
  ).toBeInTheDocument();
  expect(spies.order()).toEqual(['start', 'step', 'end', 'start']);
  expect(spies.end.mock.calls[0]?.[1]).toEqual({
    reason: 'not_still',
    axis: 'pan',
    stage: 1,
    direction: 'positive',
  });
});

test('tilt falls back to the hand after pan was measured from the picture, and the result has both', async () => {
  const { spies, guide, region } = await renderCalibration(
    cameraFrames((axis, _, view) => (axis === 'pan' ? view : noiseFrame(9))),
  );
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('2 of 2: up and down', {}, LATE);
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK, {}, LATE);
  expect(within(guide).getByText('2 of 2: up and down')).toBeInTheDocument();
  clickAt(region, { x: 0.4, y: 0.3 });
  // The point is in the top half: the camera turns up.
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera up' }));
  await within(guide).findByText(AGAIN);
  clickAt(region, moved({ x: 0.4, y: 0.3 }, calibrationLanding('tilt', BUILT_IN_SHARES.tilt)));
  await within(guide).findByText(
    'The picture spans 41% of the pan range and 27% of the tilt range.',
    {},
    LATE,
  );
  // Pan from the picture, finely both ways; tilt by hand, then fine turns the picture can't measure, so the clicks' share stays.
  expect(spies.order()).toEqual([
    'start',
    ...['step', 'point', 'step', 'point', 'step', 'point'],
    ...['step', 'end', 'start'],
    ...['step', 'point'],
    ...['step', 'end', 'start', 'step', 'end', 'start'],
  ]);
});

/** Holds the next start of the calibration until the returned function is called; it then answers as the box would. */
function holdNextStart(spies: ReturnType<typeof spyOn>) {
  let release: () => void = () => undefined;
  spies.start.mockImplementationOnce(
    () =>
      new Promise((resolve) => {
        release = () => {
          resolve({
            panShare: 0.25,
            tiltShare: 0.15,
            panCalibrated: false,
            tiltCalibrated: false,
            swapAxes: false,
          });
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
  clickAt(first.region, handLanding('pan', BUILT_IN_SHARES.pan));
  await within(first.guide).findByText('2 of 2: up and down');
  await turnByHand(first.guide, first.region);
  clickAt(first.region, handLanding('tilt', BUILT_IN_SHARES.tilt));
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

/** By hand from the choice: a click on something (at `mark`), "Turn the camera"; then the guide asks for the same thing again. */
async function markAndTurn(guide: HTMLElement, region: HTMLElement, mark = { x: 0.5, y: 0.5 }) {
  await within(guide).findByText(MARK, {}, LATE);
  await waitFor(() => {
    clickAt(region, mark);
    expect(within(guide).getByRole('button', { name: TURN })).toBeEnabled();
  });
  fireEvent.click(within(guide).getByRole('button', { name: TURN }));
  await within(guide).findByText(AGAIN);
}

/** By hand, both axes, the fine measurement skipped on each: marks at the middle, found where the box's shares in use send them. */
async function bothByHand(
  guide: HTMLElement,
  region: HTMLElement,
  spies: ReturnType<typeof spyOn>,
) {
  for (const axis of ['pan', 'tilt'] as const) {
    await markAndTurn(guide, region);
    clickAt(region, handLanding(axis, sharesInUse(spies)[axis]));
    fireEvent.click(await within(guide).findByRole('button', { name: 'Skip' }, LATE));
  }
  await within(guide).findByText(
    'The picture spans 41% of the pan range and 27% of the tilt range.',
    {},
    LATE,
  );
}

test('the guide opens on the choice of method and sends nothing until one is chosen; Cancel there sends nothing', async () => {
  const { spies, guide, region } = await renderCalibration(undefined, QUICK, null);
  expect(within(guide).getByRole('button', { name: 'Automatic' })).toHaveAccessibleDescription(
    'Bullseye turns the camera and measures the turn from the video.',
  );
  expect(within(guide).getByRole('button', { name: 'By hand' })).toHaveAccessibleDescription(
    'Click any point, then click it again after each turn.',
  );
  // The address drops its ask on opening: a reload shows plain Live.
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live/yard');
  });
  // A click of the picture goes neither to the calibration nor to click to move.
  clickAt(region, { x: 0.3, y: 0.5 });
  fireEvent.doubleClick(region, { clientX: 240, clientY: 225 });
  expect(screen.queryByTestId('ptz-calibration-mark')).toBeNull();
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(spies.order()).toEqual([]);
  expect(spies.center).not.toHaveBeenCalled();

  fireEvent.click(within(guide).getByRole('button', { name: 'Cancel' }));
  expect(screen.queryByRole('complementary', { name: 'Calibrate click to move' })).toBeNull();
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(spies.order()).toEqual([]);
  expect(spies.stop).not.toHaveBeenCalled();
});

test('By hand measures both axes by clicks and offers the fine measurement: Refine measures it, Skip keeps the clicks', async () => {
  const { spies, guide, region } = await renderCalibration(cameraFrames(), QUICK, 'hand');
  // Nothing was turned to measure from the picture: the start, then the person's first click.
  expect(spies.order()).toEqual(['start']);
  expect(within(guide).queryByRole('button', { name: 'Try automatic again' })).toBeNull();
  await markAndTurn(guide, region);
  expect(spies.step).toHaveBeenLastCalledWith('yard', 'pan', undefined, undefined, 'positive');
  clickAt(region, handLanding('pan', BUILT_IN_SHARES.pan));
  expect(
    await within(guide).findByText(/^Your clicks measured 41%\./, {}, LATE),
  ).toBeInTheDocument();
  expect(within(guide).getByText('1 of 2: left and right')).toBeInTheDocument();
  const refine = within(guide).getByRole('button', { name: 'Refine automatically' });
  expect(refine).toHaveAccessibleDescription('A bigger turn, measured by Bullseye from the video.');
  fireEvent.click(refine);
  await within(guide).findByText('2 of 2: up and down', {}, LATE);
  // The pan's result is drawn after the step moves on: waited for, not read at once.
  expect(await within(guide).findByText('Measured automatically.', {}, LATE)).toBeInTheDocument();
  expect(spies.order()).toEqual(['start', 'step', 'point', 'step', 'point', 'step', 'point']);
  expect(sentScale(spies, 1)).toBe(FINE_SCALE);
  expect(sentScale(spies, 2)).toBe(FINE_SCALE);
  expect(spies.point.mock.calls[1]?.[3]).toMatchObject({ stage: 2, direction: 'positive' });
  expect(spies.point.mock.calls[2]?.[3]).toMatchObject({ stage: 2, direction: 'negative' });

  // Tilt by hand again, straight to the click (no automatic turn), and Skip.
  await markAndTurn(guide, region);
  clickAt(region, handLanding('tilt', BUILT_IN_SHARES.tilt));
  fireEvent.click(await within(guide).findByRole('button', { name: 'Skip' }, LATE));
  await within(guide).findByText(
    'The picture spans 41% of the pan range and 27% of the tilt range.',
    {},
    LATE,
  );
  fireEvent.click(within(guide).getByRole('button', { name: 'Done' }));
  await waitFor(() => {
    expect(spies.end).toHaveBeenCalledTimes(1);
  });
  expect(spies.order()).toEqual([
    'start',
    ...['step', 'point', 'step', 'point', 'step', 'point'],
    ...['step', 'point'],
    'end',
  ]);
  // Skip told the box of no refusal.
  expect(spies.end).toHaveBeenCalledWith('yard');
  expect(spies.center).not.toHaveBeenCalled();
});

test('with the automatic measurement off, the guide opens straight on the clicks, with no choice and nothing automatic', async () => {
  const { spies, guide, region } = await renderCalibration(cameraFrames(), QUICK, null, false);
  expect(await within(guide).findByText(MARK, {}, LATE)).toBeInTheDocument();
  expect(within(guide).queryByText(CHOOSE)).toBeNull();
  expect(within(guide).queryByRole('button', { name: 'Automatic' })).toBeNull();
  expect(within(guide).queryByRole('button', { name: 'Try automatic again' })).toBeNull();
  expect(spies.order()).toEqual(['start']);

  // Each axis by two clicks; no offer to refine, straight on to the next axis and the result.
  await markAndTurn(guide, region);
  clickAt(region, handLanding('pan', BUILT_IN_SHARES.pan));
  await within(guide).findByText('2 of 2: up and down', {}, LATE);
  expect(within(guide).queryByRole('button', { name: 'Refine automatically' })).toBeNull();
  await markAndTurn(guide, region);
  clickAt(region, handLanding('tilt', BUILT_IN_SHARES.tilt));
  await within(guide).findByText(
    'The picture spans 41% of the pan range and 27% of the tilt range.',
    {},
    LATE,
  );
  expect(spies.order()).toEqual(['start', 'step', 'point', 'step', 'point']);

  // Calibrate again goes straight back to the clicks, once the end has answered.
  fireEvent.click(within(guide).getByRole('button', { name: 'Calibrate again' }));
  expect(await within(guide).findByText(MARK, {}, LATE)).toBeInTheDocument();
  expect(within(guide).queryByText(CHOOSE)).toBeNull();
  await waitFor(() => {
    expect(spies.order()).toEqual(['start', 'step', 'point', 'step', 'point', 'end', 'start']);
  });
  expect(spies.center).not.toHaveBeenCalled();
});

test('Calibrate again ends the session, goes back to the choice, and a second run stores again', async () => {
  const { spies, guide, region } = await renderCalibration(undefined, QUICK, 'hand');
  await bothByHand(guide, region, spies);
  fireEvent.click(within(guide).getByRole('button', { name: 'Calibrate again' }));
  // The camera goes back first: the end, then the choice once more, in the same guide.
  await within(guide).findByText(CHOOSE);
  expect(spies.end).toHaveBeenCalledTimes(1);
  expect(spies.end).toHaveBeenCalledWith('yard');
  expect(window.location.hash).toBe('#/live/yard');
  await waitFor(() => {
    expect(within(guide).getByRole('button', { name: 'By hand' })).toBeEnabled();
  });
  fireEvent.click(within(guide).getByRole('button', { name: 'By hand' }));
  // The second run's turns use the shares the first stored.
  await bothByHand(guide, region, spies);
  expect(spies.point).toHaveBeenCalledTimes(4);
  expect(spies.point.mock.calls[2]?.[2].x).toBeCloseTo(0.25, 2);
  fireEvent.click(within(guide).getByRole('button', { name: 'Done' }));
  await waitFor(() => {
    expect(spies.end).toHaveBeenCalledTimes(2);
  });
  expect(spies.order()).toEqual([
    'start',
    'step',
    'point',
    'step',
    'point',
    'end',
    'start',
    'step',
    'point',
    'step',
    'point',
    'end',
  ]);
});

test('Cancel at the choice after Calibrate again sends nothing more', async () => {
  const { spies, guide, region } = await renderCalibration(undefined, QUICK, 'hand');
  await bothByHand(guide, region, spies);
  fireEvent.click(within(guide).getByRole('button', { name: 'Calibrate again' }));
  await within(guide).findByText(CHOOSE);
  fireEvent.click(within(guide).getByRole('button', { name: 'Cancel' }));
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(spies.end).toHaveBeenCalledTimes(1);
  expect(spies.start).toHaveBeenCalledTimes(1);
  expect(screen.queryByRole('complementary', { name: 'Calibrate click to move' })).toBeNull();
});

test('the fallback asks plainly for a click, says why Turn waits, and Try automatic again keeps the axis measured', async () => {
  // Tilt's first automatic turn can't be measured (the fourth step: pan took three); every other turn can.
  const { spies, guide } = await renderCalibration((spied) =>
    cameraFrames((_, __, view) => (spied.step.mock.calls.length === 4 ? noiseFrame(9) : view))(
      spied,
    ),
  );
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText('2 of 2: up and down', {}, LATE);
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  await within(guide).findByText(MARK, {}, LATE);
  expect(
    await within(guide).findByText(
      'Couldn’t measure it automatically: the two pictures don’t match clearly enough.',
    ),
  ).toBeInTheDocument();
  const turn = within(guide).getByRole('button', { name: 'Turn the camera' });
  expect(turn).toBeDisabled();
  expect(turn).toHaveAttribute('title', NO_POINT);
  expect(turn).toHaveAccessibleDescription(NO_POINT);
  const other = within(guide).getByRole('button', { name: 'Turn the other way' });
  expect(other).toBeDisabled();
  expect(other).toHaveAccessibleDescription(NO_POINT);
  expect(within(guide).getByRole('button', { name: 'Cancel' })).toBeInTheDocument();
  // The camera is back at the start already (end, then start).
  expect(spies.order()).toEqual([
    'start',
    ...['step', 'point', 'step', 'point', 'step', 'point'],
    ...['step', 'end', 'start'],
  ]);

  await waitFor(() => {
    expect(within(guide).getByRole('button', { name: 'Try automatic again' })).toBeEnabled();
  });
  fireEvent.click(within(guide).getByRole('button', { name: 'Try automatic again' }));
  await within(guide).findByText(
    'The picture spans 41% of the pan range and 27% of the tilt range.',
    {},
    LATE,
  );
  // Pan was not measured again: the retry turned tilt only, automatically, then finely both ways.
  expect(spies.order()).toEqual([
    'start',
    ...['step', 'point', 'step', 'point', 'step', 'point'],
    ...['step', 'end', 'start'],
    ...['step', 'point', 'step', 'point', 'step', 'point'],
  ]);
  expect(spies.step.mock.calls.slice(4).map((call) => [call[1], call[2], call[4]])).toEqual([
    ['tilt', AUTO_SCALE, undefined],
    ['tilt', FINE_SCALE, 'positive'],
    ['tilt', FINE_SCALE, 'negative'],
  ]);
});

test('by hand the turn goes toward the half the point is in, its label says which way, and the other way is offered', async () => {
  const { spies, guide, region } = await renderCalibration(undefined, QUICK, 'hand');
  await within(guide).findByText(MARK, {}, LATE);
  // A point in the left half: the camera turns left, so the picture slides it right, toward the middle.
  const mark = { x: 0.3, y: 0.6 };
  await waitFor(() => {
    clickAt(region, mark);
    expect(within(guide).getByRole('button', { name: 'Turn the camera left' })).toBeEnabled();
  });
  const other = within(guide).getByRole('button', { name: 'Turn the other way' });
  expect(other).toHaveAccessibleDescription('The other way, the point may leave the picture.');
  // Another point, in the right half: the label follows it.
  clickAt(region, { x: 0.7, y: 0.6 });
  expect(await within(guide).findByRole('button', { name: 'Turn the camera right' })).toBeEnabled();
  clickAt(region, mark);
  await within(guide).findByRole('button', { name: 'Turn the camera left' });

  // The other way turns right, and "I can't find it" keeps that way.
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the other way' }));
  await within(guide).findByText(AGAIN);
  expect(spies.step).toHaveBeenLastCalledWith('yard', 'pan', undefined, undefined, 'positive');
  fireEvent.click(within(guide).getByRole('button', { name: 'I can’t find it' }));
  await waitFor(() => {
    expect(spies.step).toHaveBeenLastCalledWith('yard', 'pan', 0.5, undefined, 'positive');
  });
  clickAt(region, moved(mark, calibrationLanding('pan', BUILT_IN_SHARES.pan, 0.5)));
  fireEvent.click(await within(guide).findByRole('button', { name: 'Skip' }, LATE));

  // Tilt: a point in the top half turns the camera up; one in the bottom half, down.
  await within(guide).findByText(MARK, {}, LATE);
  await waitFor(() => {
    clickAt(region, { x: 0.5, y: 0.2 });
    expect(within(guide).getByRole('button', { name: 'Turn the camera up' })).toBeEnabled();
  });
  clickAt(region, { x: 0.5, y: 0.8 });
  fireEvent.click(await within(guide).findByRole('button', { name: 'Turn the camera down' }));
  await within(guide).findByText(AGAIN);
  expect(spies.step).toHaveBeenLastCalledWith('yard', 'tilt', undefined, undefined, 'negative');
});

test('by hand a way the camera has no room for says so, and the other way turns it', async () => {
  const { spies, guide, region } = await renderCalibration(undefined, QUICK, 'hand');
  spies.step.mockRejectedValueOnce(noRoomError());
  await within(guide).findByText(MARK, {}, LATE);
  await waitFor(() => {
    clickAt(region, { x: 0.8, y: 0.5 });
    expect(within(guide).getByRole('button', { name: 'Turn the camera right' })).toBeEnabled();
  });
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera right' }));
  expect(
    await within(guide).findByText(
      /The camera is at the end of its turn this way\. Turn the other way\./,
    ),
  ).toBeInTheDocument();
  // Still on the marked point: nothing moved.
  expect(within(guide).getByText('Turn the camera, or click something else.')).toBeInTheDocument();
  await waitFor(() => {
    expect(within(guide).getByRole('button', { name: 'Turn the other way' })).toBeEnabled();
  });
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the other way' }));
  await within(guide).findByText(AGAIN);
  expect(spies.step).toHaveBeenLastCalledWith('yard', 'pan', undefined, undefined, 'negative');
});

test('the way a turn goes follows the camera’s swapped axes, and the prior follows the way it turned', () => {
  // Not swapped: pan moves the picture across, tilt up and down.
  expect(wayToward('pan', false, { x: 0.2, y: 0.9 })).toBe('left');
  expect(wayToward('tilt', false, { x: 0.2, y: 0.9 })).toBe('down');
  // Swapped: the camera's pan moves the picture up and down, its tilt across.
  expect(wayToward('pan', true, { x: 0.2, y: 0.9 })).toBe('down');
  expect(wayToward('tilt', true, { x: 0.2, y: 0.9 })).toBe('left');
  expect(directionOf('left')).toBe('negative');
  expect(directionOf('up')).toBe('positive');
  expect(wayOf('positive', 'pan', true)).toBe('up');
  // A turn right slides the picture left; a turn up slides it down; a camera stopped half way, half as far.
  expect(priorOf({ axis: 'pan', direction: 'positive', reached: 1 }, 0.5, false)).toEqual({
    dx: -0.125,
    dy: 0,
  });
  expect(priorOf({ axis: 'pan', direction: 'positive', reached: 0.5 }, 1, true)).toEqual({
    dx: 0,
    dy: 0.125,
  });
  expect(priorOf({ axis: 'tilt', direction: 'negative', reached: 1 }, 1, false)).toEqual({
    dx: 0,
    dy: -0.25,
  });
});

test('by hand no step gives the focus to Cancel: the guide has it until the step has a button of its own', async () => {
  const { guide, region } = await renderCalibration(cameraFrames(), QUICK, null);
  const hand = within(guide).getByRole('button', { name: 'By hand' });
  hand.focus();
  fireEvent.click(hand);
  await within(guide).findByText(MARK, {}, LATE);
  await waitFor(() => {
    expect(guide).toHaveFocus();
  });

  // Something marked: Turn is on, and has it. Pressed, it waits and stays on.
  clickAt(region, { x: 0.5, y: 0.5 });
  const turn = await within(guide).findByRole('button', { name: /^Turn the camera (left|right)$/ });
  await waitFor(() => {
    expect(turn).toHaveFocus();
  });
  fireEvent.click(turn);
  expect(turn).toBeEnabled();
  expect(turn).toHaveFocus();
  // The step that comes, where the thing is to be found again, has one button besides Cancel.
  await waitFor(() => {
    expect(within(guide).getByRole('button', { name: 'I can’t find it' })).toHaveFocus();
  }, LATE);
});

test('a person who went to Cancel stays there while steps without a button of their own go by', async () => {
  // Nothing matches after the turn: the camera turns back before the person is asked to click.
  const { guide } = await renderCalibration(cameraFrames(() => noiseFrame(5)));
  fireEvent.click(within(guide).getByRole('button', { name: 'Turn the camera' }));
  const cancel = within(guide).getByRole('button', { name: 'Cancel' });
  cancel.focus();
  const taken = vi.fn();
  guide.addEventListener('focus', taken);
  await within(guide).findByText(MARK, {}, LATE);
  expect(taken).not.toHaveBeenCalled();
});
