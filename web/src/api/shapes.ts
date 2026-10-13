/*
 * Runtime checks of what the server sends. TypeScript types say nothing about a
 * JSON body, so the client checks every answer here before the UI sees it.
 */
import {
  DEVICE_KINDS,
  DEVICE_STATUSES,
  LINK_QUALITIES,
  RECORDING_MODES,
  type Adoption,
  type Device,
  type DiscoveredCamera,
  type ListResponse,
  type ProblemDetails,
  type StreamProfile,
} from './types';

export type Guard<Value> = (value: unknown) => value is Value;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

const isString = (value: unknown): value is string => typeof value === 'string';
const isNumber = (value: unknown): value is number =>
  typeof value === 'number' && Number.isFinite(value);

function isOneOf<Value extends string>(values: readonly Value[], value: unknown): value is Value {
  return isString(value) && (values as readonly string[]).includes(value);
}

export function isDevice(value: unknown): value is Device {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isOneOf(DEVICE_KINDS, value.kind) &&
    isString(value.name) &&
    isOneOf(DEVICE_STATUSES, value.status) &&
    isString(value.model) &&
    isString(value.address) &&
    (value.linkQuality === null || isOneOf(LINK_QUALITIES, value.linkQuality)) &&
    (value.lastEventAt === null ||
      (isString(value.lastEventAt) && !Number.isNaN(Date.parse(value.lastEventAt)))) &&
    isOneOf(RECORDING_MODES, value.recordingMode)
  );
}

export function isDiscoveredCamera(value: unknown): value is DiscoveredCamera {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.name) &&
    isString(value.model) &&
    isString(value.address)
  );
}

function isStreamProfile(value: unknown): value is StreamProfile {
  return (
    isRecord(value) &&
    isString(value.token) &&
    isString(value.name) &&
    isString(value.codec) &&
    isNumber(value.width) &&
    isNumber(value.height) &&
    isNumber(value.frameRate)
  );
}

export function isAdoption(value: unknown): value is Adoption {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isDiscoveredCamera(value.camera) &&
    Array.isArray(value.profiles) &&
    value.profiles.length > 0 &&
    value.profiles.every(isStreamProfile) &&
    isRecord(value.roles) &&
    isString(value.roles.mainProfileToken) &&
    isString(value.roles.subProfileToken)
  );
}

export function isListOf<Item>(isItem: Guard<Item>): Guard<ListResponse<Item>> {
  return (value): value is ListResponse<Item> =>
    isRecord(value) && Array.isArray(value.items) && value.items.every(isItem);
}

/**
 * Reads the problem details of a non-2xx answer. An error page from a proxy has
 * none, so this never fails: a field that is missing or of the wrong type is left
 * out, and the status always comes from the response itself.
 */
export function toProblem(value: unknown, status: number): ProblemDetails {
  const body = isRecord(value) ? value : {};
  const problem: ProblemDetails = {
    type: isString(body.type) ? body.type : 'about:blank',
    title: isString(body.title) ? body.title : `The server answered ${status}`,
    status,
  };
  if (isString(body.detail)) problem.detail = body.detail;
  if (Array.isArray(body.hints) && body.hints.every(isString)) problem.hints = body.hints;
  return problem;
}
