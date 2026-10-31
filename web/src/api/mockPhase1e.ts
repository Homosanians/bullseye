/*
 * The mock's Phase 1e routes: what a camera's streams carry as audio, and the audio encoder. The
 * mock serves no audio bytes: `liveAudioUrl` and the both-tracks `recordingUrl` give addresses, and
 * the audio modules are tested with their own fakes. All data is made up.
 *
 * What the mock gives, for tests and the gallery:
 * - `gate` has AAC at 16 kHz on both streams;
 * - `yard` has PCMA at 8 kHz, with AAC offered (so the encoder recommends AAC);
 * - `dune` has no audio input, and neither has any camera not named here;
 * - `porch` has G.726, recorded as on the server (only an `unsupported:<x>` codec is not);
 * - `orchard` has PCMA on its main stream, offers AAC and keeps PCMA whatever is asked (a refused
 *   switch), and its sub stream is off with audio that can be turned on;
 * - `gantry` has an input and both streams off, and does not let ONVIF turn audio on;
 * - half the segments of `gate` carry audio (`segmentAudioOf`).
 *
 * - talk: `gate` by its ONVIF backchannel, `yard` by its maker's audio API, `dune` and `porch`
 *   not supported, and null (never checked) for any other camera.
 *
 * `transcodeTarget` is 'opus' everywhere, as the server's (`AudioEncoderApi.TranscodeTarget`).
 * Refusals: an unknown camera is a 404; a camera the user may not watch (the audio facts) or tune
 * (the refresh and the encoder) is a 403.
 */
import {
  STREAM_ROLES,
  type ApiRoutes,
  type AudioEncoder,
  type AudioEncoderOption,
  type AudioEncoding,
  type AudioEncoderValues,
  type CameraAudio,
  type PHASE_1E_ROUTES,
  PROBLEM_CAMERA_SETTINGS_REFUSED,
  type SegmentAudio,
  type StreamAudio,
  type StreamRole,
  type TalkFacts,
} from './types';
import { forbidden, invalid, notFound, ok, problem, type Answer } from './mockPhase1b';

export type Phase1eHandlers = {
  [Key in (typeof PHASE_1E_ROUTES)[number]]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

export interface Phase1eEnv {
  /** The mock's clock, in Unix milliseconds. */
  now: number;
  /** Whether the box has this camera. */
  hasCamera(cameraId: string): boolean;
  /** Whether the signed-in user may watch this camera (`ViewLive`). */
  mayWatch(cameraId: string): boolean;
  /** Whether the signed-in user may tune this camera's streams and refresh it (`TuneStream`, `EditCamera`). */
  mayEditDevice(cameraId: string): boolean;
}

/** The segments of `gate` come a minute apart; every other one carries audio. */
const GATE_SEGMENT_MS = 60_000;

/** The audio a stored segment of the mock carries; `gate`'s alternate ones do. */
export function segmentAudioOf(cameraId: string, startMs: number): SegmentAudio | null {
  if (cameraId !== 'gate') return null;
  return Math.floor(startMs / GATE_SEGMENT_MS) % 2 === 0
    ? { codec: 'mp4a.40.2', sampleRate: 16_000, channels: 1, expired: false }
    : null;
}

const NO_AUDIO_NOTE = 'The camera has no audio input.';

/** How an encoder's encoding is named on the stream that carries it. */
const CODEC_OF = new Map([
  ['AAC', 'AAC'],
  ['G711', 'PCMA'],
  ['G726', 'G726'],
  ['OPUS', 'OPUS'],
]);

const AAC: AudioEncoderOption = {
  encoding: 'AAC',
  sampleRatesKhz: [16, 32, 48],
  bitratesKbps: [32, 64, 128],
};
const G711: AudioEncoderOption = { encoding: 'G711', sampleRatesKhz: [8], bitratesKbps: [64] };
const G726: AudioEncoderOption = {
  encoding: 'G726',
  sampleRatesKhz: [8],
  bitratesKbps: [16, 24, 32, 40],
};

interface StreamSeed {
  /** What the stream holds now; null for a stream whose audio is off. */
  current: AudioEncoderValues | null;
  options: AudioEncoderOption[];
  /** Whether ONVIF may turn the audio on (true unless said). */
  canTurnOn?: boolean;
  /** An encoding the camera keeps whatever is asked: a change to another is listed as a difference. */
  keeps?: AudioEncoding;
}

/** A camera's streams: `sub` is as `main` unless given. */
interface Seed {
  main: StreamSeed;
  sub?: StreamSeed;
}

const G711_ON: AudioEncoderValues = { encoding: 'G711', sampleRateKhz: 8, bitrateKbps: 64 };

const SEEDS: Record<string, Seed> = {
  gate: {
    main: {
      current: { encoding: 'AAC', sampleRateKhz: 16, bitrateKbps: 64 },
      options: [AAC, G711],
    },
  },
  yard: { main: { current: G711_ON, options: [G711, AAC] } },
  porch: {
    main: {
      current: { encoding: 'G726', sampleRateKhz: 8, bitrateKbps: 32 },
      options: [G726, G711],
    },
  },
  orchard: {
    main: { current: G711_ON, options: [G711, AAC], keeps: 'G711' },
    sub: { current: null, options: [G711, AAC] },
  },
  gantry: { main: { current: null, options: [G711], canTurnOn: false } },
};

/** What the mock's cameras say of talking through them; a camera not named here was never checked. */
const TALK: Readonly<Record<string, TalkFacts>> = {
  gate: {
    supported: true,
    how: 'onvif_backchannel',
    vendorApi: null,
    codec: 'PCMU',
    sampleRate: 8000,
  },
  yard: { supported: true, how: 'vendor', vendorApi: 'dahua', codec: 'PCMA', sampleRate: 8000 },
  dune: { supported: false },
  porch: { supported: false },
};

interface Held {
  /** False for a camera with no audio input. */
  input: boolean;
  /** Null for a stream whose audio is off (or a camera with no input). */
  current: AudioEncoderValues | null;
  options: AudioEncoderOption[];
  canTurnOn: boolean;
  keeps: AudioEncoding | null;
  readAt: string | null;
}

const OFF_NOTE = 'This stream carries no audio. Turn it on to add the camera’s audio to it.';
const NO_TURN_ON_NOTE = 'This stream carries no audio, and the camera does not let ONVIF add it.';

export function createMockPhase1e(env: Phase1eEnv): {
  handlers: Phase1eHandlers;
  /** What a camera stream carries as audio now, as `GET devices/{id}/audio` lists it. */
  streamAudio: (cameraId: string, role: StreamRole) => StreamAudio;
} {
  /** Per camera and stream, what the encoder holds; made on first use. */
  const held = new Map<string, Held>();
  const heldOf = (cameraId: string, role: StreamRole): Held => {
    const key = `${cameraId}/${role}`;
    let one = held.get(key);
    if (!one) {
      const camera = SEEDS[cameraId];
      const seed = camera ? (role === 'sub' ? (camera.sub ?? camera.main) : camera.main) : null;
      one = {
        input: seed !== null,
        current: seed?.current ? { ...seed.current } : null,
        options: seed ? structuredClone(seed.options) : [],
        canTurnOn: seed !== null && seed.canTurnOn !== false,
        keeps: seed?.keeps ?? null,
        readAt: seed ? new Date(env.now).toISOString() : null,
      };
      held.set(key, one);
    }
    return one;
  };

  const streamOf = (cameraId: string, role: StreamRole): StreamAudio => {
    const { input, current } = heldOf(cameraId, role);
    if (!current) {
      return {
        role,
        state: input ? 'off' : 'none',
        codec: null,
        sampleRate: null,
        channels: null,
        recordable: true,
      };
    }
    const codec = CODEC_OF.get(current.encoding ?? '') ?? null;
    return {
      role,
      state: 'on',
      codec,
      sampleRate: (current.sampleRateKhz ?? 0) * 1000,
      channels: 1,
      // As the server: every codec it knows is recorded; only an unknown one is not.
      recordable: codec === null || !codec.startsWith('unsupported:'),
    };
  };

  const cameraAudio = (cameraId: string): CameraAudio => {
    const streams = STREAM_ROLES.map((role) => streamOf(cameraId, role));
    return {
      deviceId: cameraId,
      hasInput: streams.some((stream) => stream.state !== 'none'),
      streams,
      readAt: heldOf(cameraId, 'main').readAt,
      // As the server, always (`AudioEncoderApi.TranscodeTarget`).
      transcodeTarget: 'opus',
      talk: TALK[cameraId] ?? null,
    };
  };

  const encoderOf = (cameraId: string, role: StreamRole): AudioEncoder => {
    const { input, current, options, canTurnOn } = heldOf(cameraId, role);
    if (input && !current) {
      return {
        role,
        state: 'off',
        current: null,
        options: structuredClone(options),
        canTurnOn,
        recommendAac: false,
        notes: [canTurnOn ? OFF_NOTE : NO_TURN_ON_NOTE],
      };
    }
    if (!current) {
      return {
        role,
        state: 'none',
        current: null,
        options: [],
        canTurnOn: false,
        recommendAac: false,
        notes: [NO_AUDIO_NOTE],
      };
    }
    return {
      role,
      state: 'on',
      current: { ...current },
      options: structuredClone(options),
      canTurnOn: true,
      recommendAac:
        current.encoding !== 'AAC' && options.some((option) => option.encoding === 'AAC'),
      notes: [],
    };
  };

  const roleOf = (query: URLSearchParams): StreamRole | null =>
    STREAM_ROLES.find((role) => role === query.get('role')) ?? null;

  /** The refusal for a camera that is not there or not allowed, or null. */
  const refusal = (id: string, allowed: (cameraId: string) => boolean) => {
    if (!env.hasCamera(id)) return notFound('The camera was not found');
    if (!allowed(id)) return forbidden();
    return null;
  };

  return {
    streamAudio: streamOf,
    handlers: {
      'GET devices/{id}/audio': (_request, id) =>
        refusal(id, (camera) => env.mayWatch(camera)) ?? ok(200, cameraAudio(id)),

      'POST devices/{id}/audio/refresh': (_request, id) => {
        const refused = refusal(id, (camera) => env.mayEditDevice(camera));
        if (refused) return refused;
        for (const role of STREAM_ROLES) {
          const one = heldOf(id, role);
          if (one.current) one.readAt = new Date(env.now).toISOString();
        }
        return ok(200, cameraAudio(id));
      },

      'GET devices/{id}/streams/{role}/audio-encoder': (_request, id, query) => {
        const refused = refusal(id, (camera) => env.mayEditDevice(camera));
        if (refused) return refused;
        const role = roleOf(query);
        if (!role) return notFound('The stream was not found');
        return ok(200, encoderOf(id, role));
      },

      'PUT devices/{id}/streams/{role}/audio-encoder': (request, id, query) => {
        const refused = refusal(id, (camera) => env.mayEditDevice(camera));
        if (refused) return refused;
        const role = roleOf(query);
        if (!role) return notFound('The stream was not found');
        const one = heldOf(id, role);
        if (!one.input) {
          return invalid('The camera has no audio input', [
            { path: 'encoding', message: NO_AUDIO_NOTE },
          ]);
        }
        if (!one.current && !one.canTurnOn) {
          return problem(422, 'The camera did not take these audio settings', {
            type: PROBLEM_CAMERA_SETTINGS_REFUSED,
            detail: 'The camera does not let ONVIF add audio to this stream.',
          });
        }
        // A stream that is off is turned on first: it takes the first encoding it offers.
        const [first] = one.options;
        const before: AudioEncoderValues = one.current ?? {
          encoding: first?.encoding as AudioEncoderValues['encoding'],
          sampleRateKhz: first?.sampleRatesKhz[0],
          bitrateKbps: first?.bitratesKbps[0],
        };
        const asked = request.encoding ?? before.encoding;
        // A camera that keeps its encoding stays on it, whatever is asked.
        const wanted = one.keeps ?? asked;
        const offered = one.options.find((option) => option.encoding === wanted);
        if (!offered) {
          return invalid('The camera does not offer that encoding', [
            { path: 'encoding', message: `The camera does not offer ${String(wanted)}.` },
          ]);
        }
        // Only the members that change come in; the rest stay as they are, unless a new encoding
        // does not take them, then its first choice stands. A member the camera does not take as
        // asked is listed among the differences.
        const sameEncoding = wanted === before.encoding;
        const rate = request.sampleRateKhz ?? (sameEncoding ? before.sampleRateKhz : undefined);
        const bitrate = request.bitrateKbps ?? (sameEncoding ? before.bitrateKbps : undefined);
        const next: AudioEncoderValues = {
          encoding: offered.encoding as AudioEncoderValues['encoding'],
          sampleRateKhz:
            rate !== undefined && offered.sampleRatesKhz.includes(rate)
              ? rate
              : offered.sampleRatesKhz[0],
          bitrateKbps:
            bitrate !== undefined && offered.bitratesKbps.includes(bitrate)
              ? bitrate
              : offered.bitratesKbps[0],
        };
        const differences: { field: string; wanted: string; actual: string }[] = [];
        if (request.encoding !== undefined && request.encoding !== next.encoding) {
          differences.push({
            field: 'encoding',
            wanted: request.encoding,
            actual: String(next.encoding),
          });
        }
        if (request.sampleRateKhz !== undefined && request.sampleRateKhz !== next.sampleRateKhz) {
          differences.push({
            field: 'sampleRateKhz',
            wanted: String(request.sampleRateKhz),
            actual: String(next.sampleRateKhz),
          });
        }
        if (request.bitrateKbps !== undefined && request.bitrateKbps !== next.bitrateKbps) {
          differences.push({
            field: 'bitrateKbps',
            wanted: String(request.bitrateKbps),
            actual: String(next.bitrateKbps),
          });
        }
        one.current = next;
        return ok(200, { applied: { ...next }, differences });
      },
    },
  };
}
