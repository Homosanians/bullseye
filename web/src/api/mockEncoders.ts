/*
 * The mock control plane's cameras' video encoders (wizard step 6): what each stream holds and offers,
 * and a camera that does what real ones do: it holds a frame rate above 20 fps down to 20 without a
 * word (the read-back shows it), and it refuses 2560×1440 though it lists it. Pure state, so the mock
 * router stays a router.
 */
import type {
  CodecOptions,
  EncoderApplied,
  EncoderDifference,
  EncoderValues,
  FieldError,
  StreamEncoder,
  StreamRole,
} from './types';

/** The frame rate the mock cameras hold every stream down to, silently. */
export const MOCK_CLAMPED_FRAME_RATE = 20;

/** Listed among the main stream's resolutions, and refused when set. */
export const MOCK_REFUSED_RESOLUTION = { width: 2560, height: 1440 } as const;

const MAIN_SIZES = [
  { width: 2560, height: 1440 },
  { width: 1920, height: 1080 },
  { width: 1280, height: 720 },
];
const SUB_SIZES = [
  { width: 640, height: 360 },
  { width: 320, height: 180 },
];

function optionsFor(role: StreamRole): CodecOptions[] {
  const resolutions = role === 'main' ? MAIN_SIZES : SUB_SIZES;
  return [
    {
      encoding: 'H264',
      resolutions,
      frameRates: [5, 10, 15, 20, 25, 30],
      frameRateRange: null,
      govLengthRange: { min: 1, max: 300 },
      bitrateRangeKbps: { min: 64, max: 16384 },
      qualityRange: null,
      profiles: ['Baseline', 'Main', 'High'],
      rateControls: ['vbr', 'cbr'],
    },
    {
      // H.265 here takes less: the Main profile only, no constant bitrate, a lower ceiling and no 30 fps.
      encoding: 'H265',
      resolutions,
      frameRates: [5, 10, 15, 20, 25],
      frameRateRange: null,
      govLengthRange: { min: 1, max: 300 },
      bitrateRangeKbps: { min: 64, max: 8192 },
      qualityRange: null,
      profiles: ['Main'],
      rateControls: ['vbr'],
    },
  ];
}

function initial(role: StreamRole): EncoderValues {
  return role === 'main'
    ? {
        encoding: 'H264',
        width: 1920,
        height: 1080,
        frameRate: 20,
        govLength: 50,
        bitrateKbps: 4096,
        rateControl: 'vbr',
        quality: null,
        profile: 'Main',
      }
    : {
        encoding: 'H264',
        width: 640,
        height: 360,
        frameRate: 15,
        govLength: 30,
        bitrateKbps: 512,
        rateControl: 'vbr',
        quality: null,
        profile: 'Main',
      };
}

export const MOCK_ENCODER_NOTES = ['B-frames are not offered by ONVIF.'];

/** The members of a change that are set. */
type Wanted = { [Member in keyof EncoderValues]?: NonNullable<EncoderValues[Member]> };

/** What the mock answers a change with: a problem to show, or the applied answer. */
export type MockEncoderOutcome =
  | { kind: 'applied'; applied: EncoderApplied }
  | { kind: 'invalid'; errors: FieldError[] }
  | { kind: 'refused'; detail: string };

export function createMockEncoders() {
  const held = new Map<string, EncoderValues>();
  const at = (key: string, role: StreamRole): EncoderValues => {
    let values = held.get(`${key}:${role}`);
    if (!values) {
      values = initial(role);
      held.set(`${key}:${role}`, values);
    }
    return values;
  };

  return {
    read(key: string, role: StreamRole): StreamEncoder {
      return {
        role,
        current: { ...at(key, role) },
        options: optionsFor(role),
        adjustable: true,
        notes: [...MOCK_ENCODER_NOTES],
      };
    },

    apply(key: string, role: StreamRole, change: EncoderValues): MockEncoderOutcome {
      const before = at(key, role);
      const codec = optionsFor(role).find(
        (options) => options.encoding === (change.encoding ?? before.encoding),
      );
      const errors: FieldError[] = [];
      const wanted = Object.fromEntries(
        Object.entries(change).filter(([, value]) => value !== null && value !== undefined),
      ) as Wanted;
      if (!codec) {
        errors.push({ path: 'encoding', message: 'The camera does not offer this codec.' });
      } else {
        if (
          wanted.width !== undefined &&
          !codec.resolutions.some(
            (size) => size.width === wanted.width && size.height === wanted.height,
          )
        ) {
          errors.push({ path: 'width', message: 'The camera does not offer this resolution.' });
        }
        if (wanted.frameRate !== undefined && !codec.frameRates.includes(wanted.frameRate)) {
          errors.push({ path: 'frameRate', message: 'The camera does not offer this frame rate.' });
        }
        const gov = codec.govLengthRange;
        if (
          wanted.govLength !== undefined &&
          gov &&
          (wanted.govLength < gov.min || wanted.govLength > gov.max)
        ) {
          errors.push({
            path: 'govLength',
            message: `The keyframe interval must be ${String(gov.min)} to ${String(gov.max)} frames.`,
          });
        }
        const rate = codec.bitrateRangeKbps;
        if (
          wanted.bitrateKbps !== undefined &&
          rate &&
          (wanted.bitrateKbps < rate.min || wanted.bitrateKbps > rate.max)
        ) {
          errors.push({
            path: 'bitrateKbps',
            message: `The bitrate must be ${String(rate.min)} to ${String(rate.max)} kbit/s.`,
          });
        }
      }
      if (errors.length > 0) return { kind: 'invalid', errors };

      if (
        wanted.width === MOCK_REFUSED_RESOLUTION.width &&
        wanted.height === MOCK_REFUSED_RESOLUTION.height
      ) {
        const fps = wanted.frameRate ?? before.frameRate ?? 0;
        return {
          kind: 'refused',
          detail: `The camera refused ${String(wanted.width)}×${String(wanted.height)} at ${String(fps)} fps for ${wanted.encoding === 'H265' ? 'H.265' : 'H.264'}.`,
        };
      }

      const after: EncoderValues = { ...before, ...wanted };
      if (after.frameRate !== undefined && after.frameRate !== null) {
        after.frameRate = Math.min(after.frameRate, MOCK_CLAMPED_FRAME_RATE);
      }
      held.set(`${key}:${role}`, after);

      const differences: EncoderDifference[] = [];
      for (const [field, value] of Object.entries(wanted)) {
        const actual = (after as Record<string, unknown>)[field];
        if (actual !== value) {
          differences.push({ field, wanted: String(value), actual: String(actual) });
        }
      }
      const restartExpected =
        before.encoding !== after.encoding ||
        before.width !== after.width ||
        before.height !== after.height ||
        before.frameRate !== after.frameRate ||
        before.govLength !== after.govLength;
      return {
        kind: 'applied',
        applied: { applied: wanted, readBack: { ...after }, differences, restartExpected },
      };
    },
  };
}
