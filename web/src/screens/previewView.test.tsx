import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { withoutFollow } from './withoutFollow';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { RecordedPlayer, RecordingsUnavailable } from '../video/recordedPlayer';
import { Live } from './Live';
import { PictureHold } from './playback';

/*
 * The preview while the time scroller's handle is dragged, in the one-camera view's Playback
 * (Task 71): the low quality picture seeks to the dragged moment, at most one seek at a time and
 * one every 120 ms, and the release plays the exact moment in the quality wanted. The player's own
 * seek is in recordedPlayer.test.ts and the throttle in previewSeeker.test.ts.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;
const HOUR = 60 * MINUTE;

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
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.location.hash = '#/live';
  // The scale is 624 pixels high from y = 0: 600 of scale and 12 of room each side.
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockReturnValue({
    left: 0,
    top: 0,
    right: 100,
    bottom: 624,
    width: 100,
    height: 624,
    x: 0,
    y: 0,
    toJSON: () => ({}),
  });
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
});

function renderRoute() {
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const box = createMockControlPlane(NOW);
  return render(
    <ApiContext value={createApiClient({ fetch: withoutFollow(box.fetch) })}>
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext
          value={() =>
            Promise.reject(new RecordingsUnavailable('The demo has no recordings to play.'))
          }
        >
          <LiveRoute />
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
}

const gate = () => screen.getByRole('figure', { name: 'Gate' });
const slider = () => screen.getByRole('slider', { name: 'Time on the scale' });
const atIn = (hash: string) => Number(new URLSearchParams(hash.split('?')[1]).get('at'));

/** The stream a player was made for, read from the URLs it asks for. */
function streamOf(player: unknown): string {
  const options = (player as { options: { url: (segment: { start: string }) => string } }).options;
  return /recordings\/(\w+)\//.exec(options.url({ start: new Date(NOW).toISOString() }))?.[1] ?? '';
}

/** Opens Playback at `at` and waits for the coverage on the scale. */
async function openAt(at: number) {
  window.location.hash = `#/live/gate?at=${at}`;
  renderRoute();
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  await screen.findAllByTestId('track');
}

/** The playhead 30 minutes ago on a scale of an hour from now. */
const MID_Y = 12 + 300;
/** The playhead on a scale that shows its moment near its past end. */
const HANDLE_Y = 12 + 540;

test('dragging the handle previews the low quality picture near the moment, paused, and says so', async () => {
  const previewSeek = vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  await openAt(NOW - 30 * MINUTE);
  const played = seek.mock.calls.length;

  // The handle is taken where the playhead is, and moves twelve minutes toward now.
  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: MID_Y });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: MID_Y - 120 });

  await waitFor(() => {
    expect(previewSeek).toHaveBeenCalledTimes(1);
  });
  expect(streamOf(previewSeek.mock.contexts[0])).toBe('sub');
  expect(previewSeek.mock.calls[0]?.[0]).toBeGreaterThan(NOW - 30 * MINUTE);
  // The label says Preview while it is dragged, and the picture is not played by the drag.
  expect(within(gate()).getByText(/^Preview · /)).toBeInTheDocument();
  expect(seek).toHaveBeenCalledTimes(played);
  // Nothing was written to the address.
  expect(atIn(window.location.hash)).toBe(NOW - 30 * MINUTE);

  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: MID_Y - 120 });
});

test('the release plays the exact moment in the quality wanted, and the label is the recording’s again', async () => {
  const previewSeek = vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  await openAt(NOW - 30 * MINUTE);

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: MID_Y });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: MID_Y - 120 });
  await waitFor(() => {
    expect(previewSeek).toHaveBeenCalled();
  });
  const dragged = Number(slider().getAttribute('aria-valuenow'));
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: MID_Y - 120 });

  // The exact moment, once, and the address says it.
  await waitFor(() => {
    expect(seek).toHaveBeenLastCalledWith(dragged);
  });
  expect(atIn(window.location.hash)).toBe(dragged);
  // High quality is the wanted quality, which the preview (low) was not.
  expect(streamOf(seek.mock.contexts.at(-1))).toBe('main');
  await waitFor(() => {
    expect(within(gate()).getByText(/^Playback · /)).toBeInTheDocument();
  });
  expect(within(gate()).queryByText(/^Preview · /)).not.toBeInTheDocument();
});

test('the previews are throttled: one seek at a time, one in 120 ms, the newest moment wins', async () => {
  let release: () => void = () => undefined;
  const previewSeek = vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockImplementation(
    () =>
      new Promise<void>((resolve) => {
        release = resolve;
      }),
  );
  await openAt(NOW - 30 * MINUTE);

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: MID_Y });
  for (let step = 1; step <= 6; step++) {
    fireEvent.pointerMove(slider(), {
      pointerId: 1,
      pointerType: 'touch',
      clientY: MID_Y - step * 20,
    });
  }
  // Six moves, one seek, and it is still running.
  expect(previewSeek).toHaveBeenCalledTimes(1);

  // When it is done the newest moment goes; those between were dropped.
  const last = Number(slider().getAttribute('aria-valuenow'));
  act(() => {
    release();
  });
  await waitFor(() => {
    expect(previewSeek).toHaveBeenCalledTimes(2);
  });
  expect(previewSeek.mock.calls[1]?.[0]).toBe(last);
  act(() => {
    release();
  });
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: MID_Y - 120 });
});

test('where nothing is recorded the picture is not asked for another, the frame stays, and it says so', async () => {
  const previewSeek = vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  // The box has a gap of almost ten minutes two hours ago; the playhead is in it.
  await openAt(NOW - 2 * HOUR + 5 * MINUTE);
  const played = seek.mock.calls.length;

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: HANDLE_Y });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: HANDLE_Y - 20 });

  await waitFor(() => {
    expect(within(gate()).getByText('No recording')).toBeInTheDocument();
  });
  expect(previewSeek).not.toHaveBeenCalled();
  expect(seek).toHaveBeenCalledTimes(played);

  // Moving out of the gap into footage previews again, and the note goes.
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: HANDLE_Y - 200 });
  await waitFor(() => {
    expect(previewSeek).toHaveBeenCalled();
  });
  expect(within(gate()).queryByText('No recording')).not.toBeInTheDocument();
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: HANDLE_Y - 200 });
});

test('the picture is held across the change of stream at the start of a drag and at the release', async () => {
  const previewSeek = vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const hold = vi.spyOn(PictureHold.prototype, 'set');
  const stop = vi.spyOn(RecordedPlayer.prototype, 'stop');
  const holding = (player: unknown) =>
    (player as { options: { holdingPicture?: boolean } }).options.holdingPicture;
  /** The frame is held (told true) before the player of this stream is stopped. */
  const heldBeforeStopOf = (stream: string) => {
    const stopped = stop.mock.contexts.findIndex((player) => streamOf(player) === stream);
    const held = hold.mock.calls.findIndex(([on]) => on);
    expect(stopped).toBeGreaterThanOrEqual(0);
    expect(held).toBeGreaterThanOrEqual(0);
    expect(hold.mock.invocationCallOrder[held]).toBeLessThan(
      stop.mock.invocationCallOrder[stopped] ?? 0,
    );
  };
  await openAt(NOW - 30 * MINUTE);
  hold.mockClear();
  stop.mockClear();

  // The playing picture is high quality; the preview is low: the player is replaced.
  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: MID_Y });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: MID_Y - 120 });
  await waitFor(() => {
    expect(previewSeek).toHaveBeenCalled();
  });
  // The frame is held before the old player is stopped, and the new one lets it go.
  heldBeforeStopOf('main');
  expect(holding(previewSeek.mock.contexts[0])).toBe(true);

  // The release goes back to the quality wanted: another change of player, held the same way.
  hold.mockClear();
  stop.mockClear();
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: MID_Y - 120 });
  await waitFor(() => {
    expect(streamOf(seek.mock.contexts.at(-1))).toBe('main');
  });
  heldBeforeStopOf('sub');
  expect(holding(seek.mock.contexts.at(-1))).toBe(true);
});

test('a drag that is cancelled puts the picture back where it was, and writes nothing to the address', async () => {
  const previewSeek = vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const at = NOW - 30 * MINUTE;
  await openAt(at);
  const played = seek.mock.calls.length;

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: MID_Y });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: MID_Y - 120 });
  await waitFor(() => {
    expect(previewSeek).toHaveBeenCalled();
  });
  fireEvent.pointerCancel(slider(), { pointerId: 1, pointerType: 'touch' });

  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(played + 1);
  });
  expect(seek).toHaveBeenLastCalledWith(at);
  expect(atIn(window.location.hash)).toBe(at);
  await waitFor(() => {
    expect(within(gate()).getByText(/^Playback · /)).toBeInTheDocument();
  });
});

test('dragging the handle from live puts the view in Playback with one step in the history, then previews, and the release seeks exactly', async () => {
  const previewSeek = vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  window.location.hash = '#/live/gate';
  renderRoute();
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  const steps = window.history.length;

  // The handle is at the top of the scale in live. Its first step plays that moment.
  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: 12 });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: 12 + 120 });
  await waitFor(() => {
    expect(window.location.hash).toMatch(/#\/live\/gate\?at=\d+$/);
  });
  expect(window.history.length).toBe(steps + 1);
  expect(within(gate()).getByText(/^Playback · /)).toBeInTheDocument();
  expect(previewSeek).not.toHaveBeenCalled();

  // The steps after it are previews, and write nothing to the address.
  const first = window.location.hash;
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: 12 + 300 });
  await waitFor(() => {
    expect(previewSeek).toHaveBeenCalled();
  });
  expect(window.location.hash).toBe(first);
  expect(within(gate()).getByText(/^Preview · /)).toBeInTheDocument();

  // The release seeks exactly: the address is replaced, not added to.
  const dragged = Number(slider().getAttribute('aria-valuenow'));
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: 12 + 300 });
  await waitFor(() => {
    expect(seek).toHaveBeenLastCalledWith(dragged);
  });
  expect(atIn(window.location.hash)).toBe(dragged);
  expect(window.history.length).toBe(steps + 1);

  // Back to live works as usual.
  fireEvent.click(screen.getByRole('button', { name: 'Back to live' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live/gate');
  });
});

test('a drag from live that is cancelled goes back to live', async () => {
  vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue();
  window.location.hash = '#/live/gate';
  renderRoute();
  await screen.findByRole('heading', { level: 2, name: 'Gate' });

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: 12 });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: 12 + 120 });
  await waitFor(() => {
    expect(window.location.hash).toMatch(/\?at=\d+$/);
  });
  fireEvent.pointerCancel(slider(), { pointerId: 1, pointerType: 'touch' });

  await waitFor(() => {
    expect(window.location.hash).toBe('#/live/gate');
  });
});
