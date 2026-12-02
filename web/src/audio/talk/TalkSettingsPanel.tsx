import { useCallback, useEffect, useRef, useState, type CSSProperties } from 'react';
import { Button } from '../../components/Button';
import { Group, Groups, Section } from '../../components/Grouping';
import { InfoTip } from '../../components/InfoTip';
import { SettingRow, SettingSubheading } from '../../components/SettingRow';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import { Slider } from '../../components/Slider';
import { ErrorBlock } from '../../components/ErrorBlock';
import { Switch } from '../../components/Switch';
import {
  MicError,
  startMicrophone,
  type MicCapture,
  type MicMeter,
  type StartMicrophone,
} from './micCapture';
import { PREVIEW_RATE, cameraPreview } from './talkPreview';
import {
  TALK_DEFAULTS,
  TALK_LIMITS,
  noiseLimit,
  saveTalkSettings,
  useTalkSettings,
  type TalkSettings,
} from './talkSettings';
import type { VoiceSettings } from './talkWorklet.js';
import type { DenoiseState } from './denoise/denoiseMessages';
import type { DenoiseStats } from './denoise/denoiseStream';
import { TALK_INFO } from './talkWords';
import styles from './TalkSettingsPanel.module.css';

/** The words of the panel, shared with its tests. */
export const KEPT_HERE = 'Kept in this browser only: each of your devices has its own.';
export const DEFAULT_MICROPHONE = 'Browser default';
export const TEST_MIC = 'Test microphone';
export const STOP_TEST = 'Stop test';
export const PLAY_PREVIEW = 'Play back';
export const RESET_TALK = 'Reset';
export const TEST_REFUSED = 'The browser did not allow the microphone.';
export const TEST_INSECURE = "Testing needs Bullseye's secure address.";
export const AI_NOISE_REMOVAL = 'AI noise removal';
export const AI_STRENGTH = 'Strength';

/** The strength as shown: how far it may turn the noise down, or Full at the top of the range. */
export const strengthText = (limitDb: number) =>
  limitDb >= TALK_LIMITS.aiNoiseLimitDb.max ? 'Full' : `Up to ${String(limitDb)} dB`;
export const AI_WITH_BROWSER_SUPPRESSION =
  "With AI noise removal on, turn the browser's noise suppression off: it can take quiet syllables with the noise.";
export const AI_LOADING = 'AI noise removal is loading; the voice is sent without it meanwhile.';
export const AI_FAILED =
  'AI noise removal could not start in this browser; the voice is sent without it.';

/** How AI noise removal keeps up, in the words of the panel. */
export function aiRunning(stats: DenoiseStats | null): string {
  if (!stats || stats.hops === 0) return 'AI noise removal is on.';
  const each = stats.meanMs < 10 ? stats.meanMs.toFixed(1) : String(Math.round(stats.meanMs));
  const behind = stats.skipped > 0 ? `, ${String(stats.skipped)} skipped to keep up` : '';
  return `AI noise removal is on: ${each} ms of work for every 16 ms of voice${behind}.`;
}

/** Loudness: automatic (the default) or the manual boost and compressor. */
const LOUDNESS_CHOICES = [
  { value: 'auto' as const, label: 'Automatic' },
  { value: 'manual' as const, label: 'Manual' },
];

/** The most of a test kept for playback: the last ten seconds. */
const KEPT_FRAMES = 500;
/** The meter's scale: -60 dB at the left, full scale at the right. */
const FLOOR_DB = -60;

const toDb = (level: number) => (level > 0 ? 20 * Math.log10(level) : -Infinity);
const toShare = (db: number) => Math.min(1, Math.max(0, (db - FLOOR_DB) / -FLOOR_DB));
const decibels = (value: number) => `${value > 0 ? '+' : ''}${Math.round(value)} dB`;

/** The browser's microphones; their names show once the page has been allowed the microphone. */
function useMicrophones(refreshKey: number): MediaDeviceInfo[] {
  const [found, setFound] = useState<MediaDeviceInfo[]>([]);
  useEffect(() => {
    const devices = typeof navigator === 'undefined' ? undefined : navigator.mediaDevices;
    if (typeof devices?.enumerateDevices !== 'function') return;
    let live = true;
    const read = () => {
      devices.enumerateDevices().then(
        (all) => {
          if (live)
            setFound(
              all.filter((device) => device.kind === 'audioinput' && device.deviceId !== 'default'),
            );
        },
        () => undefined,
      );
    };
    read();
    devices.addEventListener('devicechange', read);
    return () => {
      live = false;
      devices.removeEventListener('devicechange', read);
    };
  }, [refreshKey]);
  return found;
}

/** The meter of a test: the microphone's level and what is sent, the gate's threshold and state. */
function VoiceMeter({ meter, voice }: { meter: MicMeter | null; voice: VoiceSettings }) {
  const input = toDb(meter?.input ?? 0);
  const output = toDb(meter?.output ?? 0);
  // The gate listens after the boost: in the microphone's terms it opens boost dB lower.
  const gateAt = voice.gate.thresholdDb - voice.boostDb;
  const rows = [
    { label: 'Microphone', db: input, gate: voice.gate.enabled ? gateAt : null },
    { label: 'Sent', db: output, gate: null },
  ];
  return (
    <div className={styles.meter}>
      {rows.map((row) => (
        <div key={row.label} className={styles.meterRow}>
          <span className={styles.meterLabel}>{row.label}</span>
          <span
            className={styles.meterTrack}
            role="meter"
            aria-label={`${row.label} level`}
            aria-valuemin={FLOOR_DB}
            aria-valuemax={0}
            aria-valuenow={
              Number.isFinite(row.db) ? Math.round(Math.max(FLOOR_DB, row.db)) : FLOOR_DB
            }
            aria-valuetext={Number.isFinite(row.db) ? `${Math.round(row.db)} dB` : 'Silent'}
            style={{ '--level': toShare(row.db) } as CSSProperties}
          >
            <span className={styles.meterFill} />
            {row.gate !== null && (
              <span
                className={styles.meterMark}
                title="The gate opens above this"
                style={{ '--at': toShare(row.gate) } as CSSProperties}
              />
            )}
          </span>
        </div>
      ))}
      {voice.gate.enabled && meter && (
        <span className={styles.gateState} data-open={meter.gateOpen ? '' : undefined}>
          {meter.gateOpen ? 'Gate open' : 'Gate closed'}
        </span>
      )}
    </div>
  );
}

interface TalkSettingsPanelProps {
  /**
   * `panel` (default): an options panel of sections and groups, for the live view's popover and a
   * phone's sheet. `rows`: settings rows, label left and control right, for Settings › General.
   */
  layout?: 'panel' | 'rows';
  /** The microphone a test opens; a test gives a fake. */
  start?: StartMicrophone;
}

/**
 * How this browser's microphone feeds a talk: which microphone, the browser's own processing, and
 * a boost, a noise gate and a compressor; with a test that meters the voice and plays it back as
 * a camera's speaker would get it. Every change is kept at once in this browser (talkSettings.ts)
 * and is heard in a running test.
 */
export function TalkSettingsPanel({
  layout = 'panel',
  start = startMicrophone,
}: TalkSettingsPanelProps) {
  const settings = useTalkSettings();
  const [testing, setTesting] = useState(false);
  const [meter, setMeter] = useState<MicMeter | null>(null);
  const [recorded, setRecorded] = useState(0);
  const [problem, setProblem] = useState<string | null>(null);
  const [named, setNamed] = useState(0);
  const [denoise, setDenoise] = useState<DenoiseState | null>(null);
  const [denoiseStats, setDenoiseStats] = useState<DenoiseStats | null>(null);
  const microphones = useMicrophones(named);
  const capture = useRef<MicCapture | null>(null);
  const frames = useRef<ArrayBuffer[]>([]);
  const playback = useRef<AudioContext | null>(null);

  const save = (patch: Partial<TalkSettings>) => {
    saveTalkSettings({ ...settings, ...patch });
  };
  const saveVoice = (patch: Partial<VoiceSettings>) => {
    save({ voice: { ...settings.voice, ...patch } });
  };

  const stopTest = useCallback(() => {
    capture.current?.stop();
    capture.current = null;
    setTesting(false);
    setMeter(null);
    setDenoise(null);
    setDenoiseStats(null);
  }, []);

  const startTest = useCallback(
    (with_: TalkSettings) => {
      capture.current?.stop();
      setProblem(null);
      frames.current = [];
      setRecorded(0);
      setDenoise(null);
      setDenoiseStats(null);
      const running = start(
        {
          onFrame: (frame) => {
            frames.current.push(frame);
            if (frames.current.length > KEPT_FRAMES) frames.current.shift();
          },
          onLevel: () => undefined,
          onMeter: (next) => {
            setMeter(next);
            setRecorded(frames.current.length);
          },
          onDenoise: setDenoise,
          onDenoiseStats: setDenoiseStats,
        },
        with_,
      );
      capture.current = running;
      setTesting(true);
      running.ready.then(
        () => {
          // Allowed now: the microphones' names can be read.
          setNamed((count) => count + 1);
        },
        (error: unknown) => {
          if (capture.current !== running) return;
          capture.current = null;
          setTesting(false);
          setProblem(
            error instanceof MicError && error.failure === 'insecure'
              ? TEST_INSECURE
              : TEST_REFUSED,
          );
        },
      );
    },
    [start],
  );

  // A running test follows the settings: the shaping at once, another microphone or browser
  // processing by opening the microphone again.
  const opened = useRef(settings);
  useEffect(() => {
    if (!capture.current) {
      opened.current = settings;
      return;
    }
    const was = opened.current;
    opened.current = settings;
    if (
      was.microphoneId !== settings.microphoneId ||
      was.noiseSuppression !== settings.noiseSuppression ||
      was.echoCancellation !== settings.echoCancellation ||
      was.autoGainControl !== settings.autoGainControl ||
      was.aiNoiseRemoval !== settings.aiNoiseRemoval
    ) {
      startTest(settings);
    } else {
      if (was.voice !== settings.voice) capture.current.setVoice(settings.voice);
      if (was.aiNoiseLimitDb !== settings.aiNoiseLimitDb)
        capture.current.setNoiseLimit(noiseLimit(settings));
    }
  }, [settings, startTest]);

  useEffect(
    () => () => {
      capture.current?.stop();
      capture.current = null;
      void playback.current?.close().catch(() => undefined);
      playback.current = null;
    },
    [],
  );

  const play = () => {
    const samples = cameraPreview(frames.current);
    if (samples.length === 0) return;
    void playback.current?.close().catch(() => undefined);
    const context = new AudioContext();
    playback.current = context;
    const buffer = context.createBuffer(1, samples.length, PREVIEW_RATE);
    buffer.copyToChannel(samples, 0);
    const source = context.createBufferSource();
    source.buffer = buffer;
    source.connect(context.destination);
    source.onended = () => {
      if (playback.current === context) playback.current = null;
      void context.close().catch(() => undefined);
    };
    source.start();
  };

  const choices = [
    { value: '', label: DEFAULT_MICROPHONE },
    ...microphones.map((device, index) => ({
      value: device.deviceId,
      label: device.label || `Microphone ${index + 1}`,
    })),
  ];
  // A chosen microphone that is not here now (unplugged) still shows, so the choice is not lost.
  if (
    settings.microphoneId !== null &&
    !choices.some((choice) => choice.value === settings.microphoneId)
  ) {
    choices.push({ value: settings.microphoneId, label: 'A microphone not connected now' });
  }
  const { voice } = settings;
  const rows = layout === 'rows';

  // One control each, drawn as a settings row (Settings) or as an options panel's control (the
  // popover and the phone's sheet).
  const onOff = (label: string, on: boolean, set: (next: boolean) => void, info: string) =>
    rows ? (
      <SettingRow label={label} labelFor="group" info={info}>
        {(ids) => (
          <Switch
            label={label}
            hideLabel
            checked={on}
            describedBy={ids.describedBy}
            onChange={set}
          />
        )}
      </SettingRow>
    ) : (
      <Switch
        label={label}
        labelPlacement="start"
        checked={on}
        onChange={set}
        after={<InfoTip about={label}>{info}</InfoTip>}
      />
    );
  const slider = (
    label: string,
    value: number,
    range: { min: number; max: number },
    step: number,
    format: (value: number) => string,
    set: (next: number) => void,
    info?: string,
  ) => {
    const control = (
      <Slider
        label={label}
        layout={rows ? 'inline' : 'stacked'}
        min={range.min}
        max={range.max}
        step={step}
        value={value}
        formatValue={format}
        onChange={set}
      />
    );
    return rows ? (
      <SettingRow kind="slider" summary={format(value)} label={label} info={info}>
        {control}
      </SettingRow>
    ) : (
      control
    );
  };

  const microphone = (
    <Select
      label="Microphone"
      hideLabel
      variant="filled"
      options={choices}
      value={settings.microphoneId ?? ''}
      onChange={(event) => {
        save({ microphoneId: event.target.value === '' ? null : event.target.value });
      }}
    />
  );
  const processing = (
    <>
      {onOff(
        'Noise suppression',
        settings.noiseSuppression,
        (on) => {
          save({ noiseSuppression: on });
        },
        TALK_INFO.noiseSuppression,
      )}
      {onOff(
        'Echo cancellation',
        settings.echoCancellation,
        (on) => {
          save({ echoCancellation: on });
        },
        TALK_INFO.echoCancellation,
      )}
      {onOff(
        'Automatic gain',
        settings.autoGainControl,
        (on) => {
          save({ autoGainControl: on });
        },
        TALK_INFO.autoGainControl,
      )}
    </>
  );
  // Before the loudness: the model cleans the voice as the microphone gives it.
  const ai = (
    <>
      {onOff(
        AI_NOISE_REMOVAL,
        settings.aiNoiseRemoval,
        (on) => {
          save({ aiNoiseRemoval: on });
        },
        TALK_INFO.aiNoiseRemoval,
      )}
      {settings.aiNoiseRemoval &&
        slider(
          AI_STRENGTH,
          settings.aiNoiseLimitDb,
          TALK_LIMITS.aiNoiseLimitDb,
          3,
          strengthText,
          (value) => {
            save({ aiNoiseLimitDb: value });
          },
          rows ? TALK_INFO.aiStrength : undefined,
        )}
      {settings.aiNoiseRemoval && settings.noiseSuppression && (
        <p className={styles.note}>{AI_WITH_BROWSER_SUPPRESSION}</p>
      )}
    </>
  );
  const aiStatus = testing && denoise !== null && (
    <p className={styles.note} role="status">
      {denoise === 'loading'
        ? AI_LOADING
        : denoise === 'failed'
          ? AI_FAILED
          : aiRunning(denoiseStats)}
    </p>
  );
  const manual = voice.mode === 'manual';
  const loudnessChoice = (
    <SegmentedControl
      label="Loudness"
      options={LOUDNESS_CHOICES}
      value={voice.mode}
      onChange={(mode) => {
        saveVoice({ mode });
      }}
    />
  );
  const loudness = rows ? (
    <SettingRow label="Loudness" labelFor="group" info={TALK_INFO.loudness}>
      {loudnessChoice}
    </SettingRow>
  ) : (
    loudnessChoice
  );
  const boost = slider(
    'Boost',
    voice.boostDb,
    TALK_LIMITS.boostDb,
    1,
    decibels,
    (value) => {
      saveVoice({ boostDb: value });
    },
    rows ? TALK_INFO.boost : undefined,
  );
  // A processor's own settings show only while it is on.
  const gate = (
    <>
      {onOff(
        'Noise gate',
        voice.gate.enabled,
        (on) => {
          saveVoice({ gate: { ...voice.gate, enabled: on } });
        },
        TALK_INFO.gate,
      )}
      {voice.gate.enabled &&
        slider(
          'Gate opens above',
          voice.gate.thresholdDb,
          TALK_LIMITS.gateThresholdDb,
          1,
          decibels,
          (value) => {
            saveVoice({ gate: { ...voice.gate, thresholdDb: value } });
          },
        )}
    </>
  );
  const compressor = (
    <>
      {onOff(
        'Compressor',
        voice.compressor.enabled,
        (on) => {
          saveVoice({ compressor: { ...voice.compressor, enabled: on } });
        },
        TALK_INFO.compressor,
      )}
      {voice.compressor.enabled && (
        <>
          {slider(
            'Compress above',
            voice.compressor.thresholdDb,
            TALK_LIMITS.compressorThresholdDb,
            1,
            decibels,
            (value) => {
              saveVoice({ compressor: { ...voice.compressor, thresholdDb: value } });
            },
          )}
          {slider(
            'Ratio',
            voice.compressor.ratio,
            TALK_LIMITS.ratio,
            0.5,
            (value) => `${String(value)}:1`,
            (value) => {
              saveVoice({ compressor: { ...voice.compressor, ratio: value } });
            },
          )}
          {slider(
            'Compressor gain',
            voice.compressor.gainDb,
            TALK_LIMITS.compressorGainDb,
            1,
            decibels,
            (value) => {
              saveVoice({ compressor: { ...voice.compressor, gainDb: value } });
            },
          )}
        </>
      )}
    </>
  );
  const meterView = <VoiceMeter meter={meter} voice={voice} />;
  const actions = (
    <>
      {problem !== null && <ErrorBlock title={problem} />}
      <div className={styles.actions}>
        {testing ? (
          <Button variant="secondary" onClick={stopTest}>
            {STOP_TEST}
          </Button>
        ) : (
          <Button
            variant="secondary"
            onClick={() => {
              startTest(settings);
            }}
          >
            {TEST_MIC}
          </Button>
        )}
        {/* Only once a test has recorded something to play. */}
        {recorded > 0 && (
          <Button variant="secondary" onClick={play}>
            {PLAY_PREVIEW}
          </Button>
        )}
      </div>
      <div className={styles.reset}>
        <Button
          variant="link"
          onClick={() => {
            saveTalkSettings(TALK_DEFAULTS);
          }}
        >
          {RESET_TALK}
        </Button>
      </div>
    </>
  );

  // As rows, in Preferences › This device: the section's caption already says where it is kept.
  if (rows) {
    return (
      <div className={styles.panel}>
        <SettingRow
          kind="choice"
          summary={
            choices.find((option) => option.value === (settings.microphoneId ?? ''))?.label ?? ''
          }
          label="Microphone"
          labelFor="group"
        >
          {microphone}
        </SettingRow>
        {processing}
        <SettingSubheading>Voice</SettingSubheading>
        {ai}
        {loudness}
        {manual && boost}
        {manual && compressor}
        {gate}
        <SettingSubheading>Test</SettingSubheading>
        <SettingRow kind="block" label="Level" labelFor="group" info={TALK_INFO.level}>
          {meterView}
        </SettingRow>
        {aiStatus}
        <div className={styles.rowsActions}>{actions}</div>
      </div>
    );
  }

  // An options panel (design-system/patterns/settings.md): sections of groups, a processor and its
  // settings one group, groups clearly apart.
  return (
    <Groups>
      <p className={styles.note}>{KEPT_HERE}</p>
      <Section title="Microphone">
        <Group>{microphone}</Group>
        <Group>{processing}</Group>
      </Section>
      <Section title="Voice">
        <Group>{ai}</Group>
        <Group label="Loudness" info={<InfoTip about="Loudness">{TALK_INFO.loudness}</InfoTip>}>
          {loudnessChoice}
        </Group>
        {/* Manual: the boost, then the compressor; automatic loudness needs neither. */}
        {manual && <Group>{boost}</Group>}
        {manual && <Group>{compressor}</Group>}
        <Group>{gate}</Group>
      </Section>
      <Section title="Test">
        <Group label="Level" info={<InfoTip about="Level">{TALK_INFO.level}</InfoTip>}>
          {meterView}
          {aiStatus}
        </Group>
        <Group>{actions}</Group>
      </Section>
    </Groups>
  );
}
