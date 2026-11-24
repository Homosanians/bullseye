import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { MOCK_REPLAY_ZONE, mockReplayMessages } from '../api/mockReplay';
import type { ReplayStarted, ReplayValues } from '../api/types';
import { TimeCell } from '../screens/playback';
import { ReplayLayerChips } from '../screens/replay/ReplayLayerChips';
import { ReplayOverlay, type ReplayZone } from '../screens/replay/ReplayOverlay';
import { ReplayPanel } from '../screens/replay/ReplayPanel';
import { ReplayStrip } from '../screens/replay/ReplayStrip';
import { summarize } from '../screens/replay/replaySummary';
import type { Replay } from '../screens/replay/useReplay';
import { ZoneClock } from '../screens/zoneClock';
import { DEFAULT_REPLAY_LAYERS, type ReplayLayers } from '../screens/replay/replayLayers';
import { ReplayTrace } from '../screens/replay/replayTrace';
import overlay from '../screens/replay/replayOverlay.module.css';
import { ChartTooltip } from '../components/ChartTooltip';
import { InfoTip } from '../components/InfoTip';
import { trackTip } from '../screens/replay/stripTips';
import { Callout } from '../components/Callout';
import { DoDont } from './DoDont';
import styles from './replaySpecimen.module.css';

/** The mock camera's replay: the canned 30 s trace (`mockReplay.ts`), read whole or its first seconds. */
const T0 = Date.UTC(2026, 10, 9, 12, 0, 0);
const VALUES: ReplayValues = {
  minScore: 0.5,
  minBoxHeight: 3,
  motionSensitivity: 50,
  rateFps: 5,
  labels: ['person', 'vehicle'],
  keepWeak: true,
};
const SPAN = { fromMs: T0, toMs: T0 + 30_000 };

function traceOf(seconds = Infinity): ReplayTrace {
  const trace = new ReplayTrace('sub', null);
  let batches = 0;
  for (const message of mockReplayMessages('replay-ds', T0, VALUES)) {
    if (!message.records || batches >= seconds) continue;
    batches += 1;
    trace.add(message.records, message.reachedMs);
  }
  return trace;
}

/** The mock's zones: "Dune", where track 1 walks, and an object mask over the street. */
const ZONES: ReplayZone[] = [
  {
    id: MOCK_REPLAY_ZONE,
    name: 'Dune',
    kind: 'zone',
    points: [
      { x: 0.42, y: 0.22 },
      { x: 0.66, y: 0.22 },
      { x: 0.7, y: 0.72 },
      { x: 0.4, y: 0.72 },
    ],
  },
  {
    id: 'zone-street',
    name: 'Street',
    kind: 'object_mask',
    points: [
      { x: 0.0, y: 0.0 },
      { x: 0.38, y: 0.0 },
      { x: 0.32, y: 0.2 },
      { x: 0.0, y: 0.24 },
    ],
  },
];

/** `InfoTip` `area`: the thing explained is the button (a dropped box on a replay's picture). */
export function InfoTipAreaSpecimen() {
  const place = { left: '30%', top: '30%', width: '25%', height: '40%' };
  return (
    <DoDont
      good={{
        example: (
          <div className={styles.small}>
            <div className={overlay.overlay}>
              <div className={overlay.dropped} style={place}>
                <span className={overlay.tag} aria-hidden="true">
                  Package 0.71
                </span>
                <InfoTip area about="Package" buttonLabel="Package 0.71">
                  A label this camera does not look for
                </InfoTip>
              </div>
            </div>
          </div>
        ),
        why: 'the box is the button: hover, a tap or Tab on it opens its reason; its name is the box, its reason the description.',
      }}
      bad={{
        example: (
          <div className={styles.small}>
            <div className={overlay.overlay}>
              <div className={overlay.dropped} style={place}>
                <span className={styles.cornerMark}>
                  <InfoTip about="Package 0.71">A label this camera does not look for</InfoTip>
                </span>
              </div>
            </div>
          </div>
        ),
        why: 'an (i) on the picture: one more mark over the video, a target smaller than the box it explains.',
      }}
    />
  );
}

/**
 * The analysis replay's overlay and strip on the mock camera's trace, 5 s in, every layer on
 * (weak detections too, which start off): a tap on the strip moves the frame shown.
 */
export function ReplaySpecimen() {
  const trace = useMemo(() => traceOf(), []);
  const half = useMemo(() => traceOf(12).series(), []);
  const series = trace.series();
  const [at, setAt] = useState(T0 + 5_000);
  const [layers, setLayers] = useState<ReplayLayers>({ ...DEFAULT_REPLAY_LAYERS, weak: true });
  const frame = trace.at(at, 'sub');
  const { t } = useTranslation('core');
  const track1 = series.tracks.find((track) => track.track === 1 && !track.weak);
  const tipContext = { t, clock: CLOCK, zones: ZONES };

  return (
    <>
      <div className={styles.replay}>
        <div className={styles.picture}>
          <ReplayOverlay frame={frame} layers={layers} zones={ZONES} tracks={series.tracks} />
        </div>
        <ReplayLayerChips layers={layers} onChange={setLayers} />
        <ReplayStrip
          series={series}
          span={SPAN}
          playheadMs={at}
          onSeek={setAt}
          weak={layers.weak}
        />
      </div>
      <DoDont
        good={{
          example: (
            <div className={styles.small}>
              <ReplayOverlay
                frame={trace.at(T0 + 5_000, 'sub')}
                layers={DEFAULT_REPLAY_LAYERS}
                zones={ZONES}
                tracks={series.tracks}
              />
            </div>
          ),
          why: 'a kept box in a solid line with its label and score; dropped boxes dashed and muted with theirs too, each reason on hover or a tap.',
        }}
        bad={{
          example: (
            <div className={styles.small}>
              <div className={overlay.overlay}>
                {[
                  {
                    left: '30%',
                    top: '75%',
                    width: '5%',
                    height: '5%',
                    words: 'label_not_looked_for',
                  },
                  { left: '50%', top: '80%', width: '2%', height: '2%', words: 'too_small 0.66' },
                  {
                    left: '70%',
                    top: '55%',
                    width: '25%',
                    height: '20%',
                    words: 'stationary 0.82',
                  },
                  { left: '60%', top: '30%', width: '8%', height: '30%', words: 'person 0.65' },
                ].map((box) => (
                  <div
                    key={box.words}
                    className={overlay.box}
                    style={{ left: box.left, top: box.top, width: box.width, height: box.height }}
                  >
                    <span className={overlay.tag}>{box.words}</span>
                  </div>
                ))}
              </div>
            </div>
          ),
          why: 'every box the same solid line with its code written on it: what was dropped looks kept, and the words are the box’s codes.',
        }}
      />
      <DoDont
        good={{
          example: (
            <div className={styles.small}>
              <ReplayOverlay
                frame={trace.at(T0 + 5_000, 'sub')}
                layers={{ ...DEFAULT_REPLAY_LAYERS, weak: true }}
                zones={ZONES}
                tracks={series.tracks}
              />
            </div>
          ),
          why: 'a weak detection dotted, a dropped box dashed, each with its label and score on its line in a tag edged like its box: the score is read at a glance, the reason on hover or a tap.',
        }}
        bad={{
          example: (
            <div className={styles.small}>
              <div className={overlay.overlay}>
                <div
                  className={overlay.weak}
                  style={{ left: '20%', top: '40%', width: '12%', height: '40%' }}
                >
                  <InfoTip area about="Person" buttonLabel="Person 0.30">
                    Started a new track
                  </InfoTip>
                </div>
              </div>
            </div>
          ),
          why: 'a weak box with its score hidden behind hover: the owner sees a box and cannot tell how sure it was without pointing at each one.',
        }}
      />
      <DoDont
        good={{
          example: (
            <div className={styles.strip}>
              <ReplayStrip
                series={half}
                span={SPAN}
                playheadMs={T0}
                onSeek={() => undefined}
                clock={CLOCK}
                zones={ZONES}
              />
            </div>
          ),
          why: 'the strip fills in as the batches come; that is the progress, the Replay button carries the wait.',
        }}
        bad={{
          example: (
            <div className={styles.strip}>
              <p className={styles.progress}>40% analysed, 12 of 30 seconds</p>
              <ReplayStrip series={half} span={SPAN} playheadMs={T0} onSeek={() => undefined} />
            </div>
          ),
          why: 'progress words over the strip: no loading text, ever.',
        }}
      />
      <DoDont
        good={{
          example: (
            <div className={styles.tipBox}>
              <span className={styles.tipBar} />
              {track1 && <ChartTooltip {...trackTip(track1, T0 + 6_000, tipContext)} />}
            </div>
          ),
          why: 'a track bar tells all it knows on hover, a tap, or Up and Down from the strip: label and number, best score and the score there, its times, confirmed or weak, reported, and the zones it entered.',
        }}
        bad={{
          example: (
            <div className={styles.tipBox}>
              <span className={styles.tipBar} />
            </div>
          ),
          why: 'a bar with no information on hover: the owner sees a track and cannot ask it anything.',
        }}
      />
    </>
  );
}

const STARTED: ReplayStarted = {
  replayId: 'replay-ds',
  stream: 'sub',
  offsetMs: null,
  notes: ['values_tried', 'model_tried'],
  settings: VALUES,
  model: 'yolo26s',
  liveModel: 'yolo26n',
};
const CLOCK = new ZoneClock('UTC', { clockFormat: '24h', dateFormat: 'dmy' });

/** A finished replay of the mock camera's 30 s, as `useReplay` holds it. */
function doneReplay(trace: ReplayTrace): Replay {
  return {
    state: 'done',
    busy: false,
    started: STARTED,
    info: { stream: 'sub', width: 640, height: 360, model: 'yolo-demo', modelVersion: '1' },
    end: { state: 'done', reason: '', fragmentsSkipped: 0 },
    error: null,
    partlyRead: false,
    trace,
    version: trace.version,
    start: () => undefined,
    cancel: () => undefined,
  };
}

/**
 * The analysis replay's panel (`ReplayPanel`) on the mock camera's finished replay, docked in a
 * box of its own; then the summary in sentences against a summary of codes.
 */
export function ReplayPanelSpecimen() {
  const { t } = useTranslation('core');
  const trace = useMemo(() => traceOf(), []);
  const replay = useMemo(() => doneReplay(trace), [trace]);
  const [time] = useState(() => {
    const cell = new TimeCell();
    cell.set(T0 + 5_000);
    return cell;
  });
  const [layers, setLayers] = useState<ReplayLayers>(DEFAULT_REPLAY_LAYERS);
  // The panel asks the server for its detectors (the replay's own model): the mock server answers.
  const api = useMemo(() => createApiClient({ fetch: createMockControlPlane(T0).fetch }), []);
  const sentences = summarize(trace, STARTED, t).slice(0, 4);
  return (
    <>
      <div className={styles.panelBox}>
        <ApiContext value={api}>
          <ReplayPanel
            span={SPAN}
            clock={CLOCK}
            replay={replay}
            playerStream="sub"
            spanStream="sub"
            time={time}
            onSeek={(ms) => {
              time.set(ms);
            }}
            layers={layers}
            onLayers={setLayers}
            sheet={false}
            onClose={() => undefined}
            zones={ZONES}
          />
        </ApiContext>
      </div>
      <DoDont
        good={{
          example: (
            <ul className={styles.sentences}>
              {sentences.map((sentence) => (
                <li key={sentence}>{sentence}</li>
              ))}
            </ul>
          ),
          why: 'the summary first, in sentences: what went to the detector, what it saw against Least score, and whether a track was confirmed.',
        }}
        bad={{
          example: (
            <ul className={styles.codes}>
              <li>detector 88</li>
              <li>unmatched_low 35</li>
              <li>too_small 35</li>
              <li>confirmed 3, reported 2</li>
            </ul>
          ),
          why: 'the box’s codes and counts: true, and no answer for the owner who asked why a person was missed.',
        }}
      />
      <DoDont
        good={{
          example: (
            <div>
              <p className={styles.spanLine}>00:03:12 to 00:04:09</p>
              <Callout tone="danger" className={styles.underSpan}>
                The analysis service did not start
              </Callout>
            </div>
          ),
          why: 'the failure sits --space-under-title under the span line, as content under a heading.',
        }}
        bad={{
          example: (
            <div>
              <p className={styles.spanLine}>00:03:12 to 00:04:09</p>
              <Callout tone="danger">The analysis service did not start</Callout>
            </div>
          ),
          why: 'the box touching the span line: the two read as one cramped block.',
        }}
      />
    </>
  );
}
