import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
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
import { Card } from '../components/Card';
import { InfoTip } from '../components/InfoTip';
import { Modal } from '../components/Modal';
import { NumberField } from '../components/NumberField';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import { Status } from '../components/Status';
import { canPlay, codecWords } from '../video/codecs';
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
}

/** One stream's encoder: read once, edited as a draft, applied and read back. */
export function useStreamEncoder(owner: EncoderOwner, role: StreamRole, enabled = true): Tuner {
  const api = useApi();
  const ownerKey = 'device' in owner ? `device:${owner.device}` : `adoption:${owner.adoption}`;
  const ownerRef = useRef(owner);
  useEffect(() => {
    ownerRef.current = owner;
  });
  const [load, setLoad] = useState<Load>({ status: 'loading' });
  const [base, setBase] = useState<EncoderValues>({});
  const [draft, setDraft] = useState<Draft>(toDraft({}));
  const [applying, setApplying] = useState(false);
  const [result, setResult] = useState<EncoderApplied | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [adjusted, setAdjusted] = useState<string[]>([]);
  const [serverProblems, setServerProblems] = useState<Partial<Record<Field, string>>>({});

  useEffect(() => {
    if (!enabled) return;
    let current = true;
    api.getStreamEncoder(ownerRef.current, role).then(
      (encoder) => {
        if (!current) return;
        const values = encoder.current ?? {};
        setBase(values);
        setDraft(toDraft(values));
        setLoad({ status: 'ready', encoder });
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
  }, [api, ownerKey, role, enabled]);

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
      setDraft(toDraft(held));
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
  }, [api, role, change, base]);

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
}

/** One stream's card. */
export function StreamTuneCard({ tuner, measured, buttons }: CardProps) {
  const { load, draft, set, problems, serverProblems, result } = tuner;
  const title = ROLE_TITLE[tuner.role];
  if (load.status === 'absent') return null;
  if (load.status === 'loading') {
    return (
      <Card title={title}>
        <Status>{`Reading the ${title.toLowerCase()} from the camera…`}</Status>
      </Card>
    );
  }
  if (load.status === 'failed') {
    return (
      <Card title={title}>
        <Callout tone="warning">{load.message}</Callout>
      </Card>
    );
  }
  const { encoder } = load;
  if (!encoder.adjustable) {
    return (
      <Card title={title}>
        <Callout tone="info">
          {encoder.notes[0] ?? 'This stream cannot be adjusted over ONVIF.'}
        </Callout>
      </Card>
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
      ? `A keyframe every ${String(seconds(gov, fps))} s at ${String(fps)} fps. A short interval (about 1 s) makes a tile start faster; a long one saves space.`
      : 'A short interval (about 1 s) makes a tile start faster; a long one saves space.';
  const measuredLine = measured ? measuredText(measured) : null;
  const fieldProblem = (field: Field) => serverProblems[field] ?? problems[field];

  return (
    <Card title={title}>
      <div className={styles.card}>
        {measuredLine && <p className={styles.measured}>Measured now: {measuredLine}.</p>}
        {encoder.shared && (
          <p className={styles.fact}>
            {`This setting is shared with the ${tuner.role === 'main' ? 'sub' : 'main'} stream on this camera: a change here changes both.`}
          </p>
        )}
        <div className={styles.fields}>
          <div className={styles.field}>
            <Select
              label={`${title} codec`}
              options={encodings}
              value={draft.encoding}
              onChange={(event) => {
                tuner.switchCodec(event.target.value);
              }}
              invalid={Boolean(fieldProblem('encoding'))}
            />
            <p className={styles.fact}>{codecFact(draft.encoding || codec?.encoding || 'H264')}</p>
            {differs.encoding && <p className={styles.differs}>{differs.encoding}</p>}
            {tuner.adjusted.length > 0 && (
              <ul className={styles.notes} aria-label="Changed with the codec">
                {tuner.adjusted.map((note) => (
                  <li key={note}>{note}</li>
                ))}
              </ul>
            )}
          </div>

          <div className={styles.field}>
            <Select
              label={`${title} resolution`}
              options={sizes}
              value={draft.size}
              onChange={(event) => {
                set('size', event.target.value);
              }}
              invalid={Boolean(fieldProblem('size'))}
            />
            {fieldProblem('size') && <p className={styles.error}>{fieldProblem('size')}</p>}
            {draft.size !== '' && sizes.length <= 1 && (
              <p className={styles.fact}>
                {`The camera lists no other sizes for ${codecLabel(draft.encoding || codec?.encoding || 'H264')}.`}
              </p>
            )}
            {differs.size && <p className={styles.differs}>{differs.size}</p>}
          </div>

          <div className={styles.field}>
            {rates ? (
              <Select
                label={`${title} frame rate`}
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
                unit="fps"
                value={draft.frameRate}
                min={codec?.frameRateRange?.min}
                max={codec?.frameRateRange?.max}
                step="any"
                error={fieldProblem('frameRate')}
                onChange={(value) => {
                  set('frameRate', value);
                }}
              />
            )}
            {rates && fieldProblem('frameRate') && (
              <p className={styles.error}>{fieldProblem('frameRate')}</p>
            )}
            {differs.frameRate && <p className={styles.differs}>{differs.frameRate}</p>}
          </div>

          <div className={styles.field}>
            <NumberField
              label={`${title} keyframe interval`}
              unit="frames"
              value={draft.govLength}
              min={codec?.govLengthRange?.min}
              max={codec?.govLengthRange?.max}
              error={fieldProblem('govLength')}
              onChange={(value) => {
                set('govLength', value);
              }}
            />
            <p className={styles.fact}>
              {govFact}{' '}
              <InfoTip about="the keyframe interval">
                The keyframe interval (GOP) is the number of frames between full pictures. Playback
                can only start at one, and the server can only cut footage at one.
              </InfoTip>
            </p>
            {differs.govLength && <p className={styles.differs}>{differs.govLength}</p>}
          </div>

          <div className={styles.field}>
            <NumberField
              label={`${title} bitrate`}
              unit="kbit/s"
              value={draft.bitrateKbps}
              min={codec?.bitrateRangeKbps?.min}
              max={codec?.bitrateRangeKbps?.max}
              error={fieldProblem('bitrateKbps')}
              onChange={(value) => {
                set('bitrateKbps', value);
              }}
            />
            {differs.bitrateKbps && <p className={styles.differs}>{differs.bitrateKbps}</p>}
          </div>

          {modes.length > 1 && (
            <div className={styles.field}>
              <span className={styles.fieldLabel}>Rate control</span>
              <SegmentedControl
                label={`${title} rate control`}
                value={(draft.rateControl || modes[0]) as RateControl}
                options={modes.map((mode) => ({ value: mode, label: mode.toUpperCase() }))}
                onChange={(value) => {
                  set('rateControl', value);
                }}
              />
              {differs.rateControl && <p className={styles.differs}>{differs.rateControl}</p>}
            </div>
          )}

          {codec?.qualityRange && draft.quality !== '' && (
            <div className={styles.field}>
              <NumberField
                label={`${title} quality`}
                value={draft.quality}
                min={codec.qualityRange.min}
                max={codec.qualityRange.max}
                step="any"
                error={fieldProblem('quality')}
                onChange={(value) => {
                  set('quality', value);
                }}
              />
              {differs.quality && <p className={styles.differs}>{differs.quality}</p>}
            </div>
          )}

          {profiles && (
            <div className={styles.field}>
              <Select
                label={`${title} profile`}
                options={profiles}
                value={draft.profile}
                onChange={(event) => {
                  set('profile', event.target.value);
                }}
              />
              {differs.profile && <p className={styles.differs}>{differs.profile}</p>}
            </div>
          )}
        </div>

        <dl className={styles.readOnly}>
          <div className={styles.readOnlyRow}>
            <dt>Smart codec (H.265+)</dt>
            <dd>Not adjustable over ONVIF. It is set in the camera&apos;s own web page.</dd>
          </div>
        </dl>
        {encoder.notes.length > 0 && (
          <ul className={styles.notes}>
            {encoder.notes.map((note) => (
              <li key={note}>{note}</li>
            ))}
          </ul>
        )}

        <Status className={styles.message}>{appliedMessage(result)}</Status>
        <ErrorAlert className={styles.error}>{tuner.failure}</ErrorAlert>
        {buttons && (
          <div className={styles.actions}>
            <Button
              variant="primary"
              disabled={!tuner.canApply}
              onClick={() => {
                void tuner.apply();
              }}
            >
              {tuner.applying ? 'Applying…' : 'Apply'}
            </Button>
            <Button disabled={!hasChange(tuner.change) || tuner.applying} onClick={tuner.revert}>
              Revert
            </Button>
          </div>
        )}
      </div>
    </Card>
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
}

/** The camera panel's Streams tab: a card per stream, each with its own Apply and Revert. */
export function StreamTunePanel({ owner, roles, measured }: StreamTunePanelProps) {
  const main = useStreamEncoder(owner, 'main');
  const sub = useStreamEncoder(owner, 'sub', roles.includes('sub'));
  const tuners = roles.includes('sub') ? [main, sub] : [main];
  return (
    <div className={styles.cards}>
      {tuners.map((tuner) => (
        <StreamTuneCard
          key={tuner.role}
          tuner={tuner}
          measured={measured?.find((stream) => stream.role === tuner.role)}
          buttons
        />
      ))}
    </div>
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
      <div className={styles.cards}>
        {tuners.map((tuner) => (
          <StreamTuneCard key={tuner.role} tuner={tuner} buttons={false} />
        ))}
      </div>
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
              disabled={!ready || !changed || wrong || busy}
              onClick={() => {
                void applyAndContinue();
              }}
            >
              {busy ? 'Applying…' : 'Apply and continue'}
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
