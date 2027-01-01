import { useTranslation } from 'react-i18next';
import { Fragment, useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import { pickWanted, wantedLine } from '../api/wantedCodecs';
import type {
  CodecOptions,
  DeviceStream,
  EncoderApplied,
  EncoderOwner,
  EncoderValues,
  Adoption,
  RateControl,
  StreamEncoder,
  StreamRole,
} from '../api/types';
import { Button } from '../components/Button';
import { Callout } from '../components/Callout';
import { changedSince } from '../components/changedSince';
import { Modal } from '../components/Modal';
import { NumberField } from '../components/NumberField';
import { SavingFields } from '../components/SavingFields';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import {
  CompactRows,
  SettingGroup,
  SettingRowsSkeleton,
  SettingNote,
  SettingRow,
  segmentedKind,
} from '../components/SettingRow';
import { Status } from '../components/Status';
import { formatClock } from '../time/boxTime';
import { canPlay, codecWords } from '../video/codecs';
import { AudioEncoderCard } from './audio/AudioEncoderCard';
import { ENCODER_READ_FOR_MS } from './encoderReading';
import { ErrorAlert } from './ErrorAlert';
import { describeError } from './errors';
import styles from './StreamTune.module.css';

/*
 * Stream tuning (wizard step 6): what a camera offers for each stream, read over ONVIF,
 * and the controls to change it. The cards are the same in Settings › Cameras › a camera › Streams
 * and in the wizard's Tune step. The codec is the user's: nothing here picks one, and a fact beside
 * the choice (this browser plays it, or needs the server to transcode it) leaves the decision to the
 * user.
 */

type Field =
  | 'encoding'
  | 'size'
  | 'frameRate'
  | 'govLength'
  | 'bitrateKbps'
  | 'rateControl'
  | 'quality'
  | 'profile';

/** The form's values, as text: a half-typed number stays as typed. */
type Draft = Record<Field, string>;

const ROLE_TITLE: Record<StreamRole, string> = { main: 'Main stream', sub: 'Sub stream' };

/** A codec string a browser is asked about, per ONVIF codec name: a typical profile, level 4. */
const PROBE_CODEC: Record<string, string> = { H264: 'avc1.64001E', H265: 'hvc1.1.6.L120.90' };

/** The ONVIF word for a codec in the words people know it by. */
export function codecLabel(encoding: string): string {
  return codecWords(encoding);
}

const sizeKey = (width?: number | null, height?: number | null) =>
  width != null && height != null ? `${String(width)}x${String(height)}` : '';
const text = (value?: number | string | null) => (value == null ? '' : String(value));

export function toDraft(values: EncoderValues): Draft {
  return {
    encoding: text(values.encoding),
    size: sizeKey(values.width, values.height),
    frameRate: text(values.frameRate),
    govLength: text(values.govLength),
    bitrateKbps: text(values.bitrateKbps),
    rateControl: text(values.rateControl),
    quality: text(values.quality),
    profile: text(values.profile),
  };
}

const numberOf = (value: string): number | null =>
  value.trim() === '' || !Number.isFinite(Number(value)) ? null : Number(value);

/** The members of the draft that differ from what the camera holds: the body of a change. */
export function changeOf(base: EncoderValues, draft: Draft): EncoderValues {
  const was = toDraft(base);
  const change: EncoderValues = {};
  if (draft.encoding !== '' && draft.encoding !== was.encoding) change.encoding = draft.encoding;
  if (draft.size !== '' && draft.size !== was.size) {
    const [width, height] = draft.size.split('x').map(Number);
    if (width !== undefined && height !== undefined) {
      change.width = width;
      change.height = height;
    }
  }
  const numeric = ['frameRate', 'govLength', 'bitrateKbps', 'quality'] as const;
  for (const field of numeric) {
    const wanted = numberOf(draft[field]);
    if (wanted !== null && wanted !== numberOf(was[field])) change[field] = wanted;
  }
  if (draft.rateControl !== '' && draft.rateControl !== was.rateControl) {
    change.rateControl = draft.rateControl as RateControl;
  }
  if (draft.profile !== '' && draft.profile !== was.profile) change.profile = draft.profile;
  return change;
}

const hasChange = (change: EncoderValues) => Object.keys(change).length > 0;

/** What the camera offers for the codec in the draft; the first codec's when the draft names none. */
function codecOf(encoder: StreamEncoder, draft: Draft): CodecOptions | undefined {
  return (
    encoder.options.find((options) => options.encoding === draft.encoding) ?? encoder.options[0]
  );
}

/**
 * Why a draft cannot be applied, per field; the server judges again. A value the camera itself holds
 * (`held`, with the codec it holds it in) is never a problem: a camera's list of what it offers does not
 * always include what it is set to, and an error for an untouched field would blame the user for it.
 */
export function problemsOf(
  codec: CodecOptions | undefined,
  draft: Draft,
  held?: Draft,
): Partial<Record<Field, string>> {
  const found: Partial<Record<Field, string>> = {};
  if (!codec) return found;
  const name = codecLabel(codec.encoding);
  const kept = (field: Field) =>
    held !== undefined && held.encoding === draft.encoding && held[field] === draft[field];
  if (
    draft.size !== '' &&
    !kept('size') &&
    codec.resolutions.length > 0 &&
    !codec.resolutions.some((size) => sizeKey(size.width, size.height) === draft.size)
  ) {
    found.size = `Not offered for ${name}.`;
  }
  const checks: [Field, EncoderRangeLike | null, string][] = [
    ['govLength', codec.govLengthRange, 'frames'],
    ['bitrateKbps', codec.bitrateRangeKbps, 'kbit/s'],
    ['quality', codec.qualityRange, ''],
  ];
  if (codec.frameRates.length === 0) checks.push(['frameRate', codec.frameRateRange, 'fps']);
  for (const [field, range, unit] of checks) {
    if (draft[field] === '' || kept(field)) continue;
    const value = numberOf(draft[field]);
    if (value === null) found[field] = 'Enter a number.';
    else if (range && (value < range.min || value > range.max)) {
      found[field] = `${String(range.min)} to ${String(range.max)}${unit ? ` ${unit}` : ''}.`;
    }
  }
  if (draft.frameRate !== '' && !kept('frameRate') && codec.frameRates.length > 0) {
    const value = numberOf(draft.frameRate);
    if (value === null || !codec.frameRates.includes(value)) {
      found.frameRate = `Not offered for ${name}.`;
    }
  }
  return found;
}

const clamp = (value: number, range: EncoderRangeLike) =>
  Math.min(range.max, Math.max(range.min, value));
const nearest = (value: number, options: readonly number[]) =>
  options.reduce((best, option) =>
    Math.abs(option - value) < Math.abs(best - value) ? option : best,
  );

/**
 * The draft after the codec was changed: the members that the new codec's offer does not allow are put inside it (the
 * profile becomes the first the codec offers, the others the nearest value that is offered), and each is said in words.
 * Nothing is chosen for the user beyond what the new codec's offer forces.
 */
export function switchCodec(
  encoder: StreamEncoder,
  draft: Draft,
  encoding: string,
): { draft: Draft; notes: string[] } {
  const next: Draft = { ...draft, encoding };
  const codec = encoder.options.find((options) => options.encoding === encoding);
  if (!codec || encoding === draft.encoding) return { draft: next, notes: [] };
  const name = codecLabel(encoding);
  const notes: string[] = [];

  const first = codec.profiles[0];
  if (first !== undefined && !codec.profiles.includes(draft.profile)) {
    next.profile = first;
    notes.push(
      `The profile is now ${first}: ${draft.profile || 'the current one'} is not offered for ${name}.`,
    );
  } else if (codec.profiles.length === 0) {
    next.profile = '';
  }

  if (
    codec.resolutions.length > 0 &&
    !codec.resolutions.some((size) => sizeKey(size.width, size.height) === draft.size)
  ) {
    const [width = 0, height = 0] = draft.size.split('x').map(Number);
    const wanted = width * height;
    const pick = codec.resolutions.reduce((best, size) =>
      Math.abs(size.width * size.height - wanted) < Math.abs(best.width * best.height - wanted)
        ? size
        : best,
    );
    next.size = sizeKey(pick.width, pick.height);
    notes.push(
      `The resolution is now ${String(pick.width)}×${String(pick.height)}: ${draft.size.replace('x', '×')} is not offered for ${name}.`,
    );
  }

  const rate = numberOf(draft.frameRate);
  if (rate !== null) {
    const fixed =
      codec.frameRates.length > 0
        ? codec.frameRates.includes(rate)
          ? rate
          : nearest(rate, codec.frameRates)
        : codec.frameRateRange
          ? clamp(rate, codec.frameRateRange)
          : rate;
    if (fixed !== rate) {
      next.frameRate = String(fixed);
      notes.push(
        `The frame rate is now ${String(fixed)} fps: ${String(rate)} fps is not offered for ${name}.`,
      );
    }
  }

  for (const [field, range, words, unit] of [
    ['govLength', codec.govLengthRange, 'keyframe interval', 'frames'],
    ['bitrateKbps', codec.bitrateRangeKbps, 'bitrate', 'kbit/s'],
    ['quality', codec.qualityRange, 'quality', ''],
  ] as const) {
    const value = numberOf(draft[field]);
    if (value === null || range === null) continue;
    const fixed = clamp(value, range);
    if (fixed !== value) {
      next[field] = String(fixed);
      notes.push(
        `The ${words} is now ${String(fixed)}${unit ? ` ${unit}` : ''}: ${String(value)} is outside what ${name} offers.`,
      );
    }
  }

  if (draft.rateControl !== '') {
    const mode = codec.rateControls[0];
    if (codec.rateControls.length === 0) next.rateControl = '';
    else if (mode !== undefined && !codec.rateControls.includes(draft.rateControl as RateControl)) {
      next.rateControl = mode;
      notes.push(
        `The rate control is now ${mode.toUpperCase()}: ${draft.rateControl.toUpperCase()} is not offered for ${name}.`,
      );
    }
  }
  return { draft: next, notes };
}

interface EncoderRangeLike {
  min: number;
  max: number;
}

/** A member of an answer as the draft names it. */
const FIELD_OF: Record<string, Field> = {
  encoding: 'encoding',
  width: 'size',
  height: 'size',
  frameRate: 'frameRate',
  govLength: 'govLength',
  bitrateKbps: 'bitrateKbps',
  rateControl: 'rateControl',
  quality: 'quality',
  profile: 'profile',
};

type Load =
  | { status: 'loading' }
  /** The camera has no such stream (a camera with one stream has no sub stream). */
  | { status: 'absent' }
  | { status: 'failed'; message: string }
  | { status: 'ready'; encoder: StreamEncoder };

export interface Tuner {
  role: StreamRole;
  load: Load;
  /** What the camera holds, as last read. */
  base: EncoderValues;
  draft: Draft;
  set: (field: Field, value: string) => void;
  /** The members that differ from what the camera holds. */
  change: EncoderValues;
  problems: Partial<Record<Field, string>>;
  /** The server's word per field, after a refused change. */
  serverProblems: Partial<Record<Field, string>>;
  applying: boolean;
  /** Said after a change of codec: what had to move to stay inside what the new codec offers. */
  adjusted: string[];
  /** Changes the codec in the draft and puts the members it does not allow inside the new codec's offer. */
  switchCodec: (encoding: string) => void;
  /** The last change's answer: what the camera took, with the differences. */
  result: EncoderApplied | null;
  failure: string | null;
  /** True when something differs and nothing is wrong with it. */
  canApply: boolean;
  /** Sets the change and reads it back. The answer, or null when it did not go through (`failure` says why). */
  apply: () => Promise<EncoderApplied | null>;
  revert: () => void;
  /** When the camera was last read (ms since the epoch), or null before the first reading. */
  readAt: number | null;
  /** Reads the camera again now, dropping the kept reading and any unapplied change. */
  refresh: () => void;
  /** The video codec set on this stream by hand, which the wanted codecs leave alone; null for none. */
  byHand: string | null;
  /** True while the hand-set codec is being let go. */
  following: boolean;
  /** Why letting go of the hand-set codec did not go through, or null. */
  followFailure: string | null;
  /** Lets go of the hand-set codec: the next refresh applies the wanted codecs to this stream again. */
  followWanted: () => Promise<void>;
}

export { ENCODER_READ_FOR_MS };

interface Reading {
  encoder: StreamEncoder;
  at: number;
}

// One cache per API client, so a test's fresh client starts empty.
const readings = new WeakMap<object, Map<string, Reading>>();

function readingsOf(api: object): Map<string, Reading> {
  let cache = readings.get(api);
  if (!cache) {
    cache = new Map();
    readings.set(api, cache);
  }
  return cache;
}

/** One stream's encoder: read once (or taken from the last ten minutes' reading), edited as a draft, applied and read back. */
export function useStreamEncoder(owner: EncoderOwner, role: StreamRole, enabled = true): Tuner {
  const api = useApi();
  const ownerKey = 'device' in owner ? `device:${owner.device}` : `adoption:${owner.adoption}`;
  const cacheKey = `${ownerKey}:${role}`;
  const ownerRef = useRef(owner);
  useEffect(() => {
    ownerRef.current = owner;
  });
  const [reads, setReads] = useState(0);
  const [readAt, setReadAt] = useState<number | null>(null);
  const [load, setLoad] = useState<Load>({ status: 'loading' });
  const [base, setBase] = useState<EncoderValues>({});
  const [draft, setDraft] = useState<Draft>(toDraft({}));
  const [applying, setApplying] = useState(false);
  const [result, setResult] = useState<EncoderApplied | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [adjusted, setAdjusted] = useState<string[]>([]);
  const [serverProblems, setServerProblems] = useState<Partial<Record<Field, string>>>({});
  const [following, setFollowing] = useState(false);
  const [followFailure, setFollowFailure] = useState<string | null>(null);

  useEffect(() => {
    if (!enabled) return;
    let current = true;
    const cache = readingsOf(api);
    const show = (reading: Reading) => {
      const values = reading.encoder.current ?? {};
      setBase(values);
      setDraft(toDraft(values));
      setReadAt(reading.at);
      setLoad({ status: 'ready', encoder: reading.encoder });
    };
    const kept = cache.get(cacheKey);
    if (kept && Date.now() - kept.at < ENCODER_READ_FOR_MS) {
      show(kept);
      return;
    }
    api.getStreamEncoder(ownerRef.current, role).then(
      (encoder) => {
        if (!current) return;
        const reading = { encoder, at: Date.now() };
        cache.set(cacheKey, reading);
        show(reading);
      },
      (error: unknown) => {
        if (!current) return;
        if (error instanceof ApiError && error.status === 404) {
          setLoad({ status: 'absent' });
          return;
        }
        const message = describeError(error);
        setLoad({
          status: 'failed',
          message: message.detail ? `${message.title}. ${message.detail}` : message.title,
        });
      },
    );
    return () => {
      current = false;
    };
  }, [api, cacheKey, role, enabled, reads]);

  const refresh = useCallback(() => {
    readingsOf(api).delete(cacheKey);
    setLoad({ status: 'loading' });
    setResult(null);
    setFailure(null);
    setAdjusted([]);
    setServerProblems({});
    setReads((count) => count + 1);
  }, [api, cacheKey]);

  // What the box keeps as the stream's hand-set codec, shown and kept for the next reading.
  const keepByHand = useCallback(
    (videoByHand: string | null) => {
      setLoad((was) =>
        was.status === 'ready' ? { ...was, encoder: { ...was.encoder, videoByHand } } : was,
      );
      const kept = readingsOf(api).get(cacheKey);
      if (kept)
        readingsOf(api).set(cacheKey, { ...kept, encoder: { ...kept.encoder, videoByHand } });
    },
    [api, cacheKey],
  );

  const followWanted = useCallback(async () => {
    const current = ownerRef.current;
    if (!('device' in current)) return;
    setFollowing(true);
    setFollowFailure(null);
    try {
      await api.followWantedVideoCodecs(current.device, role);
      keepByHand(null);
    } catch (error) {
      const message = describeError(error);
      setFollowFailure(message.detail ? `${message.title}. ${message.detail}` : message.title);
    } finally {
      setFollowing(false);
    }
  }, [api, role, keepByHand]);

  const encoder = load.status === 'ready' ? load.encoder : null;
  const codec = encoder ? codecOf(encoder, draft) : undefined;
  const change = useMemo(() => changeOf(base, draft), [base, draft]);
  const problems = useMemo(() => problemsOf(codec, draft, toDraft(base)), [codec, draft, base]);

  const set = useCallback((field: Field, value: string) => {
    setDraft((was) => ({ ...was, [field]: value }));
    setServerProblems((was) => {
      return Object.fromEntries(Object.entries(was).filter(([key]) => key !== field));
    });
  }, []);

  const changeCodec = useCallback(
    (encoding: string) => {
      if (load.status !== 'ready') return;
      const out = switchCodec(load.encoder, draft, encoding);
      setDraft(out.draft);
      setAdjusted(out.notes);
    },
    [load, draft],
  );

  const apply = useCallback(async () => {
    setApplying(true);
    setFailure(null);
    setAdjusted([]);
    setServerProblems({});
    try {
      const answer = await api.setStreamEncoder(ownerRef.current, role, change);
      setResult(answer);
      // A camera that could not be read back is taken to hold what was asked.
      const held = answer.readBack ?? {
        ...base,
        ...Object.fromEntries(
          Object.entries(answer.applied).filter(
            ([, value]) => value !== null && value !== undefined,
          ),
        ),
      };
      setBase(held);
      // What was typed meanwhile is still to be applied; a value the camera changed by itself is not.
      setDraft((now) => changedSince(now, draft, toDraft(held)));
      // What the camera holds now is the reading kept for next time. A camera that could not be
      // read back is read again next time, rather than kept as what was asked.
      const kept = readingsOf(api).get(cacheKey);
      if (answer.readBack === null) readingsOf(api).delete(cacheKey);
      else if (kept)
        readingsOf(api).set(cacheKey, { ...kept, encoder: { ...kept.encoder, current: held } });
      // A codec the camera took on a camera Bullseye keeps is its hand choice: the wanted codecs leave it alone.
      if (
        'device' in ownerRef.current &&
        change.encoding &&
        !answer.differences.some((difference) => difference.field === 'encoding')
      )
        keepByHand(change.encoding);
      return answer;
    } catch (error) {
      const message = describeError(error);
      if (error instanceof ApiError && error.problem.errors) {
        const mapped: Partial<Record<Field, string>> = {};
        for (const item of error.problem.errors) {
          const field = FIELD_OF[item.path];
          if (field) mapped[field] = item.message;
        }
        setServerProblems(mapped);
      }
      setFailure(message.detail ? `${message.title}. ${message.detail}` : message.title);
      return null;
    } finally {
      setApplying(false);
    }
  }, [api, role, change, base, draft, cacheKey, keepByHand]);

  const revert = useCallback(() => {
    setDraft(toDraft(base));
    setAdjusted([]);
    setFailure(null);
    setServerProblems({});
  }, [base]);

  return {
    role,
    load,
    base,
    draft,
    set,
    change,
    problems,
    serverProblems,
    applying,
    adjusted,
    switchCodec: changeCodec,
    result,
    failure,
    canApply: hasChange(change) && Object.keys(problems).length === 0 && !applying,
    apply,
    revert,
    readAt,
    refresh,
    byHand: encoder?.videoByHand ?? null,
    following,
    followFailure,
    followWanted,
  };
}

/** What this browser can do with a codec, in a sentence that leaves the choice to the user. */
export function codecFact(encoding: string): string {
  const name = codecLabel(encoding);
  const probe = PROBE_CODEC[encoding];
  if (probe && canPlay(probe))
    return `This browser can play ${name} without the server transcoding it.`;
  return `This browser cannot play ${name} without the server transcoding it.`;
}

const seconds = (frames: number, fps: number) => Math.round((frames / fps) * 10) / 10;

function measuredText(stream: DeviceStream): string | null {
  const parts: string[] = [];
  if (stream.width != null && stream.height != null) {
    parts.push(`${String(stream.width)}×${String(stream.height)}`);
  }
  if (stream.frameRate != null) parts.push(`${String(stream.frameRate)} fps`);
  if (stream.bitrateKbps != null) parts.push(`${String(stream.bitrateKbps)} kbit/s`);
  if (stream.gopSeconds != null) parts.push(`a keyframe every ${String(stream.gopSeconds)} s`);
  return parts.length > 0 ? parts.join(', ') : null;
}

const rateLabel = (rate: number) => `${String(rate)} fps`;

interface CardProps {
  tuner: Tuner;
  /** The measured values of this stream, from the media core. */
  measured?: DeviceStream;
  /** Apply and Revert on the card (Settings); the wizard has its own buttons. */
  buttons: boolean;
  /** The camera's wanted video codecs, most wanted first: the card says what they come to. */
  wanted?: readonly string[];
}

/** The rows a camera fills: codec, resolution, frame rate, keyframe interval, bitrate, rate control, profile, smart codec. */
const VIDEO_ROWS = 8;

/** One stream's card. */
export function StreamTuneCard({ tuner, measured, buttons, wanted }: CardProps) {
  const { t } = useTranslation('core');
  const { load, draft, set, problems, serverProblems, result } = tuner;
  const title = ROLE_TITLE[tuner.role];
  if (load.status === 'absent') return null;
  // An edit from before Refresh is out of sight under the skeleton: nothing to apply or revert.
  const reading = load.status === 'loading';
  const footer = buttons ? (
    <>
      {/* eslint-disable-next-line bullseye/saving-fields -- useStreamEncoder keeps what was typed since. */}
      <Button
        variant="primary"
        disabled={reading || (!tuner.canApply && !tuner.applying)}
        waiting={tuner.applying}
        onClick={() => {
          void tuner.apply();
        }}
      >
        Apply
      </Button>
      <Button
        disabled={reading || !hasChange(tuner.change) || tuner.applying}
        onClick={tuner.revert}
      >
        Revert
      </Button>
    </>
  ) : undefined;
  if (load.status === 'loading') {
    return (
      // A first read is the rows' skeleton, in the card the answer fills (README › Skeleton).
      <SettingGroup title={title} footer={footer}>
        <SettingRowsSkeleton
          label={title}
          rows={VIDEO_ROWS}
          notes={(measured ? 1 : 0) + (wanted ? 1 : 0)}
        />
      </SettingGroup>
    );
  }
  if (load.status === 'failed') {
    return (
      <SettingGroup title={title}>
        <Callout tone="warning">{load.message}</Callout>
      </SettingGroup>
    );
  }
  const { encoder } = load;
  if (!encoder.adjustable) {
    return (
      <SettingGroup title={title}>
        <Callout tone="info">
          {encoder.notes[0] ?? 'This stream cannot be adjusted over ONVIF.'}
        </Callout>
      </SettingGroup>
    );
  }

  const codec = codecOf(encoder, draft);
  const held = result?.readBack ?? undefined;
  // What the camera did not take as asked, per field of the draft.
  const differs: Partial<Record<Field, string>> = {};
  for (const difference of result?.differences ?? []) {
    const field = FIELD_OF[difference.field];
    if (!field || differs[field]) continue;
    differs[field] = describeDifference(field, difference.actual, held, difference.wanted);
  }

  const encodings = withCurrent(
    encoder.options.map((options) => ({
      value: options.encoding,
      label: codecLabel(options.encoding),
    })),
    draft.encoding,
    (value) => codecLabel(value),
  );
  const sizes = withCurrent(
    (codec?.resolutions ?? [])
      .slice()
      .sort((a, b) => b.width * b.height - a.width * a.height)
      .map((size) => ({
        value: sizeKey(size.width, size.height),
        label: `${String(size.width)}×${String(size.height)}`,
      })),
    draft.size,
    (value) => value.replace('x', '×'),
  );
  const rates =
    codec && codec.frameRates.length > 0
      ? withCurrent(
          codec.frameRates.map((rate) => ({ value: String(rate), label: rateLabel(rate) })),
          draft.frameRate,
          (value) => `${value} fps`,
        )
      : null;
  const profiles =
    codec && codec.profiles.length > 0
      ? withCurrent(
          codec.profiles.map((profile) => ({ value: profile, label: profile })),
          draft.profile,
          (value) => value,
        )
      : null;
  const modes = codec?.rateControls ?? [];
  const fps = numberOf(draft.frameRate);
  const gov = numberOf(draft.govLength);
  const govFact =
    gov !== null && fps !== null && fps > 0
      ? `A keyframe every ${String(seconds(gov, fps))} s at ${String(fps)} fps.`
      : null;
  const measuredLine = measured ? measuredText(measured) : null;
  const fieldProblem = (field: Field) => serverProblems[field] ?? problems[field];

  // A note under a control: what the camera holds instead (a warning), or a short fact.
  const differ = (field: Field) =>
    differs[field] ? <span className={styles.differs}>{differs[field]}</span> : undefined;
  const sizeNote =
    differs.size ??
    (draft.size !== '' && sizes.length <= 1
      ? `The camera lists no other sizes for ${codecLabel(draft.encoding || codec?.encoding || 'H264')}.`
      : undefined);

  return (
    <SettingGroup title={title} footer={footer}>
      {measuredLine && <SettingNote>Measured now: {measuredLine}.</SettingNote>}
      {wanted && tuner.byHand !== null ? (
        <SettingRow
          label={t('streamTune.wantedCodecs')}
          labelFor="group"
          info={t('streamTune.wantedCodecsInfo')}
          note={
            tuner.followFailure ?? t('streamTune.setByHand', { codec: codecLabel(tuner.byHand) })
          }
        >
          <Button
            waiting={tuner.following}
            onClick={() => {
              void tuner.followWanted();
            }}
          >
            {t('streamTune.followWanted')}
          </Button>
        </SettingRow>
      ) : wanted ? (
        <SettingNote>
          Wanted video codecs:{' '}
          {wantedLine(
            pickWanted(
              wanted,
              encoder.options.map((options) => options.encoding),
              tuner.base.encoding,
            ),
          )}
          .
        </SettingNote>
      ) : null}
      {encoder.shared && (
        <SettingNote>
          {`This setting is shared with the ${tuner.role === 'main' ? 'sub' : 'main'} stream on this camera: a change here changes both.`}
        </SettingNote>
      )}
      <SettingRow
        kind="choice"
        summary={
          encodings.find((option) => option.value === draft.encoding)?.label ?? draft.encoding
        }
        label="Codec"
        labelFor="group"
        info="The codec is your choice. A browser that cannot play it gets the stream transcoded by the server, which costs processor time."
        error={fieldProblem('encoding')}
        note={
          <>
            <span>{codecFact(draft.encoding || codec?.encoding || 'H264')}</span>
            {differ('encoding')}
            {tuner.adjusted.length > 0 && (
              <ul className={styles.notes} aria-label="Changed with the codec">
                {tuner.adjusted.map((note) => (
                  <li key={note}>{note}</li>
                ))}
              </ul>
            )}
          </>
        }
      >
        <Select
          label={`${title} codec`}
          hideLabel
          options={encodings}
          value={draft.encoding}
          onChange={(event) => {
            tuner.switchCodec(event.target.value);
          }}
          invalid={Boolean(fieldProblem('encoding'))}
        />
      </SettingRow>

      <SettingRow
        kind="choice"
        summary={sizes.find((option) => option.value === draft.size)?.label ?? draft.size}
        label="Resolution"
        labelFor="group"
        error={fieldProblem('size')}
        note={
          sizeNote && <span className={differs.size ? styles.differs : undefined}>{sizeNote}</span>
        }
      >
        <Select
          label={`${title} resolution`}
          hideLabel
          options={sizes}
          value={draft.size}
          onChange={(event) => {
            set('size', event.target.value);
          }}
          invalid={Boolean(fieldProblem('size'))}
        />
      </SettingRow>

      <SettingRow
        kind="choice"
        summary={
          rates
            ? (rates.find((option) => option.value === draft.frameRate)?.label ?? draft.frameRate)
            : t('settingRow.fps', { rate: draft.frameRate })
        }
        label="Frame rate"
        labelFor="group"
        error={fieldProblem('frameRate')}
        note={differ('frameRate')}
      >
        {rates ? (
          <Select
            label={`${title} frame rate`}
            hideLabel
            options={rates}
            value={draft.frameRate}
            onChange={(event) => {
              set('frameRate', event.target.value);
            }}
            invalid={Boolean(fieldProblem('frameRate'))}
          />
        ) : (
          <NumberField
            label={`${title} frame rate`}
            hideLabel
            unit="fps"
            value={draft.frameRate}
            min={codec?.frameRateRange?.min}
            max={codec?.frameRateRange?.max}
            step="any"
            invalid={Boolean(fieldProblem('frameRate'))}
            onChange={(value) => {
              set('frameRate', value);
            }}
          />
        )}
      </SettingRow>

      <SettingRow
        label="Keyframe interval"
        labelFor="group"
        info="The keyframe interval (GOP) is the number of frames between full pictures. Playback can only start at one, and the server can only cut footage at one. A short interval (about 1 s) makes a tile start faster; a long one saves space."
        error={fieldProblem('govLength')}
        note={
          <>
            {govFact && <span>{govFact}</span>}
            {differ('govLength')}
          </>
        }
      >
        <NumberField
          label={`${title} keyframe interval`}
          hideLabel
          unit="frames"
          value={draft.govLength}
          min={codec?.govLengthRange?.min}
          max={codec?.govLengthRange?.max}
          invalid={Boolean(fieldProblem('govLength'))}
          onChange={(value) => {
            set('govLength', value);
          }}
        />
      </SettingRow>

      <SettingRow
        label="Bitrate"
        labelFor="group"
        error={fieldProblem('bitrateKbps')}
        note={differ('bitrateKbps')}
      >
        <NumberField
          label={`${title} bitrate`}
          hideLabel
          unit="kbit/s"
          value={draft.bitrateKbps}
          min={codec?.bitrateRangeKbps?.min}
          max={codec?.bitrateRangeKbps?.max}
          invalid={Boolean(fieldProblem('bitrateKbps'))}
          onChange={(value) => {
            set('bitrateKbps', value);
          }}
        />
      </SettingRow>

      {modes.length > 1 && (
        <SettingRow
          {...segmentedKind(
            modes.map((mode) => ({ value: mode, label: mode.toUpperCase() })),
            draft.rateControl || modes[0] || '',
          )}
          label="Rate control"
          labelFor="group"
          info="VBR lets the bitrate follow the scene and keeps the quality even; CBR holds the bitrate steady."
          note={differ('rateControl')}
        >
          <SegmentedControl
            label={`${title} rate control`}
            value={(draft.rateControl || modes[0]) as RateControl}
            options={modes.map((mode) => ({ value: mode, label: mode.toUpperCase() }))}
            onChange={(value) => {
              set('rateControl', value);
            }}
          />
        </SettingRow>
      )}

      {codec?.qualityRange && draft.quality !== '' && (
        <SettingRow
          label="Quality"
          labelFor="group"
          error={fieldProblem('quality')}
          note={differ('quality')}
        >
          <NumberField
            label={`${title} quality`}
            hideLabel
            value={draft.quality}
            min={codec.qualityRange.min}
            max={codec.qualityRange.max}
            step="any"
            invalid={Boolean(fieldProblem('quality'))}
            onChange={(value) => {
              set('quality', value);
            }}
          />
        </SettingRow>
      )}

      {profiles && (
        <SettingRow
          kind="choice"
          summary={
            profiles.find((option) => option.value === draft.profile)?.label ?? draft.profile
          }
          label="Profile"
          labelFor="group"
          note={differ('profile')}
        >
          <Select
            label={`${title} profile`}
            hideLabel
            options={profiles}
            value={draft.profile}
            onChange={(event) => {
              set('profile', event.target.value);
            }}
          />
        </SettingRow>
      )}

      <SettingRow
        label="Smart codec (H.265+)"
        labelFor="group"
        info={
          <>
            <span className={styles.tipLine}>
              Not adjustable over ONVIF. It is set in the camera’s own web page.
            </span>
            {encoder.notes.map((note) => (
              <span key={note} className={styles.tipLine}>
                {note}
              </span>
            ))}
          </>
        }
      >
        <span className={styles.fixedValue}>Set on the camera</span>
      </SettingRow>

      <Status className={styles.message}>{appliedMessage(result)}</Status>
      <ErrorAlert className={styles.error}>{tuner.failure}</ErrorAlert>
    </SettingGroup>
  );
}

/** The options, with the current value added when the camera does not list it, so the field can show it. */
function withCurrent(
  options: { value: string; label: string }[],
  current: string,
  label: (value: string) => string,
) {
  return current === '' || options.some((option) => option.value === current)
    ? options
    : [{ value: current, label: label(current) }, ...options];
}

const FIELD_WORDS: Record<Field, string> = {
  encoding: 'codec',
  size: 'resolution',
  frameRate: 'frame rate',
  govLength: 'keyframe interval',
  bitrateKbps: 'bitrate',
  rateControl: 'rate control',
  quality: 'quality',
  profile: 'profile',
};

function describeDifference(
  field: Field,
  actual: string,
  held: EncoderValues | undefined,
  wanted: string,
): string {
  let shown = actual;
  if (field === 'size' && held) shown = `${text(held.width)}×${text(held.height)}`;
  else if (field === 'encoding') shown = codecLabel(actual);
  else if (field === 'frameRate') shown = `${actual} fps`;
  else if (field === 'bitrateKbps') shown = `${actual} kbit/s`;
  else if (field === 'govLength') shown = `${actual} frames`;
  const asked = field === 'frameRate' ? `${wanted} fps` : wanted;
  return `The camera holds ${shown} for the ${FIELD_WORDS[field]}, not ${asked}.`;
}

function appliedMessage(result: EncoderApplied | null): string | null {
  if (!result) return null;
  if (result.readBack === null) {
    return `Applied. ${result.note ?? 'The camera could not be read back.'}${result.restartExpected ? ' The stream restarts.' : ''}`;
  }
  const parts = [
    result.differences.length > 0
      ? 'Applied. The camera did not take everything as asked; what it holds is shown.'
      : 'Applied. The camera holds the new settings.',
  ];
  if (result.restartExpected) {
    parts.push(
      'The stream restarts. Recording goes on with a new file from the next keyframe, so expect a gap of about a second.',
    );
  }
  return parts.join(' ');
}

export interface StreamTunePanelProps {
  owner: EncoderOwner;
  /** The streams to show: both of a camera with two. */
  roles: readonly StreamRole[];
  /** The media core's measured streams, to show beside the settings. */
  measured?: readonly DeviceStream[];
  /**
   * The camera's wanted codecs, most wanted first: each stream says what they come
   * to, and Refresh has the server apply them before the camera is read again.
   */
  wanted?: { video: readonly string[]; audio: readonly string[] };
  /** Shown after the streams: the wanted camera settings group of a camera's panel. */
  children?: ReactNode;
}

/** The camera panel's Streams tab: a card per stream, each with its own Apply and Revert. */
export function StreamTunePanel({
  owner,
  roles,
  measured,
  wanted,
  children,
}: StreamTunePanelProps) {
  const api = useApi();
  const main = useStreamEncoder(owner, 'main');
  const sub = useStreamEncoder(owner, 'sub', roles.includes('sub'));
  // Refresh reads the audio encoders again too.
  const [reads, setReads] = useState(0);
  const [applying, setApplying] = useState(false);
  const tuners = roles.includes('sub') ? [main, sub] : [main];
  const loading = applying || tuners.some((tuner) => tuner.load.status === 'loading');
  // The reading that is on its way is one Refresh asked for, not a first read.
  const [pressed, setPressed] = useState(false);
  if (pressed && !loading) setPressed(false);
  const busy = tuners.some((tuner) => tuner.applying);
  const readAgain = () => {
    for (const tuner of tuners) tuner.refresh();
    setReads((count) => count + 1);
  };
  // With wanted codecs, Refresh is the camera's refresh: the server applies them first.
  const applyWanted =
    'device' in owner && wanted && (wanted.video.length > 0 || wanted.audio.length > 0)
      ? owner.device
      : null;
  // The oldest reading shown: what Refresh brings up to date.
  const times = tuners.map((tuner) => tuner.readAt).filter((at): at is number => at !== null);
  const readAt = times.length > 0 ? Math.min(...times) : null;
  return (
    <CompactRows value>
      <div className={styles.cards}>
        <div className={styles.readLine}>
          <SettingNote>
            {/* While it reads again, the last words stay and Refresh turns busy (README rule 24). */}
            {readAt === null
              ? loading
                ? null
                : 'Not read from the camera.'
              : `Read from the camera at ${formatClock(readAt)}.`}
          </SettingNote>
          <Button
            variant="link"
            // A first read is nobody's press: its wait is the cards' skeletons.
            waiting={applying || busy || (loading && pressed)}
            onClick={() => {
              setPressed(true);
              if (applyWanted === null) {
                readAgain();
                return;
              }
              setApplying(true);
              // A refusal leaves the camera as it was; the reads below show what it holds.
              void api
                .refreshCameraAudio(applyWanted)
                .catch(() => undefined)
                .finally(() => {
                  setApplying(false);
                  readAgain();
                });
            }}
          >
            Refresh
          </Button>
        </div>
        {tuners.map((tuner) => (
          <Fragment key={tuner.role}>
            <StreamTuneCard
              tuner={tuner}
              measured={measured?.find((stream) => stream.role === tuner.role)}
              buttons
              {...(wanted ? { wanted: wanted.video } : {})}
            />
            {'device' in owner && tuner.load.status !== 'absent' && (
              <AudioEncoderCard
                deviceId={owner.device}
                role={tuner.role}
                reads={reads}
                {...(wanted ? { wanted: wanted.audio } : {})}
              />
            )}
          </Fragment>
        ))}
        {children}
      </div>
    </CompactRows>
  );
}

export interface StreamTuneStepProps {
  owner: EncoderOwner;
  /** One role for a camera with one stream. */
  roles: readonly StreamRole[];
  /** Leave the step as it is: the default action. */
  onSkip: () => void;
  /** Go on after a change was applied. */
  onDone: () => void;
}

/**
 * The wizard's Tune step: the same cards, prefilled from the camera. Skip is the default and goes on at
 * once. "Apply and continue" applies the changed streams; if the camera did not take everything as
 * asked, the step stays to show what it holds, and the button becomes "Continue".
 */
export function StreamTuneStep({ owner, roles, onSkip, onDone }: StreamTuneStepProps) {
  const main = useStreamEncoder(owner, 'main');
  const sub = useStreamEncoder(owner, 'sub', roles.includes('sub'));
  const tuners = roles.includes('sub') ? [main, sub] : [main];
  const [applied, setApplied] = useState(false);
  const [busy, setBusy] = useState(false);
  const changed = tuners.some((tuner) => hasChange(tuner.change));
  const ready = tuners.every((tuner) => tuner.load.status === 'ready');
  const wrong = tuners.some((tuner) => Object.keys(tuner.problems).length > 0);

  async function applyAndContinue() {
    setBusy(true);
    const answers: (EncoderApplied | null)[] = [];
    for (const tuner of tuners) {
      if (hasChange(tuner.change)) answers.push(await tuner.apply());
    }
    setBusy(false);
    if (answers.some((answer) => answer === null)) return;
    // The camera took everything as asked: nothing to look at. Otherwise the step stays to show what it holds.
    if (answers.every((answer) => answer?.differences.length === 0)) onDone();
    else setApplied(true);
  }

  return (
    <div className={styles.step}>
      <p className={styles.stepIntro}>
        These are the settings the camera offers for its streams. Change them here, or skip: they
        can be changed later in the camera&apos;s settings.
      </p>
      <CompactRows value>
        <div className={styles.cards}>
          <SavingFields busy={busy}>
            {tuners.map((tuner) => (
              <StreamTuneCard key={tuner.role} tuner={tuner} buttons={false} />
            ))}
          </SavingFields>
        </div>
      </CompactRows>
      <div className={styles.actions}>
        {applied ? (
          <Button variant="primary" onClick={onDone}>
            Continue
          </Button>
        ) : (
          <>
            <Button variant="primary" onClick={onSkip} disabled={busy}>
              Skip
            </Button>
            <Button
              disabled={!ready || !changed || wrong}
              waiting={busy}
              onClick={() => {
                void applyAndContinue();
              }}
            >
              Apply and continue
            </Button>
          </>
        )}
      </div>
    </div>
  );
}

/** The wizard's Tune step as a window of its own, between Assign streams and Test streams. */
export function TuneStep({
  adoption,
  onClose,
  onSkip,
  onDone,
}: {
  adoption: Adoption;
  onClose: () => void;
  onSkip: () => void;
  onDone: () => void;
}) {
  const oneStream = adoption.roles.mainProfileToken === adoption.roles.subProfileToken;
  return (
    <Modal title="Tune streams" onClose={onClose}>
      <StreamTuneStep
        owner={{ adoption: adoption.id }}
        roles={oneStream ? ['main'] : ['main', 'sub']}
        onSkip={onSkip}
        onDone={onDone}
      />
    </Modal>
  );
}
