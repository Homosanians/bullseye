import type { TFunction } from 'i18next';
import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { ReplayRequest, ReplayValues } from '../../api/types';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { Collapsible } from '../../components/Collapsible';
import { NumberField } from '../../components/NumberField';
import { Select } from '../../components/Select';
import { SettingRow, SettingSubheading } from '../../components/SettingRow';
import { KeyValueList, SidePanel } from '../../components/SidePanel';
import { Switch } from '../../components/Switch';
import { useTime, type TimeCell } from '../playback';
import {
  DETECTION_LABELS,
  DETECTION_NUMBERS,
  DETECTOR_LABEL_CHOICES,
  LABELS_INFO,
  RATE_INFO,
} from '../settings/DetectionSettings';
import { Checklist } from '../settings/fields';
import { rangeWords } from '../timeline/ClipBar';
import { useNow } from '../useNow';
import type { ZoneClock } from '../zoneClock';
import { ReplayLayerChips } from './ReplayLayerChips';
import type { ReplayZone } from './ReplayOverlay';
import { ReplayStrip } from './ReplayStrip';
import type { ReplaySpan } from './replayEntry';
import type { ReplayLayers } from './replayLayers';
import { summarize } from './replaySummary';
import type { PlayerStream } from './replayTrace';
import { errorWords, noteWords, partlyReadWords, progressWords, streamWords } from './replayWords';
import type { Replay } from './useReplay';
import styles from './replayPanel.module.css';

/** The values "Try other values" sets, one field each, with the settings they stand for. */
type NumberKey = 'minScore' | 'minBoxHeight' | 'motionSensitivity' | 'rateFps';

const NUMBER_PATHS: Record<NumberKey, keyof typeof DETECTION_NUMBERS> = {
  minScore: 'detection.min_score',
  minBoxHeight: 'detection.min_box_height',
  motionSensitivity: 'detection.motion_sensitivity',
  rateFps: 'detection.rate_fps',
};

/** In the order of the camera's Detection group. */
const NUMBER_KEYS: readonly NumberKey[] = [
  'motionSensitivity',
  'rateFps',
  'minScore',
  'minBoxHeight',
];

/** What the person typed or ticked in "Try other values"; a field left alone is the camera's. */
interface Tried {
  numbers: Partial<Record<NumberKey, string>>;
  labels?: string[];
  keepWeak?: boolean;
  /** An installed detector to replay on; left alone, the live model. */
  model?: string;
}

const NOTHING_TRIED: Tried = { numbers: {} };

/** The known differences between a replay and what live analysis did. */
const KNOWN = [
  'droppedFrames',
  'settings',
  'model',
  'preroll',
  'stationary',
  'late',
  'stays',
  'ptz',
  'detectorFiltering',
  'wakeStart',
  'storedEnd',
] as const;

/** A number typed in a field, when it is one the camera's row could save. */
function numberIn(text: string, key: NumberKey): number | null {
  const field = DETECTION_NUMBERS[NUMBER_PATHS[key]];
  if (text.trim() === '') return null;
  const value = Number(text);
  // A whole-number field (rate, motion sensitivity) takes whole numbers only, as the box does.
  const whole = field.step !== 1 || Number.isInteger(value);
  return Number.isFinite(value) && whole && value >= field.min && value <= field.max ? value : null;
}

const iso = (ms: number) => new Date(ms).toISOString();

export interface ReplayPanelProps {
  /** The span asked for, in the player's time. */
  span: ReplaySpan;
  clock: ZoneClock;
  /** The camera's replay (`useReplay`): its state, its trace and its start. */
  replay: Replay;
  /** The stream the player shows now: the strip, its playhead and the notes are on its clock. */
  playerStream: PlayerStream;
  /** The stream the span was picked on: the span is on its clock, and Replay again sends it. */
  spanStream: PlayerStream;
  /** The picture's time, for the strip's playhead. */
  time: TimeCell;
  /** A tap or a key on the strip. */
  onSeek: (ms: number) => void;
  layers: ReplayLayers;
  onLayers: (layers: ReplayLayers) => void;
  /** A phone's camera view: a sheet under the picture. */
  sheet: boolean;
  onClose: () => void;
  /** The camera's zones, for the names of the zones a track entered (the strip's tooltips). */
  zones?: readonly ReplayZone[];
}

/**
 * The side panel of an analysis replay: the summary in words first (the owner's answer for a
 * non-technical reader), then the strip along the span, the overlay's layers, the stream used with
 * "Main stream at full size", the settings used, "Try other values" (the camera's own rows, never
 * saved), the notes and the known differences. "Replay again" at its foot waits while a replay
 * runs: the strip filling in is the progress (README rule 24).
 */
export function ReplayPanel({
  span,
  clock,
  replay,
  playerStream,
  spanStream,
  time,
  onSeek,
  layers,
  onLayers,
  sheet,
  onClose,
  zones,
}: ReplayPanelProps) {
  const { t } = useTranslation('core');
  const { trace, version, started } = replay;
  const playheadMs = useTime(time) ?? span.fromMs;
  const now = useNow(60_000);
  const [mainFull, setMainFull] = useState(false);
  const [tried, setTried] = useState<Tried>(NOTHING_TRIED);
  // The camera's own values: those of a replay that tried none.
  const [camera, setCamera] = useState<ReplayValues | null>(null);
  if (camera === null && started !== undefined && !started.notes.includes('values_tried')) {
    setCamera(started.settings);
  }
  const liveModel = started?.liveModel ?? null;
  const detectors = useDetectors();

  // eslint-disable-next-line react-hooks/exhaustive-deps
  const series = useMemo(() => trace.series(playerStream), [trace, version, playerStream]);
  const sentences = useMemo(
    () => (started === undefined ? [] : summarize(trace, started, t)),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [trace, version, started, t],
  );

  const invalid = NUMBER_KEYS.some((key) => {
    const text = tried.numbers[key];
    return text !== undefined && numberIn(text, key) === null;
  });

  /** The values that differ from the camera's: only those are sent. */
  const values = (): Partial<ReplayValues> => {
    const out: Partial<ReplayValues> = {};
    if (camera === null) return out;
    for (const key of NUMBER_KEYS) {
      const text = tried.numbers[key];
      const value = text === undefined ? null : numberIn(text, key);
      if (value !== null && value !== camera[key]) out[key] = value;
    }
    if (tried.labels !== undefined && !sameSet(tried.labels, camera.labels)) {
      out.labels = tried.labels;
    }
    if (tried.keepWeak !== undefined && tried.keepWeak !== camera.keepWeak) {
      out.keepWeak = tried.keepWeak;
    }
    return out;
  };

  // A model other than live's is sent; the live one is the default, so it is left out.
  const model = tried.model !== undefined && tried.model !== liveModel ? tried.model : null;

  const again = () => {
    const chosen = values();
    const request: ReplayRequest = {
      from: iso(span.fromMs),
      to: iso(span.toMs),
      playerStream: spanStream,
      stream: mainFull ? 'main_full' : 'auto',
      ...(Object.keys(chosen).length > 0 ? { values: chosen } : {}),
      ...(model !== null ? { model } : {}),
    };
    replay.start(request);
  };

  const error = replay.error;
  const why =
    replay.state === 'running' && replay.progress !== undefined
      ? progressWords(t, replay.progress)
      : null;
  const notes = started === undefined ? [] : [...started.notes];
  const aligned = trace.alignmentNote(playerStream);
  if (aligned !== null && !notes.includes(aligned)) notes.push(aligned);
  const size = replay.info ? { width: replay.info.width, height: replay.info.height } : null;
  const used = started?.settings;
  const labelWords = (labels: readonly string[]) =>
    labels.length === 0
      ? t('analysisReplay.panel.noLabels')
      : DETECTOR_LABEL_CHOICES.filter((choice) => labels.includes(choice.value))
          .map((choice) => choice.label)
          .join(', ');

  return (
    <SidePanel
      title={t('analysisReplay.panel.title')}
      mode={sheet ? 'sheet' : 'docked'}
      onClose={onClose}
      footer={
        // eslint-disable-next-line bullseye/saving-fields -- The values tried stay, for the next replay.
        <Button
          variant="primary"
          waiting={replay.busy}
          // Why it waits, on the control that waits (README rule 24): never a status line.
          {...(why !== null ? { title: why, 'aria-description': why } : {})}
          disabled={invalid}
          onClick={again}
          data-testid="replay-again"
        >
          {t('analysisReplay.panel.replayAgain')}
        </Button>
      }
    >
      <p className={styles.span} data-testid="replay-span">
        {t(
          'analysisReplay.panel.span',
          rangeWords({ startMs: span.fromMs, endMs: span.toMs }, clock, now),
        )}
      </p>
      {error !== null && (
        <Callout tone={replay.partlyRead ? 'warning' : 'danger'} className={styles.underSpan}>
          <span data-testid="replay-error">
            {replay.partlyRead
              ? `${partlyReadWords(t)}: ${errorWords(t, error)}`
              : errorWords(t, error)}
          </span>
        </Callout>
      )}

      <section className={styles.section} aria-label={t('analysisReplay.panel.summary')}>
        <SettingSubheading>{t('analysisReplay.panel.summary')}</SettingSubheading>
        {sentences.length > 0 && (
          <ul className={styles.sentences} data-testid="replay-summary">
            {sentences.map((sentence) => (
              <li key={sentence}>{sentence}</li>
            ))}
          </ul>
        )}
      </section>

      <section className={styles.section} aria-label={t('analysisReplay.panel.along')}>
        <SettingSubheading>{t('analysisReplay.panel.along')}</SettingSubheading>
        <ReplayStrip
          series={series}
          span={spanOn(span, spanStream, playerStream, trace.offsetMs)}
          playheadMs={playheadMs}
          onSeek={onSeek}
          weak={layers.weak}
          clock={clock}
          zones={zones}
        />
      </section>

      <section className={styles.section} aria-label={t('analysisReplay.panel.layers')}>
        <SettingSubheading>{t('analysisReplay.panel.layers')}</SettingSubheading>
        <ReplayLayerChips layers={layers} onChange={onLayers} />
      </section>

      <section className={styles.section} aria-label={t('analysisReplay.panel.streamUsed')}>
        <SettingSubheading>{t('analysisReplay.panel.streamUsed')}</SettingSubheading>
        {started !== undefined && (
          <p className={styles.fact} data-testid="replay-stream">
            {streamWords(t, started.stream)}
          </p>
        )}
        <SettingRow
          label={t('analysisReplay.panel.mainFull')}
          labelFor="group"
          info={t('analysisReplay.panel.mainFullInfo')}
        >
          {(ids) => (
            <Switch
              label={t('analysisReplay.panel.mainFull')}
              hideLabel
              checked={mainFull}
              describedBy={ids.describedBy}
              onChange={setMainFull}
            />
          )}
        </SettingRow>
      </section>

      {used !== undefined && (
        <section className={styles.section} aria-label={t('analysisReplay.panel.settingsUsed')}>
          <SettingSubheading>{t('analysisReplay.panel.settingsUsed')}</SettingSubheading>
          <KeyValueList
            items={[
              {
                key: 'motionSensitivity',
                label: DETECTION_LABELS['detection.motion_sensitivity'],
                value: String(used.motionSensitivity),
              },
              {
                key: 'rateFps',
                label: DETECTION_LABELS['detection.rate_fps'],
                value: t('analysisReplay.panel.fps', { value: used.rateFps }),
              },
              {
                key: 'minScore',
                label: DETECTION_LABELS['detection.min_score'],
                value: used.minScore.toFixed(2),
              },
              {
                key: 'minBoxHeight',
                label: DETECTION_LABELS['detection.min_box_height'],
                value: t('analysisReplay.panel.percent', { value: used.minBoxHeight }),
              },
              {
                key: 'labels',
                label: DETECTION_LABELS['detection.labels'],
                value: labelWords(used.labels),
              },
              {
                key: 'keepWeak',
                label: t('detectionWeak.keep'),
                value: used.keepWeak ? t('analysisReplay.panel.on') : t('analysisReplay.panel.off'),
              },
              {
                key: 'model',
                label: t('analysisReplay.panel.model'),
                value:
                  started === undefined || started.model === started.liveModel
                    ? t('analysisReplay.panel.liveUsed', { model: started?.model ?? '' })
                    : t('analysisReplay.panel.otherUsed', {
                        model: started.model,
                        live: started.liveModel,
                      }),
              },
            ]}
          />
        </section>
      )}

      {camera !== null && (
        <Collapsible title={t('analysisReplay.panel.tryOther')}>
          <p className={styles.about}>{t('analysisReplay.panel.tryOtherAbout')}</p>
          {NUMBER_KEYS.map((key) => {
            const path = NUMBER_PATHS[key];
            const field = DETECTION_NUMBERS[path];
            const text = tried.numbers[key] ?? String(camera[key]);
            const bad = tried.numbers[key] !== undefined && numberIn(text, key) === null;
            return (
              <SettingRow
                key={key}
                label={DETECTION_LABELS[path]}
                info={key === 'rateFps' ? RATE_INFO : undefined}
                error={
                  bad
                    ? t('analysisReplay.panel.range', { min: field.min, max: field.max })
                    : undefined
                }
              >
                {(ids) => (
                  <NumberField
                    id={ids.controlId}
                    label={DETECTION_LABELS[path]}
                    externalLabel
                    unit={field.unit}
                    min={field.min}
                    max={field.max}
                    step={field.step}
                    value={text}
                    invalid={ids.invalid}
                    describedBy={ids.describedBy}
                    onChange={(next) => {
                      setTried((was) => ({ ...was, numbers: { ...was.numbers, [key]: next } }));
                    }}
                  />
                )}
              </SettingRow>
            );
          })}
          <SettingRow
            kind="choice"
            summary={
              DETECTOR_LABEL_CHOICES.filter((choice) =>
                (tried.labels ?? camera.labels).includes(choice.value),
              )
                .map((choice) => choice.label)
                .join(', ') || t('analysisReplay.panel.noLabels')
            }
            label={DETECTION_LABELS['detection.labels']}
            labelFor="group"
            info={LABELS_INFO}
          >
            {(ids) => (
              <Checklist
                labelledBy={ids.labelId}
                describedBy={ids.describedBy}
                choices={DETECTOR_LABEL_CHOICES}
                ticked={new Set(tried.labels ?? camera.labels)}
                onTick={(choice, on) => {
                  const now = new Set(tried.labels ?? camera.labels);
                  if (on) now.add(choice);
                  else now.delete(choice);
                  setTried((was) => ({
                    ...was,
                    labels: DETECTOR_LABEL_CHOICES.map((one) => one.value).filter((one) =>
                      now.has(one),
                    ),
                  }));
                }}
              />
            )}
          </SettingRow>
          {liveModel !== null && detectors.length > 0 && (
            <SettingRow
              kind="choice"
              summary={
                detectorOptions(t, detectors, liveModel).find(
                  (option) => option.value === (tried.model ?? liveModel),
                )?.label ?? ''
              }
              label={t('analysisReplay.panel.model')}
              info={t('analysisReplay.panel.modelInfo')}
            >
              {(ids) => (
                <Select
                  id={ids.controlId}
                  label={t('analysisReplay.panel.model')}
                  hideLabel
                  describedBy={ids.describedBy}
                  value={tried.model ?? liveModel}
                  options={detectorOptions(t, detectors, liveModel)}
                  onChange={(event) => {
                    const next = event.target.value;
                    setTried((was) => ({ ...was, model: next }));
                  }}
                />
              )}
            </SettingRow>
          )}
          {model !== null && liveModel !== null && (
            <p className={styles.about}>
              {t('analysisReplay.panel.modelAbout', { live: liveModel, model })}
            </p>
          )}
          <SettingRow label={t('detectionWeak.keep')} labelFor="group">
            {(ids) => (
              <Switch
                label={t('detectionWeak.keep')}
                hideLabel
                checked={tried.keepWeak ?? camera.keepWeak}
                describedBy={ids.describedBy}
                onChange={(on) => {
                  setTried((was) => ({ ...was, keepWeak: on }));
                }}
              />
            )}
          </SettingRow>
          <Button
            variant="link"
            disabled={tried === NOTHING_TRIED}
            onClick={() => {
              setTried(NOTHING_TRIED);
            }}
          >
            {t('analysisReplay.panel.useCamera')}
          </Button>
        </Collapsible>
      )}

      {notes.length > 0 && (
        <section className={styles.section} aria-label={t('analysisReplay.panel.notes')}>
          <SettingSubheading>{t('analysisReplay.panel.notes')}</SettingSubheading>
          <ul className={styles.sentences} data-testid="replay-notes">
            {notes.map((note) => (
              <li key={note}>{noteWords(t, note, size)}</li>
            ))}
          </ul>
        </section>
      )}

      <Collapsible title={t('analysisReplay.panel.known')}>
        <ul className={styles.sentences} data-testid="replay-known">
          {KNOWN.map((key) => (
            <li key={key}>{knownWords(t, key)}</li>
          ))}
        </ul>
      </Collapsible>
    </SidePanel>
  );
}

/** The span on the player's stream now: main = sub + offset (an unmeasured offset is 0). */
export function spanOn(
  span: ReplaySpan,
  from: PlayerStream,
  to: PlayerStream,
  offsetMs: number | null,
): ReplaySpan {
  if (from === to || offsetMs === null) return span;
  const shift = to === 'main' ? offsetMs : -offsetMs;
  return { fromMs: span.fromMs + shift, toMs: span.toMs + shift };
}

/** The installed detectors of the model library, by name: what a replay may run on. */
function useDetectors(): string[] {
  const api = useApi();
  const [names, setNames] = useState<string[]>([]);
  useEffect(() => {
    let alive = true;
    api.getModelLibrary().then(
      (library) => {
        if (alive) {
          setNames(library.models.filter((card) => card.offered).map((card) => card.name));
        }
      },
      // Without the library the panel offers no choice: the replay runs on the live model.
      () => undefined,
    );
    return () => {
      alive = false;
    };
  }, [api]);
  return names;
}

/** The live model first, marked; then the other installed detectors. */
function detectorOptions(t: TFunction, detectors: readonly string[], live: string) {
  return [
    { value: live, label: t('analysisReplay.panel.liveOption', { model: live }) },
    ...detectors.filter((name) => name !== live).map((name) => ({ value: name, label: name })),
  ];
}

function sameSet(a: readonly string[], b: readonly string[]): boolean {
  return a.length === b.length && a.every((one) => b.includes(one));
}

/** A known difference in words; each a literal key, so the catalog checks see it. */
function knownWords(t: TFunction, key: (typeof KNOWN)[number]): string {
  switch (key) {
    case 'droppedFrames':
      return t('analysisReplay.known.droppedFrames');
    case 'settings':
      return t('analysisReplay.known.settings');
    case 'model':
      return t('analysisReplay.known.model');
    case 'preroll':
      return t('analysisReplay.known.preroll');
    case 'stationary':
      return t('analysisReplay.known.stationary');
    case 'late':
      return t('analysisReplay.known.late');
    case 'stays':
      return t('analysisReplay.known.stays');
    case 'ptz':
      return t('analysisReplay.known.ptz');
    case 'detectorFiltering':
      return t('analysisReplay.known.detectorFiltering');
    case 'wakeStart':
      return t('analysisReplay.known.wakeStart');
    case 'storedEnd':
      return t('analysisReplay.known.storedEnd');
  }
}
