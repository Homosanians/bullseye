/*
 * Runtime checks of what the server sends. TypeScript types say nothing about a
 * JSON body, so the client checks every answer here before the UI sees it.
 */
import {
  DEVICE_KINDS,
  HEALTH_STATUSES,
  PORT_ANSWERS,
  RATE_CONTROLS,
  LINK_QUALITIES,
  PTZ_HOME_KINDS,
  PTZ_PRESET_KINDS,
  PTZ_SAVE_STORAGES,
  RECORDING_MODES,
  SCAN_KINDS,
  SCAN_STATES,
  SESSION_STATES,
  SETTING_SOURCES,
  STREAM_ROLES,
  STREAM_STATES,
  type Adoption,
  type CameraCertificate,
  type CodecOptions,
  type Coverage,
  type Device,
  type DeviceStream,
  type DiscoveredCamera,
  type EncoderApplied,
  type EncoderRange,
  type EncoderValues,
  type FootageExtent,
  type FieldError,
  type Health,
  type ListResponse,
  type PortTried,
  type ProblemDetails,
  type ProblemProfile,
  type PtzAction,
  type PtzCapabilities,
  type PtzDeleted,
  type PtzHome,
  type PtzNode,
  type PtzOffer,
  type PtzPoint,
  type PtzPreset,
  type PtzPresets,
  type PtzSelfTest,
  type RecordedSegment,
  type Scan,
  type ScanNetworks,
  type Session,
  type SettingData,
  type SettingItem,
  type SettingScalar,
  type Settings,
  type StreamEncoder,
  type StreamProfile,
  type StreamTest,
  type StreamTestResult,
  type TimeRange,
} from './types';

export type Guard<Value> = (value: unknown) => value is Value;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

const isString = (value: unknown): value is string => typeof value === 'string';
const isNumber = (value: unknown): value is number =>
  typeof value === 'number' && Number.isFinite(value);

const isNullable =
  <Value>(isValue: Guard<Value>) =>
  (value: unknown): value is Value | null =>
    value === null || isValue(value);

const isIso = (value: unknown): value is string =>
  isString(value) && !Number.isNaN(Date.parse(value));

function isOneOf<Value extends string>(values: readonly Value[], value: unknown): value is Value {
  return isString(value) && (values as readonly string[]).includes(value);
}

function isDeviceStream(value: unknown): value is DeviceStream {
  return (
    isRecord(value) &&
    isOneOf(STREAM_ROLES, value.role) &&
    isOneOf(STREAM_STATES, value.state) &&
    isNullable(isString)(value.codec) &&
    isNullable(isNumber)(value.width) &&
    isNullable(isNumber)(value.height) &&
    isNullable(isNumber)(value.frameRate) &&
    isNullable(isNumber)(value.gopSeconds) &&
    isNullable(isNumber)(value.bitrateKbps)
  );
}

/**
 * Accepts a `kind` this build does not know: `knownKind` turns it into 'camera' before the UI
 * sees it, so the guard's claim holds for what the client hands out.
 */
export function isDevice(value: unknown): value is Device {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.kind) &&
    isString(value.name) &&
    isString(value.status) &&
    isOptionalString(value.statusReason) &&
    isString(value.model) &&
    isString(value.address) &&
    (value.linkQuality === null || isOneOf(LINK_QUALITIES, value.linkQuality)) &&
    (value.lastEventAt === null ||
      (isString(value.lastEventAt) && !Number.isNaN(Date.parse(value.lastEventAt)))) &&
    isOneOf(RECORDING_MODES, value.recordingMode) &&
    Array.isArray(value.streams) &&
    value.streams.every(isDeviceStream) &&
    isOptionalCertificate(value.certificate) &&
    isOptionalCertificate(value.offeredCertificate)
  );
}

/** A device whose kind this build does not know is shown as a generic camera. */
export function knownKind(device: Device): Device {
  return (DEVICE_KINDS as readonly string[]).includes(device.kind)
    ? device
    : { ...device, kind: 'camera' };
}

/** A certificate as the box saw it: a 64-digit upper-case fingerprint, a subject and two dates. */
export function isCameraCertificate(value: unknown): value is CameraCertificate {
  return (
    isRecord(value) &&
    isString(value.sha256) &&
    /^[0-9A-F]{64}$/.test(value.sha256) &&
    isString(value.subject) &&
    isString(value.notBefore) &&
    !Number.isNaN(Date.parse(value.notBefore)) &&
    isString(value.notAfter) &&
    !Number.isNaN(Date.parse(value.notAfter))
  );
}

/** Absent, null or a string. */
const isOptionalString = (value: unknown): boolean =>
  value === undefined || value === null || isString(value);

/** Absent, null or a certificate. */
function isOptionalCertificate(value: unknown): boolean {
  return value === undefined || value === null || isCameraCertificate(value);
}

function isPortTried(value: unknown): value is PortTried {
  return (
    isRecord(value) &&
    isNumber(value.port) &&
    typeof value.secure === 'boolean' &&
    isOneOf(PORT_ANSWERS, value.answer) &&
    isString(value.words)
  );
}

export function isDiscoveredCamera(value: unknown): value is DiscoveredCamera {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.name) &&
    isString(value.model) &&
    isString(value.address) &&
    (value.port === undefined || isNullable(isNumber)(value.port)) &&
    (value.secure === undefined || typeof value.secure === 'boolean') &&
    (value.tried === undefined ||
      value.tried === null ||
      (Array.isArray(value.tried) && value.tried.every(isPortTried))) &&
    isOptionalCertificate(value.certificate)
  );
}

export function isScan(value: unknown): value is Scan {
  return (
    isRecord(value) &&
    isOneOf(SCAN_KINDS, value.kind) &&
    isOneOf(SCAN_STATES, value.state) &&
    isNumber(value.done) &&
    isNumber(value.total) &&
    Array.isArray(value.cameras) &&
    value.cameras.every(isDiscoveredCamera) &&
    isNullable(isString)(value.message) &&
    (value.openPorts === undefined ||
      value.openPorts === null ||
      (Array.isArray(value.openPorts) && value.openPorts.every(isNumber)))
  );
}

export function isScanNetworks(value: unknown): value is ScanNetworks {
  return (
    isRecord(value) &&
    isNullable(isString)(value.suggested) &&
    Array.isArray(value.networks) &&
    value.networks.every(isString) &&
    typeof value.inContainer === 'boolean' &&
    (value.multicast === undefined || typeof value.multicast === 'boolean') &&
    (value.scanOnOpen === undefined || typeof value.scanOnOpen === 'boolean') &&
    (value.networkScan === undefined || typeof value.networkScan === 'boolean') &&
    (value.cameraNetworks === undefined ||
      (Array.isArray(value.cameraNetworks) && value.cameraNetworks.every(isString)))
  );
}

function isStreamProfile(value: unknown): value is StreamProfile {
  return (
    isRecord(value) &&
    isString(value.token) &&
    isString(value.name) &&
    isNullable(isString)(value.codec) &&
    isNullable(isNumber)(value.width) &&
    isNullable(isNumber)(value.height) &&
    isNullable(isNumber)(value.frameRate)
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

function isFieldError(value: unknown): value is FieldError {
  return (
    isRecord(value) &&
    isString(value.path) &&
    isString(value.message) &&
    (value.cameraId === undefined || isNullable(isString)(value.cameraId))
  );
}

export function isSession(value: unknown): value is Session {
  return (
    isRecord(value) && isOneOf(SESSION_STATES, value.state) && isNullable(isString)(value.userName)
  );
}

export function isTimeRange(value: unknown): value is TimeRange {
  return isRecord(value) && isIso(value.start) && isIso(value.end);
}

export function isFootageExtent(value: unknown): value is FootageExtent {
  return (
    isRecord(value) &&
    Array.isArray(value.streams) &&
    value.streams.every(
      (stream) => isRecord(stream) && isTimeRange(stream) && isOneOf(STREAM_ROLES, stream.role),
    )
  );
}

export function isCoverage(value: unknown): value is Coverage {
  return (
    isRecord(value) &&
    Array.isArray(value.streams) &&
    value.streams.every(
      (stream) =>
        isRecord(stream) &&
        isOneOf(STREAM_ROLES, stream.role) &&
        Array.isArray(stream.ranges) &&
        stream.ranges.every(isTimeRange),
    ) &&
    Array.isArray(value.drops) &&
    value.drops.every(
      (drop) =>
        isRecord(drop) &&
        isTimeRange(drop) &&
        isOneOf(STREAM_ROLES, drop.role) &&
        // Any text: a cause this build does not know is worded in general, not refused.
        isString(drop.cause),
    )
  );
}

export function isRecordedSegment(value: unknown): value is RecordedSegment {
  return (
    isRecord(value) &&
    isIso(value.start) &&
    isNumber(value.durationMs) &&
    isNumber(value.sizeBytes) &&
    typeof value.open === 'boolean'
  );
}

function isStreamTestResult(value: unknown): value is StreamTestResult {
  return (
    isRecord(value) &&
    isOneOf(STREAM_ROLES, value.role) &&
    typeof value.connected === 'boolean' &&
    isNullable(isString)(value.codec) &&
    isNullable(isNumber)(value.width) &&
    isNullable(isNumber)(value.height) &&
    isNullable(isNumber)(value.frameRate) &&
    isNullable(isNumber)(value.gopSeconds) &&
    isNullable(isNumber)(value.bitrateKbps) &&
    isNullable(isString)(value.problem)
  );
}

export function isStreamTest(value: unknown): value is StreamTest {
  return (
    isRecord(value) &&
    Array.isArray(value.streams) &&
    value.streams.every(isStreamTestResult) &&
    isNullable(isNumber)(value.storageBytesPerDay) &&
    typeof value.passed === 'boolean'
  );
}

const isSettingScalar = (value: unknown): value is SettingScalar =>
  isNumber(value) || isString(value) || typeof value === 'boolean';

const isSettingItem = (value: unknown): value is SettingItem =>
  isString(value) || (isRecord(value) && Object.values(value).every(isSettingScalar));

const isSettingData = (value: unknown): value is SettingData | null =>
  value === null || isSettingScalar(value) || (Array.isArray(value) && value.every(isSettingItem));

export function isSettings(value: unknown): value is Settings {
  return (
    isRecord(value) &&
    isNumber(value.revision) &&
    (value.unreadable === undefined || typeof value.unreadable === 'boolean') &&
    Array.isArray(value.values) &&
    value.values.every(
      (entry) =>
        isRecord(entry) &&
        isString(entry.path) &&
        isSettingData(entry.value) &&
        isOneOf(SETTING_SOURCES, entry.source) &&
        isString(entry.unit) &&
        isString(entry.description),
    )
  );
}

const isStreamEstimate = (value: unknown): boolean =>
  isRecord(value) &&
  isString(value.cameraId) &&
  (value.stream === 'main' || value.stream === 'sub') &&
  isNumber(value.budgetBytes) &&
  isNumber(value.usedBytes) &&
  isNullable(isNumber)(value.bytesPerDay) &&
  isNullable(isNumber)(value.estimatedDays) &&
  isNullable(isIso)(value.oldest) &&
  typeof value.settled === 'boolean';

export function isHealth(value: unknown): value is Health {
  if (!isRecord(value)) return false;
  const { storage } = value;
  return (
    isOneOf(HEALTH_STATUSES, value.status) &&
    Array.isArray(value.alerts) &&
    value.alerts.every(
      (alert) =>
        isRecord(alert) &&
        isString(alert.kind) &&
        (alert.severity === 'info' || alert.severity === 'warning' || alert.severity === 'error') &&
        isString(alert.message) &&
        isNullable(isString)(alert.cameraId) &&
        isIso(alert.since),
    ) &&
    (storage === null ||
      (isRecord(storage) &&
        isNumber(storage.limitBytes) &&
        isNumber(storage.usedBytes) &&
        isNullable(isNumber)(storage.filesystemBytes) &&
        isNullable(isNumber)(storage.reachDays) &&
        isNumber(storage.totalDays) &&
        typeof storage.limitedByFreeSpace === 'boolean' &&
        (storage.strategy === 'space' || storage.strategy === 'days') &&
        Array.isArray(storage.streams) &&
        storage.streams.every(isStreamEstimate)))
  );
}

export function isListOf<Item>(isItem: Guard<Item>): Guard<ListResponse<Item>> {
  return (value): value is ListResponse<Item> =>
    isRecord(value) && Array.isArray(value.items) && value.items.every(isItem);
}

function isProblemProfile(value: unknown): value is ProblemProfile {
  return (
    isRecord(value) && isString(value.token) && isString(value.reason) && isString(value.detail)
  );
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
  if (Array.isArray(body.errors) && body.errors.every(isFieldError)) problem.errors = body.errors;
  if (Array.isArray(body.tried) && body.tried.every(isPortTried)) problem.tried = body.tried;
  if (Array.isArray(body.profiles) && body.profiles.every(isProblemProfile)) {
    problem.profiles = body.profiles;
  }
  if (isCameraCertificate(body.certificate)) problem.certificate = body.certificate;
  if (isString(body.cameraId)) problem.cameraId = body.cameraId;
  if (typeof body.canTrust === 'boolean') problem.canTrust = body.canTrust;
  if (typeof body.changed === 'boolean') problem.changed = body.changed;
  if (isString(body.heldBy)) problem.heldBy = body.heldBy;
  if (isNumber(body.retryAfterSeconds)) problem.retryAfterSeconds = body.retryAfterSeconds;
  if (
    Array.isArray(body.uses) &&
    body.uses.every((use) => isRecord(use) && isString(use.kind) && isString(use.description))
  ) {
    problem.uses = body.uses as { kind: string; description: string }[];
  }
  return problem;
}

// ---------- Stream tuning ----------

const isOptionalNumber = (value: unknown): boolean =>
  value === undefined || value === null || isNumber(value);

function isEncoderValues(value: unknown): value is EncoderValues {
  return (
    isRecord(value) &&
    isOptionalString(value.encoding) &&
    isOptionalNumber(value.width) &&
    isOptionalNumber(value.height) &&
    isOptionalNumber(value.frameRate) &&
    isOptionalNumber(value.govLength) &&
    isOptionalNumber(value.bitrateKbps) &&
    (value.rateControl === undefined ||
      value.rateControl === null ||
      isOneOf(RATE_CONTROLS, value.rateControl)) &&
    isOptionalNumber(value.quality) &&
    isOptionalString(value.profile)
  );
}

function isEncoderRange(value: unknown): value is EncoderRange {
  return isRecord(value) && isNumber(value.min) && isNumber(value.max);
}

const isNullableRange = isNullable(isEncoderRange);

function isCodecOptions(value: unknown): value is CodecOptions {
  return (
    isRecord(value) &&
    isString(value.encoding) &&
    Array.isArray(value.resolutions) &&
    value.resolutions.every(
      (size) => isRecord(size) && isNumber(size.width) && isNumber(size.height),
    ) &&
    Array.isArray(value.frameRates) &&
    value.frameRates.every(isNumber) &&
    isNullableRange(value.frameRateRange) &&
    isNullableRange(value.govLengthRange) &&
    isNullableRange(value.bitrateRangeKbps) &&
    isNullableRange(value.qualityRange) &&
    Array.isArray(value.profiles) &&
    value.profiles.every(isString) &&
    Array.isArray(value.rateControls) &&
    value.rateControls.every((mode) => isOneOf(RATE_CONTROLS, mode))
  );
}

export function isStreamEncoder(value: unknown): value is StreamEncoder {
  return (
    isRecord(value) &&
    isOneOf(STREAM_ROLES, value.role) &&
    (value.current === null || isEncoderValues(value.current)) &&
    Array.isArray(value.options) &&
    value.options.every(isCodecOptions) &&
    typeof value.adjustable === 'boolean' &&
    Array.isArray(value.notes) &&
    value.notes.every(isString)
  );
}

// ---------- PTZ ----------

const isBoolean = (value: unknown): value is boolean => typeof value === 'boolean';

function isPtzPoint(value: unknown): value is PtzPoint {
  return (
    isRecord(value) &&
    isNullable(isNumber)(value.pan) &&
    isNullable(isNumber)(value.tilt) &&
    isNullable(isNumber)(value.zoom)
  );
}

function isPtzPreset(value: unknown): value is PtzPreset {
  return (
    isRecord(value) &&
    isString(value.key) &&
    isString(value.name) &&
    isOneOf(PTZ_PRESET_KINDS, value.kind) &&
    isNullable(isString)(value.token) &&
    isBoolean(value.missing) &&
    isNullable(isString)(value.cameraName) &&
    isNullable(isPtzPoint)(value.position) &&
    isNullable(isIso)(value.lastSeen) &&
    isBoolean(value.isHome)
  );
}

export function isPtzAction(value: unknown): value is PtzAction {
  return (
    isRecord(value) &&
    isBoolean(value.ok) &&
    isBoolean(value.verified) &&
    isString(value.note) &&
    isNullable(isPtzPreset)(value.preset) &&
    isNullable(isPtzPoint)(value.position) &&
    isBoolean(value.superseded) &&
    isNullable(isString)(value.method)
  );
}

export function isPtzPresets(value: unknown): value is PtzPresets {
  return (
    isRecord(value) &&
    Array.isArray(value.presets) &&
    value.presets.every(isPtzPreset) &&
    Array.isArray(value.imported) &&
    value.imported.every(isString) &&
    Array.isArray(value.vanished) &&
    value.vanished.every(isString)
  );
}

export function isPtzDeleted(value: unknown): value is PtzDeleted {
  return (
    isRecord(value) &&
    isPtzAction(value.result) &&
    Array.isArray(value.uses) &&
    value.uses.every((use) => isRecord(use) && isString(use.kind) && isString(use.description))
  );
}

function isPtzOffer(value: unknown): value is PtzOffer {
  return (
    isRecord(value) &&
    isBoolean(value.move) &&
    isBoolean(value.zoom) &&
    isBoolean(value.center) &&
    isBoolean(value.presets) &&
    isBoolean(value.savePreset) &&
    (value.saveStorage === null || isOneOf(PTZ_SAVE_STORAGES, value.saveStorage)) &&
    isBoolean(value.removePreset) &&
    isBoolean(value.goHome) &&
    isBoolean(value.setHome) &&
    (value.homeKind === null || isOneOf(PTZ_HOME_KINDS, value.homeKind)) &&
    isBoolean(value.selfTest)
  );
}

function isPtzHome(value: unknown): value is PtzHome {
  return isRecord(value) && isBoolean(value.supported) && isBoolean(value.settable);
}

function isPtzNode(value: unknown): value is PtzNode {
  return (
    isRecord(value) &&
    isBoolean(value.continuousPanTilt) &&
    isBoolean(value.continuousZoom) &&
    isBoolean(value.relativePanTilt) &&
    isBoolean(value.relativeFov) &&
    isBoolean(value.relativeZoom) &&
    isBoolean(value.absolute) &&
    isNumber(value.maxPresets) &&
    isBoolean(value.homeClaimed)
  );
}

export function isPtzCapabilities(value: unknown): value is PtzCapabilities {
  return (
    isRecord(value) &&
    isBoolean(value.hasPtz) &&
    isBoolean(value.tested) &&
    isNullable(isIso)(value.testedAt) &&
    isBoolean(value.canMove) &&
    isBoolean(value.canReportPosition) &&
    isBoolean(value.canAbsolute) &&
    isBoolean(value.canSavePreset) &&
    isBoolean(value.canRemovePreset) &&
    isBoolean(value.homeWorks) &&
    isRecord(value.reasons) &&
    Object.values(value.reasons).every(isString) &&
    isNullable(isString)(value.leftoverTestPreset) &&
    isPtzOffer(value.offer) &&
    isNullable(isPtzNode)(value.node) &&
    isPtzHome(value.home)
  );
}

export function isPtzSelfTest(value: unknown): value is PtzSelfTest {
  return (
    isRecord(value) &&
    isPtzCapabilities(value.capabilities) &&
    Array.isArray(value.notes) &&
    value.notes.every(isString)
  );
}

export function isEncoderApplied(value: unknown): value is EncoderApplied {
  return (
    isRecord(value) &&
    isEncoderValues(value.applied) &&
    (value.readBack === null || isEncoderValues(value.readBack)) &&
    (value.note === undefined || value.note === null || isString(value.note)) &&
    Array.isArray(value.differences) &&
    value.differences.every(
      (difference) =>
        isRecord(difference) &&
        isString(difference.field) &&
        isString(difference.wanted) &&
        isString(difference.actual),
    ) &&
    typeof value.restartExpected === 'boolean'
  );
}
