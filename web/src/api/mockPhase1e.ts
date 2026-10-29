/*
 * The mock's Phase 1e routes: what a camera's streams carry as audio, and the audio encoder. The
 * mock serves no audio bytes: `liveAudioUrl` and the both-tracks `recordingUrl` give addresses, and
 * the audio modules are tested with their own fakes. All data is made up.
 *
 * What the mock gives, for tests and the gallery:
 * - `gate` has AAC at 16 kHz on both streams;
 * - `yard` has PCMA at 8 kHz, with AAC offered (so the encoder recommends AAC);
 * - `dune` has no audio input, and neither has any camera not named here;
 * - `porch` has G.726 (`recordable: false`);
 * - half the segments of `gate` carry audio (`segmentAudioOf`).
 *
 * - talk: `gate` by its ONVIF backchannel, `yard` by its maker's audio API, `dune` and `porch`
 *   not supported, and null (never checked) for any other camera.
 *
 * `transcodeTarget` is null everywhere (Task 8 sets it).
 * Refusals: an unknown camera is a 404; a camera the user may not watch (the audio facts) or tune
 * (the refresh and the encoder) is a 403.
 */
import {
  STREAM_ROLES,
  type ApiRoutes,
  type AudioEncoder,
  type AudioEncoderOption,
  type AudioEncoderValues,
  type CameraAudio,
  type PHASE_1E_ROUTES,
  type SegmentAudio,
  type StreamAudio,
  type StreamRole,
  type TalkFacts,
} from './types';
import { forbidden, invalid, notFound, ok, type Answer } from './mockPhase1b';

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

interface Seed {
  /** What the streams hold now. */
  current: AudioEncoderValues;
  options: AudioEncoderOption[];
}

const SEEDS: Record<string, Seed> = {
  gate: { current: { encoding: 'AAC', sampleRateKhz: 16, bitrateKbps: 64 }, options: [AAC, G711] },
  yard: { current: { encoding: 'G711', sampleRateKhz: 8, bitrateKbps: 64 }, options: [G711, AAC] },
  porch: {
    current: { encoding: 'G726', sampleRateKhz: 8, bitrateKbps: 32 },
    options: [G726, G711],
  },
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
  /** Null for a camera with no audio input. */
  current: AudioEncoderValues | null;
  options: AudioEncoderOption[];
  readAt: string | null;
}

export function createMockPhase1e(env: Phase1eEnv): { handlers: Phase1eHandlers } {
  /** Per camera and stream, what the encoder holds; made on first use. */
  const held = new Map<string, Held>();
  const heldOf = (cameraId: string, role: StreamRole): Held => {
    const key = `${cameraId}/${role}`;
    let one = held.get(key);
    if (!one) {
      const seed = SEEDS[cameraId];
      one = {
        current: seed ? { ...seed.current } : null,
        options: seed ? structuredClone(seed.options) : [],
        readAt: seed ? new Date(env.now).toISOString() : null,
      };
      held.set(key, one);
    }
    return one;
  };

  const streamOf = (cameraId: string, role: StreamRole): StreamAudio => {
    const { current } = heldOf(cameraId, role);
    if (!current) {
      return {
        role,
        state: 'none',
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
      recordable: codec !== 'G726',
    };
  };

  const cameraAudio = (cameraId: string): CameraAudio => {
    const streams = STREAM_ROLES.map((role) => streamOf(cameraId, role));
    return {
      deviceId: cameraId,
      hasInput: streams.some((stream) => stream.state !== 'none'),
      streams,
      readAt: heldOf(cameraId, 'main').readAt,
      transcodeTarget: null,
      talk: TALK[cameraId] ?? null,
    };
  };

  const encoderOf = (cameraId: string, role: StreamRole): AudioEncoder => {
    const { current, options } = heldOf(cameraId, role);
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
        if (!one.current) {
          return invalid('The camera has no audio input', [
            { path: 'encoding', message: NO_AUDIO_NOTE },
          ]);
        }
        const wanted = request.encoding ?? one.current.encoding;
        const offered = one.options.find((option) => option.encoding === wanted);
        if (!offered) {
          return invalid('The camera does not offer that encoding', [
            { path: 'encoding', message: `The camera does not offer ${String(wanted)}.` },
          ]);
        }
        // Only the members that change come in; the rest stay as they are, unless a new encoding
        // does not take them, then its first choice stands. A member the camera does not take as
        // asked is listed among the differences.
        const sameEncoding =
          request.encoding === undefined || request.encoding === one.current.encoding;
        const rate =
          request.sampleRateKhz ?? (sameEncoding ? one.current.sampleRateKhz : undefined);
        const bitrate = request.bitrateKbps ?? (sameEncoding ? one.current.bitrateKbps : undefined);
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
