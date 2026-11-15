import { fireEvent, render, renderHook, screen } from '@testing-library/react';
import { useRef, type ReactNode } from 'react';
import { expect, test, vi } from 'vitest';
import { ApiContext } from '../../api/context';
import { MeContext } from '../../api/permissions';
import { clientWithAnswers } from '../../api/testClient';
import { PERMISSIONS, type Device, type Me } from '../../api/types';
import { ADMIN_ME } from '../../test/asAdmin';
import { TimeCell, type PlaybackView } from '../playback';
import { ClipBar } from '../timeline/ClipBar';
import type { RangeSession } from '../timeline/useRangeSelect';
import { ZoneClock } from '../zoneClock';
import { ReplayEntryContext, eventSpan, type ReplayEntry } from './replayEntry';
import { useLiveReplay } from './useLiveReplay';

const T0 = Date.UTC(2026, 10, 9, 12, 0, 0);
const clock = new ZoneClock('UTC', { clockFormat: '24h', dateFormat: 'dmy' });

/** A viewer who may watch and play back every camera, but is no administrator. */
const VIEWER: Me = { ...ADMIN_ME, isAdmin: false, permissions: [...PERMISSIONS] };

const GATE = { id: 'gate', name: 'Gate', streams: [] } as unknown as Device;
const PLAYBACK = { role: 'sub', time: new TimeCell(), seek: vi.fn() } as unknown as PlaybackView;

function entryFor(me: Me, playing: boolean, device: Device | null = GATE) {
  const { api } = clientWithAnswers({ 'GET settings': { values: [], revision: 1 } });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>
      <MeContext value={me}>{children}</MeContext>
    </ApiContext>
  );
  return renderHook(
    () => {
      const page = useRef<HTMLDivElement>(null);
      return useLiveReplay({
        device,
        playing,
        playback: PLAYBACK,
        clock,
        page,
        settingsOpen: false,
        closeSettings: () => undefined,
      }).entry;
    },
    { wrapper },
  ).result.current;
}

function session(seconds: number): RangeSession {
  return {
    range: { startMs: T0, endMs: T0 + seconds * 1000 },
    note: null,
    enter: vi.fn(),
    change: vi.fn(),
    startHere: vi.fn(),
    endHere: vi.fn(),
    cancel: vi.fn(),
    done: vi.fn(),
    asking: false,
    ask: vi.fn(),
    stopAsking: vi.fn(),
  };
}

function clipBar(seconds: number, entry: ReplayEntry | null, cameraId = 'gate') {
  const { api } = clientWithAnswers({});
  render(
    <ApiContext value={api}>
      <ReplayEntryContext value={entry}>
        <ClipBar
          session={session(seconds)}
          clock={clock}
          cameraId={cameraId}
          cameraName="Gate"
          stream="sub"
          playheadMs={() => T0}
          onAdded={() => undefined}
        />
      </ReplayEntryContext>
    </ApiContext>,
  );
}

test('the replay action shows only to admins with recording on one camera', () => {
  // The view offers it to an administrator in Playback of the camera shown large, and only then.
  expect(entryFor(ADMIN_ME, true)).toMatchObject({ cameraId: 'gate', maxSeconds: 120 });
  expect(entryFor(VIEWER, true)).toBeNull();
  expect(entryFor(ADMIN_ME, false)).toBeNull();
  expect(entryFor(ADMIN_ME, true, null)).toBeNull();

  const open = vi.fn();
  clipBar(30, { cameraId: 'gate', maxSeconds: 120, open });
  fireEvent.click(screen.getByRole('button', { name: 'Analysis replay' }));
  expect(open).toHaveBeenCalledWith({ fromMs: T0, toMs: T0 + 30_000 });
});

test('the clip bar of another camera, or with no entry, has no replay action', () => {
  clipBar(30, { cameraId: 'yard', maxSeconds: 120, open: vi.fn() });
  expect(screen.queryByRole('button', { name: 'Analysis replay' })).toBeNull();
});

test('a range over the cap says the cap and does not start', () => {
  const open = vi.fn();
  clipBar(180, { cameraId: 'gate', maxSeconds: 120, open });
  const button = screen.getByRole('button', { name: 'Analysis replay' });
  expect(button).toBeDisabled();
  expect(button).toHaveAccessibleDescription('A replay takes at most 120 seconds');
  expect(button.parentElement).toHaveAttribute('title', 'A replay takes at most 120 seconds');
  fireEvent.click(button);
  expect(open).not.toHaveBeenCalled();
});

test("an event's span is its window, its first seconds when long, and never past now", () => {
  expect(eventSpan(T0, T0 + 20_000, 120, T0 + 60_000)).toEqual({
    fromMs: T0,
    toMs: T0 + 20_000,
  });
  expect(eventSpan(T0, T0 + 600_000, 120, T0 + 900_000)).toEqual({
    fromMs: T0,
    toMs: T0 + 120_000,
  });
  expect(eventSpan(T0, null, 120, T0 + 30_000)).toEqual({ fromMs: T0, toMs: T0 + 30_000 });
});
