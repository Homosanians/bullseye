import { useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { useApi } from '../api/context';
import { sessionLost } from '../api/sessionLost';
import {
  COVERAGE_MAX_RANGE_MS,
  type Coverage,
  type Device,
  type Drop,
  type StreamRole,
} from '../api/types';
import { Button } from '../components/Button';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import { Status } from '../components/Status';
import { codecName } from '../video/codecs';
import { FetchBytesContext } from '../video/context';
import { around, subtract, toSpans, type Span } from '../video/playbackSchedule';
import { RecordedPlayer, type PlaybackNote, type PlaybackState } from '../video/recordedPlayer';
import { areaHref, type ScreenProps } from './areas';
import { describeError } from './errors';
import { LiveTile } from './LiveTile';
import { nextFootageOf, type LoadedCoverage } from './nextFootage';
import styles from './screens.module.css';
import { TimelineBar } from './TimelineBar';
import { causesIn, QUALITY_WORDS } from './timelineWords';
import { clampView, panView, showing, zoomView, type View } from './timelineView';
import { ZoneClock } from './zoneClock';

const SECOND = 1000;
const HOUR = 3_600_000;
const DAY = 24 * HOUR;
/** A click this close to now, or later, shows the live picture. */
export const LIVE_EDGE_MS = 15 * SECOND;
/** A camera whose footage reaches this close to now is recording now. */
const RECORDING_NOW_MS = 90 * SECOND;
/** The coverage of the view is asked for this long after the view stops moving. */
const COVERAGE_DELAY_MS = 200;
/** What tests may change: the wait before coverage is asked for (0 in tests, so no timer is involved). */
export const timelineTiming = { coverageDelayMs: COVERAGE_DELAY_MS };
/** A hidden tab keeps its recording this long before it lets go of it. */
export const HIDDEN_RELEASE_MS = 2000;
/** The first moment the API takes. */
const EARLIEST_MS = Date.UTC(2000, 0, 1);

type Mode = 'live' | 'recording';

interface Message {
  text: string;
  /** Play from here, offered as a button. */
  offer?: { atMs: number; role: StreamRole; label: string };
  live?: boolean;
  /** True when the message stands for the playback state (a click where nothing plays). */
  replaces?: boolean;
}

const OTHER: Record<StreamRole, StreamRole> = { sub: 'main', main: 'sub' };

/** The states in which there is a picture to pause or play. */
const PAUSABLE = new Set<PlaybackState>(['playing', 'paused', 'caughtUp', 'loading', 'ended']);

function playbackText(state: PlaybackState, detail: string | undefined, mode: Mode): string {
  if (mode === 'live') return 'Click the timeline to play a recording.';
  switch (state) {
    case 'idle':
      return 'Click the timeline to play a recording.';
    case 'loading':
      return 'Loading the recording…';
    case 'playing':
      return 'Playing the recording.';
    case 'paused':
      return 'Paused.';
    case 'caughtUp':
      return 'Caught up with the recording: waiting for more.';
    case 'nothing':
      return 'There is no footage after that moment.';
    case 'ended':
      return 'The recording ends here.';
    case 'unsupported':
      return detail?.includes('.')
        ? `This device cannot play this camera's video (${codecName(detail)}).`
        : 'This browser cannot play video here.';
    case 'failed':
      return detail ?? 'The recording could not be played.';
  }
}

/** Where footage of each quality exists, from an answer of the API. */
function spansOf(coverage: Coverage | null): Record<StreamRole, Span[]> {
  const of = (role: StreamRole) =>
    toSpans(coverage?.streams.find((stream) => stream.role === role)?.ranges ?? []);
  return { sub: of('sub'), main: of('main') };
}

/** How much of a stretch the drops cover: none, part or all of it. */
function lostShare(drops: readonly Drop[], fromMs: number, toMs: number): 'none' | 'part' | 'all' {
  const lost = toSpans(drops).filter((span) => span.endMs > fromMs && span.startMs < toMs);
  if (lost.length === 0) return 'none';
  const rest = subtract([{ startMs: fromMs, endMs: toMs }], lost);
  return rest.reduce((sum, span) => sum + span.endMs - span.startMs, 0) < SECOND ? 'all' : 'part';
}

/**
 * The camera view: the live picture, or a recording from the moment picked, over a timeline of
 * the camera's footage in the browser's time zone. Route `#/timeline/<deviceId>`; without an id,
 * the first camera.
 */
export function Timeline({ path }: ScreenProps) {
  const api = useApi();
  const fetchBytes = useContext(FetchBytesContext);
  const clock = useMemo(() => new ZoneClock(), []);
  const video = useRef<HTMLVideoElement>(null);
  const [devices, setDevices] = useState<Device[] | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [quality, setQuality] = useState<StreamRole>('sub');
  const [view, setView] = useState<View>(() => {
    const now = Date.now();
    return { fromMs: now - DAY, toMs: now };
  });
  const [coverage, setCoverage] = useState<LoadedCoverage | null>(null);
  const [coverageFailed, setCoverageFailed] = useState<string | null>(null);
  const [coverageAttempt, setCoverageAttempt] = useState(0);
  const [mode, setMode] = useState<Mode>('live');
  const [playback, setPlayback] = useState<{ state: PlaybackState; detail?: string }>({
    state: 'idle',
  });
  const [message, setMessage] = useState<Message | null>(null);
  const [cursor, setCursor] = useState<number | undefined>(undefined);
  const [paused, setPaused] = useState(false);
  /** The moment last picked: what the slider tells a screen reader, which the playing cursor does not change. */
  const [picked, setPicked] = useState<number | undefined>(undefined);
  // Now, as the page draws it: the future on the bar, the last day one can pick.
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = setInterval(() => {
      setNow(Date.now());
    }, 30_000);
    return () => {
      clearInterval(timer);
    };
  }, []);

  useEffect(() => {
    let current = true;
    api.listDevices().then(
      (list) => {
        if (current) setDevices(list);
      },
      (error: unknown) => {
        if (current) setFailure(describeError(error).title);
      },
    );
    return () => {
      current = false;
    };
  }, [api]);

  const wanted = decodeURIComponent(path.split('/')[0] ?? '');
  const device =
    devices?.find((candidate) => candidate.id === wanted) ??
    (wanted === '' ? devices?.[0] : undefined);
  const deviceId = device?.id;
  // Another camera: what was playing or said was about the one before. The same screen stays
  // mounted when only the address changes, so its state is set back here.
  const [shownDevice, setShownDevice] = useState(deviceId);
  if (shownDevice !== deviceId) {
    setShownDevice(deviceId);
    setMode('live');
    setPlayback({ state: 'idle' });
    setMessage(null);
    setCursor(undefined);
    setPicked(undefined);
    setPaused(false);
  }
  const streams = device?.streams;
  const roles = useMemo(() => streams?.map((stream) => stream.role) ?? [], [streams]);
  // A camera with one stream has only "main": it is both qualities.
  const preferred: StreamRole = roles.includes(quality) ? quality : (roles[0] ?? 'main');
  const latest = useCallback(() => clock.day(Date.now()).toMs, [clock]);

  // The footage of the stretch shown, asked for once the view stops moving.
  useEffect(() => {
    if (deviceId === undefined) return;
    let current = true;
    const timer = setTimeout(() => {
      api
        .getCoverage(deviceId, {
          from: new Date(view.fromMs).toISOString(),
          to: new Date(view.toMs).toISOString(),
        })
        .then(
          (value) => {
            if (!current) return;
            setCoverage({ deviceId, fromMs: view.fromMs, toMs: view.toMs, value });
            setCoverageFailed(null);
          },
          (error: unknown) => {
            if (current) setCoverageFailed(describeError(error).title);
          },
        );
    }, timelineTiming.coverageDelayMs);
    return () => {
      current = false;
      clearTimeout(timer);
    };
  }, [api, deviceId, view.fromMs, view.toMs, coverageAttempt]);

  const shown = coverage !== null && coverage.deviceId === deviceId ? coverage.value : null;
  const loaded = useRef<LoadedCoverage | null>(null);
  useEffect(() => {
    loaded.current = coverage;
  }, [coverage]);
  const spans = useMemo(() => spansOf(shown), [shown]);
  const drops = useMemo(() => shown?.drops ?? [], [shown]);

  // One player per camera and quality, made when something is played.
  const player = useRef<{ role: StreamRole; player: RecordedPlayer } | null>(null);
  // Every pick, play and return to live counts here: an answer that comes back for an earlier
  // one is dropped, so the last thing the viewer did wins.
  const picks = useRef(0);
  const [playerRole, setPlayerRole] = useState<StreamRole | null>(null);
  const stopPlayer = useCallback(() => {
    player.current?.player.stop();
    player.current = null;
    setPlayerRole(null);
  }, []);
  useEffect(() => {
    // An answer still on its way for the camera before is not for this one.
    picks.current += 1;
    return stopPlayer;
  }, [deviceId, stopPlayer]);

  // Words for what the player says beside its state.
  const noteText = useCallback(
    (note: PlaybackNote, role: StreamRole): string => {
      const roleDrops = drops.filter((drop) => drop.role === role);
      if (note.kind === 'removed') {
        return `The recording from ${clock.clock(note.fromMs)} to ${clock.clock(note.toMs)} was removed by retention after the timeline was drawn: skipped to the next footage.`;
      }
      if (note.kind === 'later') {
        return `No footage at ${clock.clock(note.askedMs)}: playing from ${clock.clock(note.atMs)}.`;
      }
      const causes = causesIn(roleDrops, note.fromMs, note.toMs);
      const why =
        causes.length > 0 ? `footage was lost: ${causes.join('; ')}` : 'nothing was recorded';
      return `Skipped ${clock.clock(note.fromMs)} to ${clock.clock(note.toMs)}: ${why}.`;
    },
    [clock, drops],
  );
  const noteRef = useRef(noteText);
  useEffect(() => {
    noteRef.current = noteText;
  }, [noteText]);

  const playerFor = useCallback(
    (role: StreamRole, element: HTMLVideoElement): RecordedPlayer => {
      if (player.current?.role === role) return player.current.player;
      stopPlayer();
      if (deviceId === undefined) throw new Error('No camera to play');
      const made = new RecordedPlayer({
        video: element,
        segments: (fromMs, toMs) =>
          api.listSegments(deviceId, {
            stream: role,
            from: new Date(fromMs).toISOString(),
            to: new Date(toMs).toISOString(),
          }),
        nextFootage: nextFootageOf(api, deviceId, role, () => loaded.current),
        url: (segment) => api.segmentUrl(deviceId, role, segment.start),
        fetchBytes,
        onState: (state, detail) => {
          if (player.current?.player !== made) return;
          setPlayback({ state, detail });
          setPaused(state === 'paused');
        },
        onTime: (timeMs) => {
          if (player.current?.player === made) setCursor(timeMs);
        },
        onNote: (note) => {
          if (player.current?.player !== made) return;
          setMessage({ text: noteRef.current(note, role) });
        },
        onSessionLost: () => {
          sessionLost.raise();
        },
      });
      player.current = { role, player: made };
      setPlayerRole(role);
      return made;
    },
    [api, deviceId, fetchBytes, stopPlayer],
  );

  const play = useCallback(
    (timeMs: number, role: StreamRole, note?: string) => {
      const element = video.current;
      if (!element) return;
      picks.current += 1;
      setMode('recording');
      setMessage(note ? { text: note } : null);
      setCursor(timeMs);
      setPicked(timeMs);
      void playerFor(role, element).seek(timeMs);
    },
    [playerFor],
  );

  const goLive = useCallback(
    (text?: string) => {
      picks.current += 1;
      setPicked(undefined);
      stopPlayer();
      setMode('live');
      setPlayback({ state: 'idle' });
      setCursor(undefined);
      setMessage(text ? { text } : null);
    },
    [stopPlayer],
  );

  // A tab that is hidden lets go of the recording, and plays on when it is shown again.
  useEffect(() => {
    let timer: ReturnType<typeof setTimeout> | null = null;
    const onChange = () => {
      if (timer !== null) clearTimeout(timer);
      timer = null;
      if (document.visibilityState === 'hidden') {
        timer = setTimeout(() => {
          player.current?.player.suspend();
        }, HIDDEN_RELEASE_MS);
      } else {
        player.current?.player.wake();
      }
    };
    document.addEventListener('visibilitychange', onChange);
    return () => {
      document.removeEventListener('visibilitychange', onChange);
      if (timer !== null) clearTimeout(timer);
    };
  }, []);

  /** What to do with a moment where the view's coverage has no footage: look wider, and say. */
  const explainGap = useCallback(
    async (timeMs: number, role: StreamRole) => {
      if (deviceId === undefined) return;
      const pickNumber = picks.current;
      const now = Date.now();
      const ask = (fromMs: number, toMs: number) =>
        api.getCoverage(deviceId, {
          from: new Date(fromMs).toISOString(),
          to: new Date(toMs).toISOString(),
        });
      let answer: Coverage;
      let here: ReturnType<typeof around>;
      let drops: Drop[];
      // False when the drops in hand do not span the gap: no cause is told then.
      let dropsSpanGap = true;
      try {
        // A day either side first. An end of the gap that is not inside it is found by one
        // search of the box's index each way, however far it is.
        const nearFrom = Math.max(timeMs - DAY, EARLIEST_MS);
        const nearTo = Math.min(timeMs + DAY, now);
        answer = await ask(nearFrom, Math.max(nearTo, nearFrom + SECOND));
        here = around(spansOf(answer)[role], timeMs);
        drops = answer.drops;
        // The other quality playing here needs no more.
        const otherPlays =
          roles.includes(OTHER[role]) && around(spansOf(answer)[OTHER[role]], timeMs).inside;
        if (!here.inside && !otherPlays && pickNumber === picks.current) {
          const [before, after] = await Promise.all([
            here.previousEndMs === null && nearFrom > EARLIEST_MS
              ? api.previousFootage(deviceId, {
                  stream: role,
                  before: new Date(timeMs).toISOString(),
                })
              : null,
            here.nextStartMs === null && nearTo < now
              ? api.nextFootage(deviceId, { stream: role, after: new Date(timeMs).toISOString() })
              : null,
          ]);
          const previousEndMs =
            before === null ? here.previousEndMs : (toSpans(before).at(-1)?.endMs ?? null);
          const nextStartMs =
            after === null ? here.nextStartMs : (toSpans(after)[0]?.startMs ?? null);
          here = { inside: false, previousEndMs, nextStartMs };
          // The drops of a gap wider than the day either side, when coverage can answer for it;
          // a longer gap is said to be missing, without a cause the drops in hand cannot tell.
          if (
            (before !== null || after !== null) &&
            previousEndMs !== null &&
            nextStartMs !== null &&
            pickNumber === picks.current
          ) {
            if (nextStartMs - previousEndMs <= COVERAGE_MAX_RANGE_MS) {
              drops = (await ask(previousEndMs, nextStartMs)).drops;
            } else {
              dropsSpanGap = false;
            }
          }
        }
      } catch (error) {
        if (pickNumber === picks.current) {
          setMessage({ text: describeError(error).title, replaces: true });
        }
        return;
      }
      // The viewer did something else meanwhile.
      if (pickNumber !== picks.current) return;
      const there = around(spansOf(answer)[OTHER[role]], timeMs);
      if (here.inside) {
        play(timeMs, role);
        return;
      }
      if (there.inside && roles.includes(OTHER[role])) {
        play(
          timeMs,
          OTHER[role],
          `Only ${QUALITY_WORDS[OTHER[role]]} quality is kept for this moment.`,
        );
        return;
      }
      const at = clock.clock(timeMs);
      // Only read where no footage comes after the moment: the footage before it is the newest.
      const recordingNow = (here.previousEndMs ?? 0) >= now - RECORDING_NOW_MS;
      const offer = (atMs: number) => ({
        atMs,
        role,
        // The time alone on the day picked; the whole date when the footage is on another.
        label: `Play from ${
          clock.dateValue(atMs) === clock.dateValue(timeMs) ? clock.clock(atMs) : clock.full(atMs)
        }`,
      });
      if (here.previousEndMs === null && here.nextStartMs !== null) {
        setMessage({
          text: `No footage is kept from before ${clock.full(here.nextStartMs)}.`,
          offer: offer(here.nextStartMs),
          replaces: true,
        });
        return;
      }
      if (here.previousEndMs === null) {
        setMessage({ text: 'There is no footage of this camera yet.', replaces: true });
        return;
      }
      if (here.nextStartMs === null) {
        setMessage({
          text: `There is no footage after ${clock.full(here.previousEndMs)}.`,
          live: recordingNow,
          replaces: true,
        });
        return;
      }
      if (!dropsSpanGap) {
        setMessage({
          text: `No footage at ${at}. Footage from ${clock.full(here.previousEndMs)} to ${clock.full(here.nextStartMs)} is missing.`,
          offer: offer(here.nextStartMs),
          replaces: true,
        });
        return;
      }
      const from = clock.clock(here.previousEndMs);
      const to = clock.clock(here.nextStartMs);
      const roleDrops = drops.filter((drop) => drop.role === role);
      const share = lostShare(roleDrops, here.previousEndMs, here.nextStartMs);
      const causes = causesIn(roleDrops, here.previousEndMs, here.nextStartMs).join('; ');
      const why =
        share === 'all'
          ? `Footage from ${from} to ${to} was lost: ${causes}.`
          : share === 'part'
            ? `Footage from ${from} to ${to} is missing. Part of it was lost (${causes}); for the rest nothing was recorded.`
            : `Nothing was recorded from ${from} to ${to}: the camera was away or not recording.`;
      setMessage({
        text: `No footage at ${at}. ${why}`,
        offer: offer(here.nextStartMs),
        replaces: true,
      });
    },
    [api, clock, deviceId, play, roles],
  );

  const pick = useCallback(
    (timeMs: number) => {
      const now = Date.now();
      setView((last) => showing(last, timeMs, latest()));
      if (timeMs >= now - LIVE_EDGE_MS) {
        goLive('Showing the live picture.');
        return;
      }
      const role = preferred;
      if (around(spans[role], timeMs).inside) {
        play(timeMs, role);
        return;
      }
      const other = OTHER[role];
      if (roles.includes(other) && around(spans[other], timeMs).inside) {
        play(timeMs, other, `Only ${QUALITY_WORDS[other]} quality is kept for this moment.`);
        return;
      }
      // Nothing here: hold the picture, and say what is missing and why.
      picks.current += 1;
      player.current?.player.hold();
      setCursor(timeMs);
      setPicked(timeMs);
      setMessage({ text: `Looking for footage near ${clock.clock(timeMs)}…`, replaces: true });
      void explainGap(timeMs, role);
    },
    [clock, explainGap, goLive, latest, play, preferred, roles, spans],
  );

  if (failure !== null) {
    return (
      <div className={styles.page}>
        <p role="alert" className={`${styles.message} ${styles.messageError}`}>
          {failure}
        </p>
      </div>
    );
  }
  if (devices === null) {
    return (
      <div className={styles.page}>
        <Status className={styles.message}>Loading…</Status>
      </div>
    );
  }
  if (!device) {
    return (
      <div className={styles.page}>
        <p role="alert" className={`${styles.message} ${styles.messageError}`}>
          {wanted === '' ? 'No camera is added yet.' : `There is no camera “${wanted}”.`}
        </p>
      </div>
    );
  }

  const playingRole = playerRole ?? preferred;
  const recording = mode === 'recording';
  const status =
    message?.replaces === true
      ? message.text
      : [playbackText(playback.state, playback.detail, mode), message?.text]
          .filter(Boolean)
          .join(' ');
  const live = device.streams.find((stream) => stream.role === preferred);
  const describeMoment = (timeMs: number): string | null => {
    if (timeMs > now) return 'in the future';
    if (around(spans[preferred], timeMs).inside) return null;
    const lost = drops.filter(
      (drop) =>
        drop.role === preferred &&
        Date.parse(drop.start) <= timeMs &&
        Date.parse(drop.end) > timeMs,
    );
    const [first] = lost;
    if (first) return `footage lost: ${causesIn([first], timeMs, timeMs + 1).join('')}`;
    return 'not recorded';
  };
  const zoom = (factor: number, anchorMs?: number) => {
    setView((last) =>
      // Around the playhead, or else around now when it is in view: the newest footage stays.
      zoomView(last, factor, anchorMs ?? cursor ?? Math.min(now, last.toMs), latest()),
    );
  };
  const pan = (deltaMs: number) => {
    setView((last) => panView(last, deltaMs, latest()));
  };
  const span = view.toMs - view.fromMs;

  return (
    <div className={styles.page}>
      <div className={styles.toolbar}>
        <Select
          label="Camera"
          hideLabel
          options={devices.map((candidate) => ({ value: candidate.id, label: candidate.name }))}
          value={device.id}
          onChange={(event) => {
            window.location.hash = `${areaHref('timeline')}/${encodeURIComponent(event.target.value)}`;
          }}
        />
        {roles.length > 1 && (
          <div className={styles.toolbarEnd}>
            <SegmentedControl
              label="Quality"
              options={[
                { value: 'sub', label: 'Standard' },
                { value: 'main', label: 'High quality' },
              ]}
              value={quality}
              onChange={(next) => {
                setQuality(next);
                const at = cursor ?? null;
                if (recording && at !== null) {
                  if (around(spans[next], at).inside) play(at, next);
                  else
                    setMessage({
                      text: `There is no ${QUALITY_WORDS[next]} quality footage at this moment; ${QUALITY_WORDS[playingRole]} quality plays on.`,
                    });
                }
              }}
            />
          </div>
        )}
      </div>
      <div className={styles.cameraView}>
        {/* Always mounted, so a click can start it; the live tile shows until a recording plays. */}
        <figure className={styles.tile} data-state="playing" hidden={!recording}>
          <video
            ref={video}
            className={styles.tileVideo}
            muted
            playsInline
            disableRemotePlayback
            aria-label={`Recording of ${device.name}`}
          />
          <figcaption className={styles.tileCaption}>
            <span className={styles.tileName}>{device.name}</span>
            <span>
              Recording, {QUALITY_WORDS[playingRole]} quality
              {cursor !== undefined && ` · ${clock.clock(cursor)}`}
            </span>
          </figcaption>
        </figure>
        {!recording && (
          <LiveTile
            deviceId={device.id}
            name={device.name}
            stream={preferred}
            codec={live?.codec}
            frameRate={live?.frameRate}
            offline={device.status === 'offline'}
          />
        )}
      </div>
      <div className={styles.timelineControls}>
        {recording && PAUSABLE.has(playback.state) && (
          <Button
            onClick={() => {
              const current = player.current?.player;
              if (!current) return;
              if (current.paused) current.resume();
              else current.pause();
            }}
          >
            {paused ? 'Play' : 'Pause'}
          </Button>
        )}
        {recording && (
          <Button
            onClick={() => {
              goLive();
            }}
          >
            Go live
          </Button>
        )}
        {message?.offer && (
          <Button
            variant="primary"
            onClick={() => {
              const offer = message.offer;
              if (offer) play(offer.atMs, offer.role);
            }}
          >
            {message.offer.label}
          </Button>
        )}
        {message?.live && !message.offer && (
          <Button
            onClick={() => {
              goLive();
            }}
          >
            Go live
          </Button>
        )}
      </div>
      <p role="status" aria-label="Playback" className={styles.message}>
        {status}
      </p>
      {coverageFailed !== null && (
        <div role="alert" className={`${styles.message} ${styles.messageError}`}>
          <span>The recordings could not be listed. {coverageFailed}.</span>
          <Button
            onClick={() => {
              setCoverageAttempt((count) => count + 1);
            }}
          >
            Try again
          </Button>
        </div>
      )}
      <div className={styles.timelineNav} role="group" aria-label="Timeline view">
        <Button
          aria-label="Earlier"
          onClick={() => {
            pan(-span / 2);
          }}
        >
          ‹ Earlier
        </Button>
        <Button
          aria-label="Zoom out"
          onClick={() => {
            zoom(2);
          }}
        >
          −
        </Button>
        <Button
          aria-label="Zoom in"
          onClick={() => {
            zoom(0.5);
          }}
        >
          +
        </Button>
        <Button
          aria-label="Later"
          onClick={() => {
            pan(span / 2);
          }}
        >
          Later ›
        </Button>
        <label className={styles.timelineDay}>
          <span>Day</span>
          <input
            type="date"
            value={clock.dateValue(Math.min(view.toMs - 1, now))}
            max={clock.dateValue(now)}
            onChange={(event) => {
              const day = clock.dayOfDateValue(event.target.value);
              if (day) setView(clampView(day, latest()));
            }}
          />
        </label>
        <Button
          onClick={() => {
            const now = Date.now();
            setView(clampView({ fromMs: now - span, toMs: now }, latest()));
          }}
        >
          Now
        </Button>
      </div>
      <TimelineBar
        label={`Recordings of ${device.name}`}
        fromMs={view.fromMs}
        toMs={view.toMs}
        coverage={shown?.streams.find((stream) => stream.role === preferred)?.ranges ?? []}
        otherCoverage={
          roles.includes(OTHER[preferred])
            ? subtract(spans[OTHER[preferred]], spans[preferred]).map((item) => ({
                start: new Date(item.startMs).toISOString(),
                end: new Date(item.endMs).toISOString(),
              }))
            : []
        }
        drops={drops.filter((drop) => drop.role === preferred)}
        cursorMs={cursor}
        valueMs={picked}
        nowMs={now}
        timeZone={clock.timeZone}
        describe={describeMoment}
        onPick={pick}
        onZoom={zoom}
        onPan={pan}
      />
      {shown === null && coverageFailed === null && (
        <Status className={styles.message}>Loading the timeline…</Status>
      )}
      <div className={styles.timelineLegend}>
        <span>
          <span aria-hidden="true" className={styles.legendCoverage} /> Recorded
        </span>
        <span>
          <span aria-hidden="true" className={styles.legendOther} /> Only{' '}
          {QUALITY_WORDS[OTHER[preferred]]} quality
        </span>
        <span>
          <span aria-hidden="true" className={styles.legendDrop} /> Lost (pick it to see why)
        </span>
        <span>
          <span aria-hidden="true" className={styles.legendNone} /> Not recorded
        </span>
        <span className={styles.timelineZone}>
          {cursor !== undefined ? `${clock.full(cursor)}. ` : ''}Times are in this browser’s time
          zone, {clock.timeZone}.
        </span>
      </div>
      <p className="sr-only">
        On the timeline, the arrow keys move by ten seconds, with Shift by a minute; Page Up and
        Page Down move by ten minutes; plus and minus zoom.
      </p>
    </div>
  );
}
