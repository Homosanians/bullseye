import { useSyncExternalStore } from 'react';
import type { VoiceSettings } from './talkWorklet.js';

/**
 * How this browser captures and shapes the voice of a talk. Kept in this browser only: a
 * microphone belongs to the device it is plugged into, so a phone and a desktop each keep their
 * own. Nothing here is sent to the box but the voice itself.
 */
export interface TalkSettings {
  /** The microphone's id from `enumerateDevices`; null is the browser's default microphone. */
  microphoneId: string | null;
  /** The browser's own processing of the microphone. */
  noiseSuppression: boolean;
  echoCancellation: boolean;
  autoGainControl: boolean;
  /**
   * AI noise removal: GTCRN, a small neural denoiser run in this browser before the boost, gate and
   * compressor (`denoise/`). Off by default: it loads about 15 MB the first time it is used.
   */
  aiNoiseRemoval: boolean;
  /**
   * Its strength: how far it may turn any part of the sound down, in dB
   * (`denoise/reductionLimit.ts`). The top of the range, `TALK_LIMITS.aiNoiseLimitDb.max`, is no
   * limit (`noiseLimit`): for a loud place.
   */
  aiNoiseLimitDb: number;
  /** The boost, gate and compressor applied before the voice is sent (`talkWorklet.js`). */
  voice: VoiceSettings;
}

/** The ranges the panel offers; a stored value outside them is brought back inside. */
export const TALK_LIMITS = {
  boostDb: { min: 0, max: 24 },
  gateThresholdDb: { min: -80, max: -20 },
  compressorThresholdDb: { min: -50, max: -10 },
  ratio: { min: 1, max: 10 },
  compressorGainDb: { min: 0, max: 24 },
  aiNoiseLimitDb: { min: 6, max: 30 },
} as const;

/**
 * The browser's processing on, as before, and automatic loudness: the voice brought to one loud
 * level, clear of distortion. The manual boost and compressor are kept for when Manual is chosen
 * (a gentle compressor, -30 dB, 3:1, +10 dB); no gate.
 */
export const TALK_DEFAULTS: TalkSettings = {
  microphoneId: null,
  noiseSuppression: true,
  echoCancellation: true,
  autoGainControl: true,
  aiNoiseRemoval: false,
  aiNoiseLimitDb: 30,
  voice: {
    mode: 'auto',
    boostDb: 0,
    gate: { enabled: false, thresholdDb: -50 },
    compressor: { enabled: true, thresholdDb: -30, ratio: 3, gainDb: 10 },
  },
};

const KEY = 'bullseye.talk.v1';

const clamp = (value: unknown, range: { min: number; max: number }, fallback: number) =>
  typeof value === 'number' && Number.isFinite(value)
    ? Math.min(range.max, Math.max(range.min, value))
    : fallback;
const flag = (value: unknown, fallback: boolean) => (typeof value === 'boolean' ? value : fallback);

/** What was stored, every field checked and kept in range; the defaults for what is missing or wrong. */
export function readTalkSettings(stored: unknown): TalkSettings {
  const d = TALK_DEFAULTS;
  if (typeof stored !== 'object' || stored === null) return d;
  const s = stored as Partial<Record<keyof TalkSettings, unknown>>;
  const voice = (typeof s.voice === 'object' && s.voice !== null ? s.voice : {}) as Record<
    string,
    unknown
  >;
  const gate = (typeof voice.gate === 'object' && voice.gate !== null ? voice.gate : {}) as Record<
    string,
    unknown
  >;
  const compressor = (
    typeof voice.compressor === 'object' && voice.compressor !== null ? voice.compressor : {}
  ) as Record<string, unknown>;
  return {
    microphoneId:
      typeof s.microphoneId === 'string' && s.microphoneId !== '' ? s.microphoneId : null,
    noiseSuppression: flag(s.noiseSuppression, d.noiseSuppression),
    echoCancellation: flag(s.echoCancellation, d.echoCancellation),
    autoGainControl: flag(s.autoGainControl, d.autoGainControl),
    aiNoiseRemoval: flag(s.aiNoiseRemoval, d.aiNoiseRemoval),
    aiNoiseLimitDb: clamp(s.aiNoiseLimitDb, TALK_LIMITS.aiNoiseLimitDb, d.aiNoiseLimitDb),
    voice: {
      mode: voice.mode === 'manual' || voice.mode === 'auto' ? voice.mode : d.voice.mode,
      boostDb: clamp(voice.boostDb, TALK_LIMITS.boostDb, d.voice.boostDb),
      gate: {
        enabled: flag(gate.enabled, d.voice.gate.enabled),
        thresholdDb: clamp(gate.thresholdDb, TALK_LIMITS.gateThresholdDb, d.voice.gate.thresholdDb),
      },
      compressor: {
        enabled: flag(compressor.enabled, d.voice.compressor.enabled),
        thresholdDb: clamp(
          compressor.thresholdDb,
          TALK_LIMITS.compressorThresholdDb,
          d.voice.compressor.thresholdDb,
        ),
        ratio: clamp(compressor.ratio, TALK_LIMITS.ratio, d.voice.compressor.ratio),
        gainDb: clamp(compressor.gainDb, TALK_LIMITS.compressorGainDb, d.voice.compressor.gainDb),
      },
    },
  };
}

function load(): TalkSettings {
  try {
    const text = window.localStorage.getItem(KEY);
    return text === null ? TALK_DEFAULTS : readTalkSettings(JSON.parse(text));
  } catch {
    // No storage (a private window, blocked site data) or a broken entry: the defaults.
    return TALK_DEFAULTS;
  }
}

let current: TalkSettings | null = null;
const listeners = new Set<() => void>();

/** This browser's talk settings now. */
export function talkSettings(): TalkSettings {
  current ??= load();
  return current;
}

/** Keeps `next` in this browser (where it can) and tells every open panel and talk. */
export function saveTalkSettings(next: TalkSettings): void {
  current = readTalkSettings(next);
  try {
    window.localStorage.setItem(KEY, JSON.stringify(current));
  } catch {
    // Not kept past this page, but used while it is open.
  }
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  // Another tab of this browser changed them.
  const onStorage = (event: StorageEvent) => {
    if (event.key !== KEY) return;
    current = load();
    listener();
  };
  window.addEventListener('storage', onStorage);
  return () => {
    listeners.delete(listener);
    window.removeEventListener('storage', onStorage);
  };
}

/** This browser's talk settings, kept up to date. */
export function useTalkSettings(): TalkSettings {
  return useSyncExternalStore(subscribe, talkSettings, () => TALK_DEFAULTS);
}

/** For tests: forget what was read, so the next read is from storage again. */
export function resetTalkSettingsForTests(): void {
  current = null;
}

/** The strength of AI noise removal as the worker takes it: dB it may take out, or null, no limit. */
export function noiseLimit(settings: TalkSettings): number | null {
  return settings.aiNoiseLimitDb >= TALK_LIMITS.aiNoiseLimitDb.max ? null : settings.aiNoiseLimitDb;
}
