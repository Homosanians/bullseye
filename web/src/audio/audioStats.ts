/*
 * What the stats overlay says of a tile's sound (measure, do not alter): the camera's
 * audio, whether this tab plays it, in what format it arrives and how (passed through or
 * transcoded), and how its buffer stands against the picture's. Plain functions: the tile hands
 * what it knows, the overlay shows the rows.
 */
import type {
  CameraAudio,
  SegmentAudio,
  StreamAudio,
  StreamAudioStats,
  StreamRole,
} from '../api/types';
import type { LiveSoundReading } from '../video/livePlayer';
import { mseCodec } from './audioSupport';
import {
  FELL_BEHIND,
  NO_AUDIO_RECORDED,
  UNAVAILABLE_IN_BROWSER,
  type TileSound,
} from './useTileAudio';

/** The tile's sound as the overlay reads it, a few times a second while it is open. */
export interface SoundReading {
  /** The tile's speaker: 'none' (no audio input) has no group. */
  sound: TileSound;
  /** Why the sound is unavailable, in the speaker's words; null otherwise. */
  reason: string | null;
  /** The camera's audio, as its stream carries it: 'G.711 A-law 8 kHz mono'; null when no stream has it on. */
  camera: string | null;
  /** The stream whose sound this tab plays, or would; null when none. */
  role: StreamRole | null;
  /** What this tab receives and how, while the sound plays; null otherwise. */
  delivered: { format: string; how: string } | null;
  /** Seconds of sound buffered past the playhead; null when not known. */
  aheadSeconds: number | null;
  /** The sound's buffer end minus the picture's, in ms (positive: the sound leads); null when not known. */
  leadMs: number | null;
  /** Playback in one buffer for both tracks: the picture's buffer is the sound's. */
  sharedBuffer: boolean;
  /** Playback: the files of the run that came silent, of those fetched with sound. */
  silentFiles: { silent: number; fetched: number } | null;
}

/** A codec in words, from any of its spellings (the camera's, MSE's, a view's query name). */
export function codecName(codec: string): string {
  if (codec.startsWith('unsupported:'))
    return `unsupported (${codec.slice('unsupported:'.length)})`;
  const g726 = /^G726(?:-(\d+))?$/i.exec(codec);
  if (g726) return g726[1] === undefined ? 'G.726' : `G.726 ${g726[1]} kbit/s`;
  switch (mseCodec(codec)) {
    case 'alaw':
      return 'G.711 A-law';
    case 'ulaw':
      return 'G.711 µ-law';
    case 'opus':
      return 'Opus';
    case 'flac':
      return 'FLAC';
    case null:
      return codec;
    default:
      return 'AAC';
  }
}

/** '16 kHz' from 16000, '44.1 kHz' from 44100. */
function kilohertz(rate: number): string {
  return `${String(Math.round(rate / 100) / 10)} kHz`;
}

function channelsName(channels: number): string {
  return channels === 1 ? 'mono' : channels === 2 ? 'stereo' : `${String(channels)} channels`;
}

/** 'AAC 16 kHz mono'; what is not known is left out. */
export function formatName(codec: string, rate: number | null, channels: number | null): string {
  return [
    codecName(codec),
    rate === null || rate <= 0 ? null : kilohertz(rate),
    channels === null || channels <= 0 ? null : channelsName(channels),
  ]
    .filter((part) => part !== null)
    .join(' ');
}

/** The stream that carries the camera's sound: the first whose audio is on, as `liveSoundOf` picks. */
function soundStream(camera: CameraAudio): StreamAudio | null {
  return camera.streams.find((stream) => stream.state === 'on') ?? null;
}

function cameraName(stream: StreamAudio | null): string | null {
  return stream?.codec ? formatName(stream.codec, stream.sampleRate, stream.channels) : null;
}

/** What the speaker says, for the overlay: plain words. */
export function soundWords(reading: Pick<SoundReading, 'sound' | 'reason'>): string {
  switch (reading.sound) {
    case 'on':
      return 'Playing';
    case 'muted':
      return 'Muted';
    case 'none':
      return 'No audio input';
    default:
      if (reading.reason === null || reading.reason === UNAVAILABLE_IN_BROWSER) {
        return 'Unavailable in this browser';
      }
      if (reading.reason === NO_AUDIO_RECORDED) return reading.reason;
      return reading.reason === FELL_BEHIND
        ? "Failed: the camera's audio fell behind"
        : `Failed: ${reading.reason}`;
  }
}

/** An audio format: codec in any spelling, rate in hertz, channels; null where not known. */
interface Format {
  codec: string;
  rate: number | null;
  channels: number | null;
}

/**
 * How `delivered` was made from `source`: another codec is transcoded, the same codec at another
 * rate or channel count converted, and only the same format passed through. A figure that is not
 * known on either side is not compared.
 */
function how(delivered: Format, source: Format | null): string {
  if (source === null) return 'passed through';
  if (mseCodec(delivered.codec) !== mseCodec(source.codec)) {
    return `transcoded from ${codecName(source.codec)}`;
  }
  const differs = (a: number | null, b: number | null) => a !== null && b !== null && a !== b;
  const changed = [
    differs(delivered.rate, source.rate) && source.rate !== null ? kilohertz(source.rate) : null,
    differs(delivered.channels, source.channels) && source.channels !== null
      ? channelsName(source.channels)
      : null,
  ].filter((part) => part !== null);
  return changed.length === 0 ? 'passed through' : `converted from ${changed.join(' ')}`;
}

/** The tile's tab is muted or cannot play: the camera's facts and the speaker's state only. */
function quiet(
  camera: CameraAudio | null,
  sound: TileSound,
  reason: string | null,
): SoundReading | null {
  if (camera === null || !camera.hasInput || sound === 'none') return null;
  const stream = soundStream(camera);
  return {
    sound,
    reason,
    camera: cameraName(stream),
    role: stream?.role ?? null,
    delivered: null,
    aheadSeconds: null,
    leadMs: null,
    sharedBuffer: false,
    silentFiles: null,
  };
}

/**
 * Live: `codec` is the socket's query name ('pass', 'opus'…), `feed` what the player reads of
 * the sound in front. The format is the socket's own (Opus is 48 kHz whatever the camera's
 * rate); ahead and lead come from the audio's own buffer, never the element's.
 */
export function liveSoundReading(
  camera: CameraAudio | null,
  sound: TileSound,
  reason: string | null,
  codec: string | null,
  feed: LiveSoundReading | null,
): SoundReading | null {
  const base = quiet(camera, sound, reason);
  if (base === null || camera === null || sound !== 'on') return base;
  const stream = soundStream(camera);
  const received =
    feed?.codec ??
    (codec === 'pass' ? (stream?.codec ?? null) : codec === null ? null : camera.transcodeTarget);
  const passed = codec === 'pass';
  // The rate and channels are the socket's init segment's; before it, the camera's (passed
  // through) or Opus's 48 kHz.
  const rate =
    feed?.sampleRate ??
    (passed
      ? (stream?.sampleRate ?? null)
      : received !== null && mseCodec(received) === 'opus'
        ? 48_000
        : null);
  const channels = feed?.channels ?? stream?.channels ?? null;
  const delivered =
    received === null
      ? null
      : {
          format: formatName(received, rate, channels),
          how: passed
            ? 'passed through'
            : how(
                { codec: received, rate: null, channels },
                stream?.codec
                  ? { codec: stream.codec, rate: null, channels: stream.channels }
                  : null,
              ),
        };
  const audioEnd = feed?.audioEnd ?? null;
  const videoEnd = feed?.videoEnd ?? null;
  return {
    ...base,
    delivered,
    aheadSeconds: audioEnd === null || feed === null ? null : Math.max(0, audioEnd - feed.playhead),
    leadMs:
      audioEnd === null || videoEnd === null ? null : Math.round((audioEnd - videoEnd) * 1000),
  };
}

/** One row of the overlay: its label and its value, as shown and as copied. */
export type StatRow = readonly [label: string, value: string];

const dash = '–';

/** The browser's rows of the Audio group. Muted, or unable to play: the camera's facts and the speaker only. */
export function soundRows(reading: SoundReading): StatRow[] {
  const rows: StatRow[] = [];
  if (reading.camera !== null) {
    rows.push([
      'Camera',
      reading.role === null ? reading.camera : `${reading.camera} (${reading.role})`,
    ]);
  }
  rows.push(['Sound', soundWords(reading)]);
  if (reading.sound !== 'on') return rows;
  const { delivered, aheadSeconds, leadMs, silentFiles } = reading;
  rows.push(['Delivered', delivered === null ? dash : `${delivered.format}, ${delivered.how}`]);
  rows.push(['Sound buffer ahead', `${aheadSeconds === null ? dash : aheadSeconds.toFixed(1)} s`]);
  rows.push([
    'Sound vs picture',
    reading.sharedBuffer
      ? 'one buffer with the picture'
      : leadMs === null
        ? `${dash} ms`
        : `${leadMs > 0 ? '+' : ''}${String(leadMs)} ms`,
  ]);
  if (reading.sharedBuffer) {
    rows.push([
      'Silent files',
      silentFiles === null
        ? dash
        : `${String(silentFiles.silent)} of ${String(silentFiles.fetched)}`,
    ]);
  }
  return rows;
}

function kbps(value: number | null): string {
  return `${value === null ? dash : String(Math.round(value))} kbit/s`;
}

/**
 * The server's rows of a stream's audio: what comes from the camera, and what goes to browsers
 * (listeners given it as it came, and each transcode that runs). `role` names the stream when it
 * is not the picture's.
 */
export function serverSoundRows(
  audio: StreamAudioStats,
  role: StreamRole | null = null,
): { fromCamera: StatRow[]; toBrowsers: StatRow[] } {
  const of = role === null ? '' : ` (${role})`;
  const fromCamera: StatRow[] = [
    [
      `Sound in${of}`,
      `${formatName(audio.codec, audio.sampleRate, audio.channels)}, ${kbps(audio.bitrateKbps)}`,
    ],
    [
      `Sound frames${of}`,
      `${String(audio.framesReceived)} in, ${String(audio.framesFilled)} filled with silence, ${String(audio.framesDropped)} dropped`,
    ],
    [`Sound recorded${of}`, audio.recorded ? 'yes' : 'no'],
  ];
  const toBrowsers: StatRow[] = [
    [`Sound listeners${of}`, `${String(audio.listeners)} passed through`],
    ...audio.transcodes.map((transcode, index): StatRow => [
      `Transcode ${String(index + 1)}${of}`,
      `${formatName(transcode.target, transcode.sampleRate, transcode.channels)}, ${kbps(transcode.bitrateKbps)}, ${String(transcode.listeners)} ${transcode.listeners === 1 ? 'listener' : 'listeners'}, CPU ${transcode.cpuSecondsPerSecond === null ? dash : transcode.cpuSecondsPerSecond.toFixed(3)} s/s`,
    ]),
  ];
  return { fromCamera, toBrowsers };
}

/** The recording view's `audio=` ('aac@16000/1') as its parts; null for one that is not a format. */
function viewFormat(view: string): { codec: string; rate: number; channels: number } | null {
  const match = /^([a-z0-9.]+)@(\d+)\/(\d+)$/i.exec(view);
  if (!match?.[1] || !match[2] || !match[3]) return null;
  return { codec: match[1], rate: Number(match[2]), channels: Number(match[3]) };
}

/**
 * Playback: `view` is the run's `audio=`, `heard` the recorded audio at the picture, `files` the
 * player's count of silent files. Picture and sound share one SourceBuffer, so the sound's buffer
 * ahead is the picture's (the overlay fills it in from its probe) and there is no lead to measure.
 */
export function recordedSoundReading(
  camera: CameraAudio | null,
  sound: TileSound,
  reason: string | null,
  view: string | null,
  heard: SegmentAudio | null | undefined,
  files: { silent: number; fetched: number } | null,
): SoundReading | null {
  const base = quiet(camera, sound, reason);
  if (base === null || sound !== 'on') return base;
  const format = view === null ? null : viewFormat(view);
  const delivered =
    format === null
      ? null
      : {
          format: formatName(
            format.codec,
            mseCodec(format.codec) === 'opus' ? 48_000 : format.rate,
            format.channels,
          ),
          // The view's rate is what the file is resampled to (Opus's own rate aside).
          how: how(
            { codec: format.codec, rate: format.rate, channels: format.channels },
            heard ? { codec: heard.codec, rate: heard.sampleRate, channels: heard.channels } : null,
          ),
        };
  return {
    ...base,
    delivered,
    sharedBuffer: true,
    silentFiles: files,
  };
}
