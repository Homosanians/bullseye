import type {
  FaceCoverageCamera,
  FaceCoverageReport,
  FaceCoverageSpread,
  FaceRereadCamera,
} from './types';

/*
 * The face coverage measurement's answer checked before a screen reads it (the shapes of
 * `shapes.ts`, kept apart with the measurement's routes).
 */

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);
const isNumber = (value: unknown): value is number =>
  typeof value === 'number' && Number.isFinite(value);
const isNullableNumber = (value: unknown): value is number | null =>
  value === null || isNumber(value);
const isString = (value: unknown): value is string => typeof value === 'string';

const COUNTS = ['tracks', 'withFace', 'face80', 'cutNearest', 'secondSkipped', 'lostNotRead'];
const REREAD_COUNTS = ['tracks', 'settled', 'best80', 'normal80', 'gained', 'bestCut', 'native'];
const REREAD_MEDIANS = [
  'bestHeightMedian',
  'bestQualityMedian',
  'normalHeightMedian',
  'whereMedian',
];

function isSpread(value: unknown): value is FaceCoverageSpread {
  return (
    isRecord(value) &&
    isNullableNumber(value.median) &&
    Array.isArray(value.buckets) &&
    value.buckets.every(isNumber)
  );
}

function isCamera(value: unknown): value is FaceCoverageCamera {
  return (
    isRecord(value) &&
    isString(value.cameraId) &&
    COUNTS.every((key) => isNumber(value[key])) &&
    isSpread(value.height) &&
    isSpread(value.quality) &&
    isNullableNumber(value.headMedian)
  );
}

function isReread(value: unknown): value is FaceRereadCamera {
  return (
    isRecord(value) &&
    isString(value.cameraId) &&
    REREAD_COUNTS.every((key) => isNumber(value[key])) &&
    REREAD_MEDIANS.every((key) => isNullableNumber(value[key]))
  );
}

export function isFaceCoverageReport(value: unknown): value is FaceCoverageReport {
  return (
    isRecord(value) &&
    isString(value.id) &&
    ['planning', 'reading', 'done', 'failed'].includes(value.state as string) &&
    isString(value.made) &&
    isString(value.from) &&
    isString(value.to) &&
    isNumber(value.headRatio) &&
    isNumber(value.floorPx) &&
    typeof value.capped === 'boolean' &&
    isNumber(value.sampled) &&
    isNumber(value.jobs) &&
    isNumber(value.pending) &&
    Array.isArray(value.cameras) &&
    value.cameras.every(isCamera) &&
    Array.isArray(value.reread) &&
    value.reread.every(isReread)
  );
}
