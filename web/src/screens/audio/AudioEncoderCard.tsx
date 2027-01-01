import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type {
  AudioEncoder,
  AudioEncoderApplied,
  AudioEncoderOption,
  AudioEncoderValues,
  AudioEncoding,
  StreamRole,
} from '../../api/types';
import { AUDIO_ENCODINGS } from '../../api/types';
import { audioCodecWords } from '../../audio/audioWords';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { changedSince } from '../../components/changedSince';
import { InfoTip } from '../../components/InfoTip';
import { Select } from '../../components/Select';
import {
  SettingGroup,
  SettingNote,
  SettingRow,
  SettingRowsSkeleton,
} from '../../components/SettingRow';
import { Status } from '../../components/Status';
import { ErrorAlert } from '../ErrorAlert';
import { describeError } from '../errors';
import { ENCODER_READ_FOR_MS } from '../encoderReading';
import { pickWanted, wantedLine } from '../../api/wantedCodecs';
import styles from './AudioEncoderCard.module.css';

export const AAC_RECOMMENDED =
  'AAC is recommended: every browser plays it without Bullseye converting it.';

/** The rows an encoder fills: encoding, sample rate and bitrate. */
const AUDIO_ROWS = 3;

const ROLE_TITLE: Record<StreamRole, string> = {
  main: 'Main stream audio',
  sub: 'Sub stream audio',
};

type Field = 'encoding' | 'sampleRateKhz' | 'bitrateKbps';
const FIELDS: readonly Field[] = ['encoding', 'sampleRateKhz', 'bitrateKbps'];
const FIELD_WORDS: Record<Field, string> = {
  encoding: 'encoding',
  sampleRateKhz: 'sample rate',
  bitrateKbps: 'bitrate',
};

const isEncoding = (value: string): value is AudioEncoding =>
  (AUDIO_ENCODINGS as readonly string[]).includes(value);

const kHz = (value: number | string) => `${String(value)} kHz`;
const kbps = (value: number | string) => `${String(value)} kbit/s`;

/** A member as the card says it: "G.711", "16 kHz", "64 kbit/s". */
function valueWords(field: Field, value: string): string {
  if (field === 'encoding') return audioCodecWords(value);
  return field === 'sampleRateKhz' ? kHz(value) : kbps(value);
}

/** The members of the draft that differ from what the camera holds: only those are sent. */
export function audioChange(base: AudioEncoderValues, draft: AudioEncoderValues) {
  const change: AudioEncoderValues = {};
  if (draft.encoding !== undefined && draft.encoding !== base.encoding) {
    change.encoding = draft.encoding;
  }
  if (draft.sampleRateKhz !== undefined && draft.sampleRateKhz !== base.sampleRateKhz) {
    change.sampleRateKhz = draft.sampleRateKhz;
  }
  if (draft.bitrateKbps !== undefined && draft.bitrateKbps !== base.bitrateKbps) {
    change.bitrateKbps = draft.bitrateKbps;
  }
  return change;
}

/** A new encoding in the draft, with the rate and bitrate moved inside what it offers. */
export function switchAudioEncoding(
  options: readonly AudioEncoderOption[],
  draft: AudioEncoderValues,
  encoding: AudioEncoding,
): AudioEncoderValues {
  const offered = options.find((option) => option.encoding === encoding);
  const keep = (value: number | undefined, choices: readonly number[] | undefined) =>
    !choices || choices.length === 0 || (value !== undefined && choices.includes(value))
      ? value
      : choices[0];
  return {
    encoding,
    sampleRateKhz: keep(draft.sampleRateKhz, offered?.sampleRatesKhz),
    bitrateKbps: keep(draft.bitrateKbps, offered?.bitratesKbps),
  };
}

const pick = (values: AudioEncoderValues, fields: readonly Field[]): AudioEncoderValues =>
  Object.fromEntries(fields.map((field) => [field, values[field]]));

/** A draft with the rate and bitrate its encoding does not offer put back to those the camera holds. */
function offeredOf(
  options: readonly AudioEncoderOption[],
  draft: AudioEncoderValues,
  held: AudioEncoderValues,
): AudioEncoderValues {
  const offered = options.find((option) => option.encoding === draft.encoding);
  const fits = (value: number | undefined, choices: readonly number[] = []) =>
    choices.length === 0 || (value !== undefined && choices.includes(value));
  return {
    ...draft,
    ...(fits(draft.sampleRateKhz, offered?.sampleRatesKhz)
      ? {}
      : { sampleRateKhz: held.sampleRateKhz }),
    ...(fits(draft.bitrateKbps, offered?.bitratesKbps) ? {} : { bitrateKbps: held.bitrateKbps }),
  };
}

type Load =
  | { status: 'loading' }
  /** Nothing to show: no such stream, no audio input, or a user who may not tune it. */
  | { status: 'hidden' }
  | { status: 'failed'; message: string }
  | { status: 'ready'; encoder: AudioEncoder };

interface Reading {
  encoder: AudioEncoder;
  at: number;
}

// One cache per API client, as the video encoder's: a reading over ONVIF is slow.
const readings = new WeakMap<object, Map<string, Reading>>();

function readingsOf(api: object): Map<string, Reading> {
  let cache = readings.get(api);
  if (!cache) {
    cache = new Map();
    readings.set(api, cache);
  }
  return cache;
}

/** One stream's audio encoder: read once (or from the last ten minutes' reading), edited, applied. */
function useAudioEncoder(deviceId: string, role: StreamRole, enabled: boolean, reads: number) {
  const api = useApi();
  const key = `${deviceId}:${role}`;
  const [load, setLoad] = useState<Load>({ status: enabled ? 'loading' : 'hidden' });
  const [base, setBase] = useState<AudioEncoderValues>({});
  const [draft, setDraft] = useState<AudioEncoderValues>({});
  const [applying, setApplying] = useState(false);
  const [result, setResult] = useState<AudioEncoderApplied | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [fieldErrors, setFieldErrors] = useState<Partial<Record<Field, string>>>({});
  const [seenReads, setSeenReads] = useState(reads);

  const droppedFor = useRef(reads);

  if (reads !== seenReads) {
    // The panel's Refresh: read the camera again (the effect drops the kept reading), and drop any edit.
    setSeenReads(reads);
    setLoad({ status: enabled ? 'loading' : 'hidden' });
    setResult(null);
    setFailure(null);
    setFieldErrors({});
  }

  useEffect(() => {
    if (!enabled) return;
    let current = true;
    const cache = readingsOf(api);
    if (droppedFor.current !== seenReads) {
      droppedFor.current = seenReads;
      cache.delete(key);
    }
    const show = (encoder: AudioEncoder) => {
      if (encoder.state === 'none') {
        setLoad({ status: 'hidden' });
        return;
      }
      const values = encoder.current ?? {};
      setBase(values);
      setDraft(values);
      setLoad({ status: 'ready', encoder });
    };
    const kept = cache.get(key);
    if (kept && Date.now() - kept.at < ENCODER_READ_FOR_MS) {
      show(kept.encoder);
      return;
    }
    api.getAudioEncoder(deviceId, role).then(
      (encoder) => {
        if (!current) return;
        cache.set(key, { encoder, at: Date.now() });
        show(encoder);
      },
      (error: unknown) => {
        if (!current) return;
        if (error instanceof ApiError && (error.status === 404 || error.status === 403)) {
          setLoad({ status: 'hidden' });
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
  }, [api, deviceId, role, key, enabled, seenReads]);

  const change = useMemo(() => audioChange(base, draft), [base, draft]);

  /** Sends a change and keeps what the camera holds after it. */
  const send = useCallback(
    async (values: AudioEncoderValues) => {
      const options = load.status === 'ready' ? load.encoder.options : [];
      setApplying(true);
      setFailure(null);
      setFieldErrors({});
      try {
        const answer = await api.putAudioEncoder(deviceId, role, values);
        setResult(answer);
        // A camera that could not be read back is taken to hold what was asked.
        const held = answer.applied ?? { ...base, ...values };
        setBase(held);
        // What was chosen and not sent is still to be applied: before this was sent ("Switch to
        // AAC" sends the encoding alone) as well as since.
        const sent = {
          ...base,
          ...pick(
            draft,
            FIELDS.filter((field) => field in values),
          ),
        };
        setDraft((now) => offeredOf(options, changedSince(now, sent, held), held));
        if (load.status === 'ready') {
          // The stream is on now (a stream turned on included), holding what was read back.
          const encoder: AudioEncoder = {
            ...load.encoder,
            state: 'on',
            current: held,
            // The server's rule for what the camera now holds: not AAC, and AAC offered.
            recommendAac:
              held.encoding !== 'AAC' &&
              load.encoder.options.some((option) => option.encoding === 'AAC'),
            notes: [],
          };
          // A camera that could not be read back is read again next time.
          if (answer.applied === null) readingsOf(api).delete(key);
          else readingsOf(api).set(key, { encoder, at: Date.now() });
          setLoad({ status: 'ready', encoder });
        }
      } catch (error) {
        const message = describeError(error);
        if (error instanceof ApiError && error.problem.errors) {
          const mapped: Partial<Record<Field, string>> = {};
          for (const item of error.problem.errors) {
            const field = FIELDS.find((one) => one === item.path);
            if (field) mapped[field] = item.message;
          }
          setFieldErrors(mapped);
        }
        setResult(null);
        setFailure(message.detail ? `${message.title}. ${message.detail}` : message.title);
      } finally {
        setApplying(false);
      }
    },
    [api, deviceId, role, base, draft, key, load],
  );

  return {
    load,
    base,
    draft,
    // An edit makes the last answer old: its notes of what the camera kept go.
    setDraft: (next: AudioEncoderValues) => {
      setDraft(next);
      setResult(null);
    },
    change,
    applying,
    result,
    failure,
    fieldErrors,
    send,
    revert: () => {
      setDraft(base);
      setResult(null);
      setFailure(null);
      setFieldErrors({});
    },
  };
}

function appliedMessage(result: AudioEncoderApplied | null): string | null {
  if (!result) return null;
  if (result.applied === null) return 'Applied. The camera could not be read back.';
  return result.differences.length > 0
    ? 'Applied. The camera did not take everything as asked; what it holds is shown.'
    : 'Applied. The camera holds the new settings.';
}

/** The options, with the current value added when the camera does not list it. */
function choices<T extends string | number>(
  offered: readonly T[],
  current: T | undefined,
  label: (value: T) => string,
) {
  const list = offered.map((value) => ({ value: String(value), label: label(value) }));
  return current === undefined || offered.includes(current)
    ? list
    : [{ value: String(current), label: label(current) }, ...list];
}

export interface AudioEncoderCardProps {
  deviceId: string;
  role: StreamRole;
  /** Goes up with the panel's Refresh: the camera is read again. */
  reads?: number;
  /** The camera's wanted audio codecs, most wanted first: the card says what they come to. */
  wanted?: readonly string[];
}

/**
 * A stream's audio encoder, under its video card in a camera's Streams tab: the encoding, sample
 * rate and bitrate the camera offers, with Apply and Revert, "Switch to AAC" where AAC is offered
 * and not used, and "Turn on audio" for a stream that carries none where the camera allows it. A
 * stream of a camera with no audio input, and a user who may not tune streams, get no card.
 */
export function AudioEncoderCard({ deviceId, role, reads = 0, wanted }: AudioEncoderCardProps) {
  const { has } = usePermissions();
  const mayTune = has('editDeviceSettings');
  const tuner = useAudioEncoder(deviceId, role, mayTune, reads);
  const { load, base, draft, result, fieldErrors } = tuner;
  const title = ROLE_TITLE[role];

  if (load.status === 'hidden') return null;
  const hasChange = Object.keys(tuner.change).length > 0;
  // An edit from before Refresh is out of sight under the skeleton: nothing to apply or revert.
  const reading = load.status === 'loading';
  const footer = (
    <>
      {/* eslint-disable-next-line bullseye/saving-fields -- useAudioEncoder keeps what was chosen since. */}
      <Button
        variant="primary"
        disabled={reading || !hasChange}
        waiting={tuner.applying}
        onClick={() => {
          void tuner.send(tuner.change);
        }}
      >
        Apply
      </Button>
      <Button disabled={reading || !hasChange || tuner.applying} onClick={tuner.revert}>
        Revert
      </Button>
    </>
  );
  if (load.status === 'loading') {
    return (
      // A first read is the rows' skeleton, in the card the answer fills (README › Skeleton).
      <SettingGroup title={title} footer={footer}>
        <SettingRowsSkeleton label={title} rows={AUDIO_ROWS} notes={wanted ? 1 : 0} />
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
  const info = encoder.notes.length > 0 ? encoder.notes.join(' ') : undefined;
  const failure = <ErrorAlert className={styles.error}>{tuner.failure}</ErrorAlert>;

  if (encoder.state === 'off') {
    return (
      <SettingGroup
        title={title}
        info={info}
        footer={
          encoder.canTurnOn ? (
            <Button
              waiting={tuner.applying}
              onClick={() => {
                void tuner.send({});
              }}
            >
              Turn on audio
            </Button>
          ) : undefined
        }
      >
        <SettingNote>Audio is off for this stream.</SettingNote>
        {failure}
      </SettingGroup>
    );
  }

  const offered = encoder.options.find((option) => option.encoding === draft.encoding);
  const aacOffered = encoder.options.some((option) => option.encoding === 'AAC');
  // The server's word (kept up to date after a change); the local rule only when it gives none.
  const recommend =
    typeof encoder.recommendAac === 'boolean'
      ? encoder.recommendAac
      : aacOffered && base.encoding !== 'AAC';
  const held = result?.applied ?? null;
  // What the camera did not take as asked, per member.
  const differs: Partial<Record<Field, string>> = {};
  for (const difference of result?.differences ?? []) {
    const field = FIELDS.find((one) => one === difference.field);
    if (!field || differs[field]) continue;
    const actual = held?.[field] ?? difference.actual;
    differs[field] =
      `The camera holds ${valueWords(field, String(actual))} for the ${FIELD_WORDS[field]}, not ${valueWords(field, difference.wanted)}.`;
  }
  const note = (field: Field) =>
    differs[field] ? <span className={styles.differs}>{differs[field]}</span> : undefined;

  const encodings = choices(
    encoder.options.map((option) => option.encoding),
    draft.encoding,
    audioCodecWords,
  );
  const rates = choices(offered?.sampleRatesKhz ?? [], draft.sampleRateKhz, kHz);
  const bitrates = choices(offered?.bitratesKbps ?? [], draft.bitrateKbps, kbps);

  return (
    <SettingGroup
      title={title}
      info={info}
      action={
        recommend && (
          <span className={styles.switch}>
            <Button
              variant="link"
              disabled={tuner.applying}
              onClick={() => {
                void tuner.send({ encoding: 'AAC' });
              }}
            >
              Switch to AAC
            </Button>
            <InfoTip about="Switch to AAC" placement="bottom">
              {AAC_RECOMMENDED}
            </InfoTip>
          </span>
        )
      }
      footer={footer}
    >
      {wanted && (
        <SettingNote>
          Wanted audio codecs:{' '}
          {wantedLine(
            pickWanted(
              wanted,
              encoder.options.map((option) => option.encoding),
              encoder.current?.encoding,
            ),
          )}
          .
        </SettingNote>
      )}
      <SettingRow
        kind="choice"
        summary={encodings.find((option) => option.value === (draft.encoding ?? ''))?.label ?? ''}
        label="Encoding"
        labelFor="group"
        error={fieldErrors.encoding}
        note={note('encoding')}
      >
        <Select
          label={`${title} encoding`}
          hideLabel
          options={encodings}
          value={draft.encoding ?? ''}
          onChange={(event) => {
            const value = event.target.value;
            if (isEncoding(value)) {
              tuner.setDraft(switchAudioEncoding(encoder.options, draft, value));
            }
          }}
          invalid={Boolean(fieldErrors.encoding)}
        />
      </SettingRow>
      {rates.length > 0 && (
        <SettingRow
          kind="choice"
          summary={
            rates.find(
              (option) =>
                option.value ===
                (draft.sampleRateKhz === undefined ? '' : String(draft.sampleRateKhz)),
            )?.label ?? ''
          }
          label="Sample rate"
          labelFor="group"
          error={fieldErrors.sampleRateKhz}
          note={note('sampleRateKhz')}
        >
          <Select
            label={`${title} sample rate`}
            hideLabel
            options={rates}
            value={draft.sampleRateKhz === undefined ? '' : String(draft.sampleRateKhz)}
            onChange={(event) => {
              tuner.setDraft({ ...draft, sampleRateKhz: Number(event.target.value) });
            }}
            invalid={Boolean(fieldErrors.sampleRateKhz)}
          />
        </SettingRow>
      )}
      {bitrates.length > 0 && (
        <SettingRow
          kind="choice"
          summary={
            bitrates.find(
              (option) =>
                option.value === (draft.bitrateKbps === undefined ? '' : String(draft.bitrateKbps)),
            )?.label ?? ''
          }
          label="Bitrate"
          labelFor="group"
          error={fieldErrors.bitrateKbps}
          note={note('bitrateKbps')}
        >
          <Select
            label={`${title} bitrate`}
            hideLabel
            options={bitrates}
            value={draft.bitrateKbps === undefined ? '' : String(draft.bitrateKbps)}
            onChange={(event) => {
              tuner.setDraft({ ...draft, bitrateKbps: Number(event.target.value) });
            }}
            invalid={Boolean(fieldErrors.bitrateKbps)}
          />
        </SettingRow>
      )}
      <Status className={styles.message}>{appliedMessage(result)}</Status>
      {failure}
    </SettingGroup>
  );
}
