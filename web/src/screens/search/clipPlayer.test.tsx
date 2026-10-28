import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi, type MockInstance } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { DeviceStream, StreamRole } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { RecordedPlayer } from '../../video/recordedPlayer';
import { FILL_WORDS } from '../holeFill';
import { forgetRecordedChoices, recordedChoice } from '../recordedQuality';
import { ClipPlayer } from './QuickPlayer';

const FROM = Date.parse('2026-10-24T11:00:00Z');
const TO = FROM + 60_000;
/** Main has no footage from 20 s to 30 s into the window (a stall of the camera); sub is whole. */
const HOLE = { startMs: FROM + 20_000, endMs: FROM + 30_000 };

const iso = (ms: number) => new Date(ms).toISOString();

const STREAMS: DeviceStream[] = (['main', 'sub'] as const).map((role) => ({
  role,
  state: 'receiving',
  codec: 'avc1.64001F',
  width: role === 'main' ? 1920 : 640,
  height: role === 'main' ? 1080 : 360,
  frameRate: role === 'main' ? 20 : 10,
  gopSeconds: 2,
  bitrateKbps: role === 'main' ? 4000 : 500,
}));

let seek: MockInstance<RecordedPlayer['seek']>;

beforeEach(() => {
  forgetRecordedChoices();
  seek = vi.spyOn(RecordedPlayer.prototype, 'seek').mockResolvedValue(undefined);
  vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue(undefined);
  vi.spyOn(RecordedPlayer.prototype, 'stop').mockImplementation(() => undefined);
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});

function renderPlayer(options: { downloadStream?: StreamRole; span?: boolean } = {}) {
  const box = createMockControlPlane(FROM, {});
  const clips: URL[] = [];
  const covered = { asked: 0 };
  const fetch: Fetch = async (input, init) => {
    const url = new URL(input, 'http://box');
    if (url.pathname.endsWith('/coverage')) {
      covered.asked += 1;
      const coverage = {
        streams: [
          {
            role: 'main',
            ranges: [
              { start: iso(FROM - 60_000), end: iso(HOLE.startMs) },
              { start: iso(HOLE.endMs), end: iso(TO + 60_000) },
            ],
          },
          { role: 'sub', ranges: [{ start: iso(FROM - 60_000), end: iso(TO + 60_000) }] },
        ],
        drops: [],
      };
      return new Response(JSON.stringify(coverage), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      });
    }
    if (url.pathname.endsWith('/clip')) {
      clips.push(url);
      return new Response(new Uint8Array([0, 0, 0, 8]), {
        status: 200,
        headers: { 'Content-Disposition': 'attachment; filename="gate.mp4"' },
      });
    }
    return box.fetch(input, init);
  };
  const api = createApiClient({ fetch });
  const view = render(
    <ApiContext value={api}>
      <AsAdmin>
        <ClipPlayer
          playerKey="one"
          title="Gate"
          cameraId="gate"
          streams={STREAMS}
          window={{
            fromMs: FROM,
            toMs: TO,
            span: options.span === true ? { startMs: FROM + 5000, endMs: FROM + 15_000 } : null,
          }}
          access="play"
          startWords="Go to the clip's start"
          {...(options.downloadStream === undefined
            ? {}
            : { downloadStream: options.downloadStream })}
          tooLongWords="Too long."
          neighbours={{ noun: 'clip', onPrevious: null, onNext: null }}
          onClose={() => undefined}
        />
      </AsAdmin>
    </ApiContext>,
  );
  return { ...view, clips, covered, user: userEvent.setup() };
}

const quality = (name: string) =>
  within(screen.getByRole('radiogroup', { name: 'Picture quality' })).getByRole('radio', {
    name: name === 'HQ' ? 'High quality (main stream)' : 'Low quality (sub stream)',
  });

test('Auto plays high quality: HQ is chosen, from the window start, and the frame step is a main frame', async () => {
  renderPlayer();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledWith(FROM);
  });
  expect(quality('HQ')).toBeChecked();
  expect(screen.queryByRole('img', { name: FILL_WORDS })).toBeNull();

  const user = userEvent.setup();
  await user.click(screen.getByRole('button', { name: 'Next frame' }));
  // Main is measured at 20 frames a second: one frame is 50 ms.
  expect(seek).toHaveBeenLastCalledWith(FROM + 50);
});

test('over a hole of high quality the low quality plays, marked on the picture', async () => {
  const { user, covered } = renderPlayer();
  const slider = screen.getByRole('slider', { name: 'Position in the clip' });
  // The coverage has come: the holes of main are known.
  await waitFor(() => {
    expect(covered.asked).toBe(1);
  });
  await new Promise((resolve) => setTimeout(resolve, 0));
  slider.focus();
  await user.keyboard('{Shift>}{ArrowRight}{ArrowRight}{/Shift}{ArrowRight}{ArrowRight}');

  expect(await screen.findByRole('img', { name: FILL_WORDS })).toBeInTheDocument();
  // The quality wanted stays HQ: it comes back where main has footage.
  expect(quality('HQ')).toBeChecked();

  await user.keyboard('{Shift>}{ArrowRight}{/Shift}');
  await waitFor(() => {
    expect(screen.queryByRole('img', { name: FILL_WORDS })).toBeNull();
  });
});

test('the viewer picks LQ: it is remembered for the camera, as the Playback bar does', async () => {
  const { user } = renderPlayer();
  await user.click(quality('LQ'));
  expect(quality('LQ')).toBeChecked();
  expect(recordedChoice('gate')).toBe('sub');
});

test('Download asks for the window with no stream, which the server answers with main where it has footage', async () => {
  Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:clip'), revokeObjectURL: vi.fn() });
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  const { user, clips } = renderPlayer();

  await user.click(screen.getByRole('button', { name: 'Download clip' }));

  await waitFor(() => {
    expect(click).toHaveBeenCalled();
  });
  const url = clips.at(-1);
  expect(url?.pathname).toBe('/api/v1/devices/gate/clip');
  expect(url?.searchParams.get('stream')).toBeNull();
  expect(Date.parse(url?.searchParams.get('from') ?? '')).toBe(FROM);
  expect(Date.parse(url?.searchParams.get('to') ?? '')).toBe(TO);
});

test('a window with a span draws it, and the start button goes to the span; without one, to the window start', async () => {
  const first = renderPlayer({ span: true });
  expect(document.querySelector('[class*="scrubEvent"]')).not.toBeNull();
  await first.user.click(screen.getByRole('button', { name: "Go to the clip's start" }));
  expect(seek).toHaveBeenLastCalledWith(FROM + 5000);
  first.unmount();

  const second = renderPlayer();
  expect(document.querySelector('[class*="scrubEvent"]')).toBeNull();
  await second.user.click(screen.getByRole('button', { name: 'Next frame' }));
  await second.user.click(screen.getByRole('button', { name: "Go to the clip's start" }));
  expect(seek).toHaveBeenLastCalledWith(FROM);
});
