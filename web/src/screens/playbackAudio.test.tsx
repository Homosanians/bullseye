import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useEffect, useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { FakeAudioSource } from '../audio/fakeAudioSource';
import { resetVolumeForTests } from '../audio/volume';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, keyframe } from '../video/fakes';
import { Live } from './Live';
import { audioAt, type PlaybackView, usePlayback } from './playback';
import { withoutFollow } from './withoutFollow';
import { ZoneClock } from './zoneClock';

/*
 * The speaker of the one-camera view in Playback: the sound of the footage under the
 * picture, on the mocked box, whose Gate keeps AAC in every other one-minute segment and whose
 * Yard keeps none. Muted playback asks for exactly today's files; with the sound on, the run
 * is fetched through the both-tracks view.
 */

/** How many recorded players the view has built. */
const players = vi.hoisted(() => ({ made: 0 }));
vi.mock('../video/recordedPlayer', async (original) => {
  const actual = await original<typeof import('../video/recordedPlayer')>();
  class CountedPlayer extends actual.RecordedPlayer {
    constructor(...args: ConstructorParameters<typeof actual.RecordedPlayer>) {
      super(...args);
      players.made += 1;
    }
  }
  return { ...actual, RecordedPlayer: CountedPlayer };
});

const NOW = Date.parse('2026-10-13T12:00:00Z');
const HOUR = 3_600_000;
const AT = NOW - 3 * HOUR;
const UTC = new ZoneClock('UTC');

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
  window.localStorage.clear();
  resetVolumeForTests();
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
  window.location.hash = '';
});

function box(type: string, ...parts: number[][]): number[] {
  const body = parts.flat();
  const size = body.length + 8;
  return [
    (size >>> 24) & 255,
    (size >>> 16) & 255,
    (size >>> 8) & 255,
    size & 255,
    ...Array.from(type, (letter) => letter.charCodeAt(0)),
    ...body,
  ];
}
const u32 = (value: number) => [
  (value >>> 24) & 255,
  (value >>> 16) & 255,
  (value >>> 8) & 255,
  value & 255,
];

/** The init of a both-tracks view: H.264 picture, then the sound's track. */
function bothTracksInit(): ArrayBuffer {
  return new Uint8Array([
    ...box('ftyp', [105, 115, 111, 54]),
    ...box(
      'moov',
      box(
        'trak',
        box('tkhd', u32(0), u32(0), u32(0), u32(1)),
        box(
          'mdia',
          box('mdhd', u32(0), u32(0), u32(0), u32(90_000), u32(0), u32(0)),
          box(
            'minf',
            box(
              'stbl',
              box(
                'stsd',
                u32(0),
                u32(1),
                box('avc1', new Array<number>(78).fill(0), box('avcC', [1, 0x64, 0, 0x1f, 0xff])),
              ),
            ),
          ),
        ),
      ),
      box(
        'trak',
        box('tkhd', u32(0), u32(0), u32(0), u32(2)),
        box('mdia', box('mdhd', u32(0), u32(0), u32(0), u32(16_000), u32(0), u32(0))),
      ),
    ),
  ]).buffer;
}

/** An init followed by one picture: a file the player reads its init from. */
function withPicture(init: ArrayBuffer): ArrayBuffer {
  return new Uint8Array([...new Uint8Array(init), ...new Uint8Array(keyframe())]).buffer;
}

/** A file that never comes, as in the other Playback tests: the player waits. */
const pending = () => new Promise<ArrayBuffer>(() => undefined);

function renderAt(
  camera: string,
  options: {
    supported?: (type: string) => boolean;
    answer?: (url: string) => Promise<ArrayBuffer>;
  } = {},
) {
  window.location.hash = `#/live/${camera}?at=${String(AT)}`;
  class Source extends FakeAudioSource {
    static isTypeSupported = options.supported ?? (() => true);
  }
  vi.stubGlobal('MediaSource', Source);
  const fetched: string[] = [];
  const fetchBytes = (url: string) => {
    fetched.push(url);
    return (options.answer ?? pending)(url);
  };
  render(
    <ApiContext
      value={createApiClient({ fetch: withoutFollow(createMockControlPlane(NOW).fetch) })}
    >
      <LiveSocketContext value={fakeSockets().create}>
        <FetchBytesContext value={fetchBytes}>
          <LiveRoute />
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  return { fetched };
}

test('playback of footage without audio shows no audio recorded', async () => {
  const { fetched } = renderAt('yard');
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Yard' });

  const speaker = await within(bar).findByRole('button', { name: 'Turn sound on' });
  expect(speaker).toBeDisabled();
  expect(speaker).toHaveAccessibleDescription('No audio recorded');
  expect(fetched.length).toBeGreaterThan(0);
  expect(fetched.some((url) => url.includes('tracks='))).toBe(false);
});

test('muted playback fetches no audio, and the sound on fetches the run with its sound', async () => {
  const { fetched } = renderAt('gate');
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  const speaker = await within(bar).findByRole('button', { name: 'Turn sound on' });
  await waitFor(() => {
    expect(fetched.length).toBeGreaterThan(0);
  });
  expect(fetched.some((url) => url.includes('tracks='))).toBe(false);

  await userEvent.click(speaker);

  await waitFor(() => {
    // The run's own format, never pass: Gate's segments without audio need a silent track too.
    expect(fetched.some((url) => url.includes('tracks=all&audio=aac'))).toBe(true);
  });
  await waitFor(() => {
    expect(fetched.some((url) => url.includes('audio=pass'))).toBe(false);
  });
  expect(within(bar).getByRole('button', { name: 'Turn sound off' })).toBeInTheDocument();
});

test('a recording this browser cannot play with its sound plays on muted and says why', async () => {
  renderAt('gate', {
    // Picture and sound each, but not the two in one buffer.
    supported: (type) => !type.includes(','),
    answer: (url) =>
      url.includes('tracks=') ? Promise.resolve(withPicture(bothTracksInit())) : pending(),
  });
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  await userEvent.click(await within(bar).findByRole('button', { name: 'Turn sound on' }));

  const speaker = await within(bar).findByRole('button', { name: 'Turn sound on' });
  await waitFor(() => {
    expect(speaker).toBeDisabled();
  });
  expect(speaker).toHaveAccessibleDescription('Sound unavailable in this browser');
});

test('a run whose sound is refused plays on muted in the same player, with no second one built', async () => {
  // The player owns the restart (`soundRefused`): the `setSound(null)` the failure brings to the
  // hook finds the sound already gone and builds no other player.
  const { fetched } = renderAt('gate', {
    supported: (type) => !type.includes(','),
    answer: (url) =>
      url.includes('tracks=') ? Promise.resolve(withPicture(bothTracksInit())) : pending(),
  });
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  await waitFor(() => {
    expect(fetched.length).toBeGreaterThan(0);
  });
  const before = players.made;
  await userEvent.click(await within(bar).findByRole('button', { name: 'Turn sound on' }));
  const speaker = await within(bar).findByRole('button', { name: 'Turn sound on' });
  await waitFor(() => {
    expect(speaker).toBeDisabled();
  });
  await waitFor(() => {
    expect(fetched.at(-1)).not.toContain('tracks=');
  });
  await new Promise((resolve) => setTimeout(resolve, 50));

  // One player for the sound; the muted run after the refusal is that same player.
  expect(players.made - before).toBe(1);
});

test('a sound the run was refused is not taken up again by the draw that comes before the tile has heard', async () => {
  // The tile gives its sound again at every draw, and hears of the refusal a moment later: the
  // draws in between still ask for the sound just refused.
  vi.stubGlobal(
    'MediaSource',
    class extends FakeAudioSource {
      static isTypeSupported = (type: string) => !type.includes(',');
    },
  );
  const api = createApiClient({ fetch: withoutFollow(createMockControlPlane(NOW).fetch) });
  const gate = (await api.listDevices()).find((device) => device.id === 'gate') ?? null;
  const fetched: string[] = [];
  const fetchBytes = (url: string) => {
    fetched.push(url);
    return url.includes('tracks=') ? Promise.resolve(withPicture(bothTracksInit())) : pending();
  };
  const held: { view: PlaybackView | null } = { view: null };
  const noCoverage = () => null;
  const noAddress = () => undefined;
  function Player() {
    const { view, videoRef } = usePlayback({
      device: gate,
      at: AT,
      wanted: 'main',
      coverage: noCoverage,
      clock: UTC,
      onAddress: noAddress,
    });
    useEffect(() => {
      held.view = view;
    });
    return <video muted ref={videoRef} />;
  }
  render(
    <ApiContext value={api}>
      <FetchBytesContext value={fetchBytes}>
        <Player />
      </FetchBytesContext>
    </ApiContext>,
  );
  await waitFor(() => {
    expect(fetched.length).toBeGreaterThan(0);
  });
  const before = players.made;
  const asked = { audio: 'aac@16000/1', mime: 'audio/mp4; codecs="mp4a.40.2"' };
  const onFailed = vi.fn(() => {
    held.view?.setSound?.({ ...asked, onFailed });
    held.view?.setSound?.(null);
  });
  act(() => {
    held.view?.setSound?.({ ...asked, onFailed });
  });

  await waitFor(() => {
    expect(onFailed).toHaveBeenCalled();
  });
  await waitFor(() => {
    expect(fetched.at(-1)).not.toContain('tracks=');
  });
  expect(onFailed).toHaveBeenCalledTimes(1);
  expect(players.made - before).toBe(1);

  // Asked for anew, after the tile let it go, it is tried again.
  act(() => {
    held.view?.setSound?.({ ...asked, onFailed });
  });
  expect(players.made - before).toBe(2);
});

test('the audio at the picture is the first that can be heard from its segment on', () => {
  const at = (minute: number) => new Date(AT + minute * 60_000).toISOString();
  const aac = { codec: 'mp4a.40.2', sampleRate: 16_000, channels: 1, expired: false };
  const segments = [
    { start: at(0), durationMs: 60_000, sizeBytes: 1, open: false, audio: null },
    {
      start: at(1),
      durationMs: 60_000,
      sizeBytes: 1,
      open: false,
      audio: { ...aac, expired: true },
    },
    { start: at(2), durationMs: 60_000, sizeBytes: 1, open: false, audio: aac },
  ];
  expect(audioAt(segments, AT + 30_000)).toEqual(aac);
  expect(audioAt(segments.slice(0, 2), AT + 30_000)).toBeNull();
  expect(audioAt(segments, AT + 10 * 60_000)).toBeUndefined();
});
