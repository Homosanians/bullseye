/*
 * Runtime checks of what the server sends. TypeScript types say nothing about a
 * JSON body, so the client checks every answer here before the UI sees it.
 */
import {
  ACCESS_LEVELS,
  ACCESS_RIGHTS,
  MODE_REASONS,
  type ModesView,
  MODE_SETTING_PATHS,
  type ModeSettingsView,
  type AccessRight,
  type AccessToken,
  type AccessTokenCreated,
  type SuggestedSetupResult,
  MODEL_LINK_STATES,
  MODEL_STATES,
  type ModelCard,
  type ModelLibrary,
  type ModelLinkProgress,
  type ModelTest,
  CLOCK_STATES,
  DEVICE_KINDS,
  EVENT_CLASSES,
  EVENT_SEVERITIES,
  LIVE_VIEW_CYCLE_MAX_S,
  LIVE_VIEW_CYCLE_MIN_S,
  LIVE_VIEW_MAX_PAGES,
  LIVE_VIEW_PRESETS,
  type LiveView,
  type LiveViewCycle,
  type LiveViewLayout,
  type LiveViewPreset,
  type LiveViewsResponse,
  DETECTOR_LABELS,
  EVENT_TIME_SOURCES,
  FOOTAGE_STATES,
  ZONE_KINDS,
  MAIL_SECURITIES,
  NOTIFICATION_GROUPS,
  NOTIFICATION_TRIGGERS,
  isAlertRuleTrigger,
  PERMISSIONS,
  USER_STATUSES,
  FEATURE_LEVELS,
  type FeatureLevel,
  type UserFeature,
  HEALTH_STATUSES,
  PORT_ANSWERS,
  RATE_CONTROLS,
  LINK_QUALITIES,
  PTZ_HOME_KINDS,
  PTZ_STEP_ROUTES,
  PTZ_STEP_VERDICTS,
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
  type AuditEntryModel,
  type BoxEventModel,
  type HealthProblem,
  type CameraHealth,
  type EventListResponse,
  type BoxTime,
  type CameraClock,
  type CameraEventPath,
  type CameraScopeModel,
  type Case,
  type CaseClip,
  type CaseSummary,
  type CameraCounted,
  type EventKind,
  type Invite,
  type InviteInspected,
  type MailServer,
  type Me,
  type NetworkChecks,
  type UpdateOffer,
  type UpdateResult,
  type Updates,
  type NetworkFacts,
  type NetworkInterfaceFacts,
  type NotificationRule,
  type NotificationRules,
  type NotificationTestResult,
  type PushDevice,
  type PushDeviceTest,
  type DeliverySettings,
  type UserDelivery,
  type ShareCreated,
  type ShareLinkModel,
  type SharedCase,
  type SharedClip,
  type SharedDownload,
  type UserCreated,
  type UserSummary,
  type CameraCertificate,
  type CodecOptions,
  type CodecFigures,
  type Coverage,
  type Device,
  type DeviceStream,
  type DiscoveredCamera,
  type EncoderApplied,
  type EncoderRange,
  type EncoderValues,
  type EventDetails,
  type EventHit,
  type EventSearchResponse,
  type FootageDay,
  type FootageDayStream,
  type FootageDays,
  type IntelligenceStatus,
  type AlertRule,
  type AlertWhy,
  type FalseAlarmResult,
  type FeedFilter,
  type FeedGroup,
  type FeedPage,
  type FeedRow,
  type FeedView,
  type UnreviewedCount,
  WHY_PUSH_REASONS,
  WHY_PUSH_STATES,
  type RuleConditions,
  type RulePreview,
  type RuleSummary,
  RULE_URGENCIES,
  RULE_TRIGGERS,
  type SystemMetrics,
  type AiLoad,
  type MetricsSeries,
  type Zone,
  type PrivacyMasksAnswer,
  type ZonePoint,
  type FootageExtent,
  type FieldError,
  type Health,
  type DeletedCameraFootage,
  type DeletedCamera,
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
  type PtzSteps,
  type PtzPoint,
  type PtzPreset,
  type PtzPresets,
  type PtzFollow,
  type PtzFollowBox,
  type PtzFollowMessage,
  type PtzFollowState,
  type AutotrackChange,
  type CameraFollowRule,
  type PtzResponse,
  type PtzRewritten,
  type PtzSelfTest,
  type PtzSpeedStep,
  type PtzCalibrationAxis,
  type PtzCalibrationPoint,
  type PtzCalibrationStart,
  type PtzCalibrationStep,
  AUDIO_ENCODINGS,
  type AudioEncoder,
  type AudioEncoderApplied,
  type AudioEncoderValues,
  type CameraAudio,
  type RecordedSegment,
  type SegmentAudio,
  type StreamAudio,
  TALK_HOWS,
  type TalkFacts,
  type Scan,
  type ScanNetworks,
  type Session,
  type SettingData,
  type SettingItem,
  type SettingScalar,
  type Settings,
  type StreamEncoder,
  type StreamAudioStats,
  type StreamAudioTranscodeStats,
  type StreamBoxStats,
  type StreamIngestStats,
  type StreamRelayStats,
  type StreamSocketStats,
  type StreamStall,
  type StreamStats,
  type StreamProfile,
  type StreamTest,
  type StreamTestResult,
  type SegmentListResponse,
  type TimeRange,
  MODULE_LICENCE_KINDS,
  MODULE_MENUS,
  MODULE_PERMISSION_LEVELS,
  MODULE_STATES,
  REINDEX_STATES,
  TIER2_CLASSES,
  type ModuleDataInfo,
  type ModuleInfo,
  type ModuleModelDownload,
  type PlateList,
  type PlateListMember,
  type PlateListMembersResponse,
  type PlateListRef,
  type PlateListsResponse,
  type ModuleThingsResponse,
  PLATE_READ_MATCHES,
  type PlateRead,
  type PlateReadMatch,
  type PlateReadPart,
  type PlateReadsPage,
  type ReindexJob,
  type ReindexJobsPage,
  type ReindexJobsResponse,
  type ReindexStale,
  type ReindexStaleResponse,
  type Tier2Backlog,
  type Tier2BacklogRow,
  type Vehicle,
  type VehiclesResponse,
  type StaticPlace,
  type StaticPlacesResponse,
  FACE_CONFIDENCE_WORDS,
  FACE_METHODS,
  FACE_SAMPLE_SOURCES,
  FACE_UNCLEAR_REASONS,
  type FaceCalibration,
  type PrivacyPreset,
  type PrivacyPresetValue,
  type PrivacyPresets,
  type FaceIdentitiesResponse,
  type FaceSeen,
  type FaceSeenResponse,
  type FaceGroupEnrolled,
  type FaceIdentity,
  type FaceIdentityRef,
  type FaceIdentitySummary,
  type FaceList,
  type FaceListMember,
  type FaceListMembersResponse,
  type FaceListsResponse,
  type FacePhotoCheck,
  type FaceSample,
  type FaceSighting,
  type FaceSightingAnswer,
  type FaceSightingsPage,
  type UnknownFaceGroup,
  type UnknownFaceGroupsResponse,
  type UnknownFaceGroupSightingsPage,
  type FaceGroupSplit,
  FILTER_VISIBILITIES,
  NOTICE_DELIVERIES,
  NOTICE_LEVELS,
  SUBSCRIPTION_CHANNELS,
  SUBSCRIPTION_POLICIES,
  SUBSCRIPTION_SET_BY,
  type FilterConditions,
  type FilterPlace,
  type FilterPreview,
  type FilterPreviewRow,
  type FilterRule,
  type FilterAudience,
  type FilterRuleBadge,
  type FilterSummary,
  type CameraFilters,
  type FilterSubscription,
  type MyFilterSubscription,
  type NoticeLogPage,
  type EventExplain,
  type ExplainCondition,
  type ExplainNotice,
  type ExplainReason,
  EXPLAIN_STATES,
  type NoticeLogRow,
  type SavedFilter,
  type SavedFilterList,
  type SubscriptionActivity,
  type SubscriptionTest,
  type ReplayStarted,
  type ReplayTraceMessage,
  type ReplayValues,
  type TraceBox,
  type TraceRecord,
  SMART_SEARCH_CHIP_KINDS,
  SMART_SEARCH_ITEM_KINDS,
  SMART_SEARCH_NOT_SEARCHED,
  SMART_SEARCH_REASON_KINDS,
  SMART_SEARCH_REASON_WORDS,
  SMART_SEARCH_SCENE_TRIGGERS,
  SMART_SEARCH_TEXT_NOT_READ,
  SMART_SEARCH_NOT_COMPARABLE,
  SMART_SEARCH_WORDS,
  type SmartSearchAnswer,
  type SmartSearchAttribute,
  type SmartSearchItem,
  type SmartSearchObject,
  type SmartSearchReason,
  type SmartSearchScene,
  type SmartSearchVocabulary,
  type SmartSearchVocabularyEntry,
  type Preferences,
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
    (value.recordedStreams === undefined ||
      value.recordedStreams === null ||
      isString(value.recordedStreams)) &&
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

/**
 * Accepts an answer without `me`, as an older server sends: `withMe` (in the
 * client) turns it into null before the UI sees it, as `knownKind` does for a device.
 */
export function isSession(value: unknown): value is Session {
  return (
    isRecord(value) &&
    isOneOf(SESSION_STATES, value.state) &&
    isNullable(isString)(value.userName) &&
    (value.me === undefined || value.me === null || isMe(value.me))
  );
}

/** A session answer with `me` always present. */
export function withMe(session: Session): Session {
  return { ...session, me: session.me ?? null };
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
    typeof value.open === 'boolean' &&
    // An older server sends no `audio`; a missing key is no audio.
    (value.audio === undefined || isNullable(isSegmentAudio)(value.audio))
  );
}

/** `GET devices/{id}/segments`. A box from before the flag sends none: the list is whole. */
export function isSegmentList(value: unknown): value is SegmentListResponse {
  return (
    isListOf(isRecordedSegment)(value) &&
    isRecord(value) &&
    (value.indexIncomplete === undefined || typeof value.indexIncomplete === 'boolean')
  );
}

function isSegmentAudio(value: unknown): value is SegmentAudio {
  return (
    isRecord(value) &&
    isString(value.codec) &&
    isNumber(value.sampleRate) &&
    isNumber(value.channels) &&
    typeof value.expired === 'boolean'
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

// A member of a record may itself be a list of items (`plates.own_formats`: a format's `sets`).
const isSettingItem = (value: unknown): value is SettingItem =>
  isString(value) ||
  (isRecord(value) &&
    Object.values(value).every(
      (member) => isSettingScalar(member) || (Array.isArray(member) && member.every(isSettingItem)),
    ));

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
  typeof value.settled === 'boolean' &&
  (value.provisional === undefined || typeof value.provisional === 'boolean');

export const isDeletedCamera = (value: unknown): value is DeletedCamera =>
  isRecord(value) &&
  isString(value.cameraId) &&
  isNullable(isString)(value.name) &&
  isIso(value.deletedAt);

export function isDeletedCameraFootage(value: unknown): value is DeletedCameraFootage {
  return (
    isRecord(value) &&
    isString(value.cameraId) &&
    isString(value.name) &&
    ['deletedBytes', 'deletedSegments', 'keptBytes', 'keptSegments', 'cases', 'leftBytes'].every(
      (key) => typeof value[key] === 'number',
    )
  );
}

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
        (alert.moduleId === undefined || isNullable(isString)(alert.moduleId)) &&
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
        storage.streams.every(isStreamEstimate) &&
        Array.isArray(storage.deletedCameras) &&
        storage.deletedCameras.every(isDeletedCamera) &&
        isOptionalNumber(storage.lockedBytes) &&
        isOptionalNumber(storage.casesOnlyBytes)))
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
  if (typeof body.sameUser === 'boolean') problem.sameUser = body.sameUser;
  if (isString(body.setting)) problem.setting = body.setting;
  if (typeof body.turnOn === 'boolean') problem.turnOn = body.turnOn;
  if (typeof body.moving === 'boolean') problem.moving = body.moving;
  if (isString(body.reason)) problem.reason = body.reason;
  if (isString(body.usedBy)) problem.usedBy = body.usedBy;
  // PROBLEM_MODULE_OFF's module: a search by a module that is off names it, with the way to its tab.
  if (isString(body.module)) problem.module = body.module;
  if (isNumber(body.maxSeconds)) problem.maxSeconds = body.maxSeconds;
  if (isString(body.replayingUser)) problem.replayingUser = body.replayingUser;
  // PROBLEM_FACE_GROUP_LINKED's person: without it a linked face or group could never be asked about.
  if (
    isRecord(body.linkedPerson) &&
    isString(body.linkedPerson.id) &&
    isString(body.linkedPerson.name)
  ) {
    problem.linkedPerson = { id: body.linkedPerson.id, name: body.linkedPerson.name };
  }
  // PROBLEM_FACE_SPLIT_FROM's and PROBLEM_FACE_NOT_PERSON's person, named in the add's question.
  for (const key of ['splitFrom', 'notPerson'] as const) {
    const person = body[key];
    if (isRecord(person) && isString(person.id) && isString(person.name)) {
      problem[key] = { id: person.id, name: person.name };
    }
  }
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
    value.notes.every(isString) &&
    (value.videoByHand === undefined || value.videoByHand === null || isString(value.videoByHand))
  );
}

// ---------- Stream stats ----------

function isStreamStall(value: unknown): value is StreamStall {
  return isRecord(value) && isIso(value.start) && isNumber(value.durationMs);
}

function isIngestStats(value: unknown): value is StreamIngestStats {
  return (
    isRecord(value) &&
    isNullable(isString)(value.codec) &&
    isNullable(isNumber)(value.width) &&
    isNullable(isNumber)(value.height) &&
    isNullable(isNumber)(value.framesPerSecond) &&
    isNullable(isNumber)(value.bitrateKbps) &&
    isNullable(isNumber)(value.gopSeconds) &&
    isNumber(value.framesReceived) &&
    isNumber(value.framesWritten) &&
    isNumber(value.framesDropped) &&
    isNullable(isNumber)(value.lastFrameAgeMs) &&
    isNullable(isNumber)(value.clockDriftMs) &&
    isNumber(value.reconnects) &&
    isNullable(isStreamStall)(value.lastStall)
  );
}

function isSocketStats(value: unknown): value is StreamSocketStats {
  return (
    isRecord(value) &&
    isNumber(value.bytesSent) &&
    isNumber(value.sendingForMs) &&
    isNumber(value.slowSends) &&
    isNumber(value.longestSendMs) &&
    isNumber(value.openMs)
  );
}

function isRelayStats(value: unknown): value is StreamRelayStats {
  return (
    isRecord(value) &&
    isNumber(value.viewers) &&
    isNumber(value.waitingBytes) &&
    isNumber(value.viewersTooSlow) &&
    isNumber(value.sockets) &&
    Array.isArray(value.items) &&
    value.items.every(isSocketStats)
  );
}

function isBoxStats(value: unknown): value is StreamBoxStats {
  return (
    isRecord(value) &&
    isNullable(isNumber)(value.mediaCpuPercent) &&
    isNullable(isNumber)(value.controlCpuPercent) &&
    isNullable(isNumber)(value.systemCpuPercent) &&
    isNumber(value.mediaWorkingSetBytes) &&
    isNumber(value.controlWorkingSetBytes)
  );
}

function isAudioTranscodeStats(value: unknown): value is StreamAudioTranscodeStats {
  return (
    isRecord(value) &&
    isString(value.target) &&
    isNumber(value.sampleRate) &&
    isNumber(value.channels) &&
    isNullable(isNumber)(value.bitrateKbps) &&
    isNumber(value.listeners) &&
    isNullable(isNumber)(value.cpuSecondsPerSecond)
  );
}

function isAudioStats(value: unknown): value is StreamAudioStats {
  return (
    isRecord(value) &&
    isString(value.codec) &&
    isNullable(isNumber)(value.sampleRate) &&
    isNullable(isNumber)(value.channels) &&
    isNullable(isNumber)(value.bitrateKbps) &&
    isNumber(value.framesReceived) &&
    isNumber(value.framesFilled) &&
    isNumber(value.framesDropped) &&
    typeof value.recorded === 'boolean' &&
    isNumber(value.listeners) &&
    Array.isArray(value.transcodes) &&
    value.transcodes.every(isAudioTranscodeStats)
  );
}

export function isStreamStats(value: unknown): value is StreamStats {
  return (
    isRecord(value) &&
    isOneOf(STREAM_ROLES, value.role) &&
    isOneOf(STREAM_STATES, value.state) &&
    isIso(value.at) &&
    isIngestStats(value.ingest) &&
    isRelayStats(value.relay) &&
    isBoxStats(value.box) &&
    isNullable(isAudioStats)(value.audio)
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
    isNullable(isString)(value.method) &&
    (value.seenTurning === undefined || isNullable(isBoolean)(value.seenTurning))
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

export function isPtzRewritten(value: unknown): value is PtzRewritten {
  return isPtzDeleted(value);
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
    isBoolean(value.selfTest) &&
    isBoolean(value.nudge) &&
    (value.centerApproximate === undefined || isBoolean(value.centerApproximate)) &&
    (value.follow === undefined || isBoolean(value.follow))
  );
}

function isPtzSteps(value: unknown): value is PtzSteps {
  return (
    isRecord(value) &&
    isOneOf(PTZ_STEP_ROUTES, value.route) &&
    isOneOf(PTZ_STEP_VERDICTS, value.steps) &&
    isOneOf(PTZ_STEP_VERDICTS, value.pulses) &&
    isNullable(isString)(value.seenBy) &&
    isNullable(isIso)(value.at) &&
    isNullable(isString)(value.learnedFrom)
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
    (value.canMoveDiagonally === undefined || isBoolean(value.canMoveDiagonally)) &&
    isBoolean(value.homeWorks) &&
    isRecord(value.reasons) &&
    Object.values(value.reasons).every(isString) &&
    isNullable(isString)(value.leftoverTestPreset) &&
    isPtzOffer(value.offer) &&
    isNullable(isPtzNode)(value.node) &&
    isPtzHome(value.home) &&
    (value.moveModes === undefined ||
      (Array.isArray(value.moveModes) && value.moveModes.every(isString))) &&
    (value.response === undefined || isNullable(isPtzResponse)(value.response)) &&
    (value.steps === undefined || isNullable(isPtzSteps)(value.steps)) &&
    (value.moveUnchecked === undefined || isBoolean(value.moveUnchecked)) &&
    (value.notSeenToMove === undefined || isBoolean(value.notSeenToMove)) &&
    (value.positionUnknown === undefined || isBoolean(value.positionUnknown)) &&
    (value.zonesResumeInMs === undefined || isNullable(isNumber)(value.zonesResumeInMs)) &&
    (value.noWayHome === undefined || isBoolean(value.noWayHome)) &&
    (value.switchedOff === undefined || isBoolean(value.switchedOff)) &&
    (value.masked === undefined || isBoolean(value.masked))
  );
}

const isPtzSpeedStep = (value: unknown): value is PtzSpeedStep =>
  isRecord(value) && isNumber(value.velocity) && isNumber(value.imageSpeed);

export function isPtzResponse(value: unknown): value is PtzResponse {
  return (
    isRecord(value) &&
    isIso(value.measuredAt) &&
    isNullable(isNumber)(value.stepDelayMs) &&
    isNullable(isNumber)(value.stepTimeMs) &&
    isNullable(isNumber)(value.continuousDelayMs) &&
    Array.isArray(value.panSpeeds) &&
    value.panSpeeds.every(isPtzSpeedStep) &&
    Array.isArray(value.tiltSpeeds) &&
    value.tiltSpeeds.every(isPtzSpeedStep) &&
    isBoolean(value.panContinuous) &&
    isBoolean(value.tiltContinuous) &&
    isRecord(value.missing) &&
    Object.values(value.missing).every(isString) &&
    (value.zoomNarrowsUpTo === undefined || isNullable(isNumber)(value.zoomNarrowsUpTo))
  );
}

export function isPtzFollow(value: unknown): value is PtzFollow {
  return isRecord(value) && isString(value.trackId) && isString(value.label);
}

const isPtzFollowBox = (value: unknown): value is PtzFollowBox =>
  isRecord(value) &&
  isNumber(value.x) &&
  isNumber(value.y) &&
  isNumber(value.width) &&
  isNumber(value.height);

export function isPtzFollowState(value: unknown): value is PtzFollowState {
  return (
    isRecord(value) &&
    isOneOf(['idle', 'following', 'lost'] as const, value.state) &&
    isNullable(isString)(value.trackId) &&
    isNullable(isString)(value.label) &&
    (value.startedBy === null ||
      isOneOf(['person', 'filter', 'everything'] as const, value.startedBy)) &&
    isNullable(isString)(value.userName) &&
    isNullable(isIso)(value.startedAt) &&
    isNullable(isPtzFollowBox)(value.box) &&
    (value.filterId === undefined || isNullable(isString)(value.filterId)) &&
    (value.filterName === undefined || isNullable(isString)(value.filterName))
  );
}

/** A camera's follow rule: the filter that starts its follows, and the filters that may. */
export function isCameraFollowRule(value: unknown): value is CameraFollowRule {
  return (
    isRecord(value) &&
    isNullable(isString)(value.filterId) &&
    isNullable(isString)(value.filterName) &&
    isNullable(isString)(value.ruleId) &&
    typeof value.on === 'boolean' &&
    typeof value.covers === 'boolean' &&
    typeof value.waitingForReturn === 'boolean' &&
    typeof value.everything === 'boolean' &&
    Array.isArray(value.filters) &&
    value.filters.every(
      (choice: unknown) => isRecord(choice) && isString(choice.filterId) && isString(choice.name),
    )
  );
}

/** A message of a camera's follow socket; a type this app does not know is not one (ignore it). */
export function isPtzFollowMessage(value: unknown): value is PtzFollowMessage {
  if (!isRecord(value)) return false;
  if (value.type === 'end') return isString(value.reason);
  return (
    value.type === 'box' &&
    isString(value.trackId) &&
    isString(value.label) &&
    isPtzFollowBox(value.box) &&
    isBoolean(value.matched) &&
    isIso(value.at)
  );
}

/** The `autotrack` member of an events socket message. */
export function isAutotrackChange(value: unknown): value is AutotrackChange {
  return (
    isRecord(value) &&
    isString(value.cameraId) &&
    isOneOf(['started', 'ended'] as const, value.state) &&
    isString(value.trackId) &&
    isString(value.label) &&
    isOneOf(['person', 'filter', 'everything'] as const, value.startedBy) &&
    (value.reason === undefined || isString(value.reason)) &&
    (value.by === undefined || isString(value.by)) &&
    isIso(value.at) &&
    (value.filterId === undefined || isString(value.filterId)) &&
    (value.filterName === undefined || isString(value.filterName))
  );
}

const isPtzCalibrationAxis = (value: unknown): value is PtzCalibrationAxis =>
  value === 'pan' || value === 'tilt';

export function isPtzCalibrationStart(value: unknown): value is PtzCalibrationStart {
  return (
    isRecord(value) &&
    isNumber(value.panShare) &&
    isNumber(value.tiltShare) &&
    isBoolean(value.panCalibrated) &&
    isBoolean(value.tiltCalibrated) &&
    isBoolean(value.swapAxes)
  );
}

export function isPtzCalibrationStep(value: unknown): value is PtzCalibrationStep {
  return (
    isRecord(value) &&
    isPtzCalibrationAxis(value.axis) &&
    (value.direction === 'positive' || value.direction === 'negative') &&
    isNumber(value.reached)
  );
}

export function isPtzCalibrationPoint(value: unknown): value is PtzCalibrationPoint {
  return (
    isRecord(value) &&
    isPtzCalibrationAxis(value.axis) &&
    isNumber(value.share) &&
    isNumber(value.measured)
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

// ---------- Audio ----------

const AUDIO_STATES = ['none', 'off', 'on'] as const;

function isStreamAudio(value: unknown): value is StreamAudio {
  return (
    isRecord(value) &&
    isOneOf(STREAM_ROLES, value.role) &&
    isOneOf(AUDIO_STATES, value.state) &&
    isNullable(isString)(value.codec) &&
    isNullable(isNumber)(value.sampleRate) &&
    isNullable(isNumber)(value.channels) &&
    typeof value.recordable === 'boolean'
  );
}

export function isTalkFacts(value: unknown): value is TalkFacts {
  if (!isRecord(value)) return false;
  if (value.supported === false) return true;
  return (
    value.supported === true &&
    isOneOf(TALK_HOWS, value.how) &&
    isNullable(isString)(value.vendorApi) &&
    isString(value.codec) &&
    isNumber(value.sampleRate)
  );
}

export function isCameraAudio(value: unknown): value is CameraAudio {
  return (
    isRecord(value) &&
    isString(value.deviceId) &&
    typeof value.hasInput === 'boolean' &&
    Array.isArray(value.streams) &&
    value.streams.every(isStreamAudio) &&
    isNullable(isIso)(value.readAt) &&
    isNullable(isString)(value.transcodeTarget) &&
    isNullable(isTalkFacts)(value.talk)
  );
}

function isAudioEncoderValues(value: unknown): value is AudioEncoderValues {
  return (
    isRecord(value) &&
    (value.encoding === undefined || isOneOf(AUDIO_ENCODINGS, value.encoding)) &&
    isOptionalNumber(value.sampleRateKhz) &&
    isOptionalNumber(value.bitrateKbps)
  );
}

export function isAudioEncoder(value: unknown): value is AudioEncoder {
  return (
    isRecord(value) &&
    isOneOf(STREAM_ROLES, value.role) &&
    isOneOf(AUDIO_STATES, value.state) &&
    isNullable(isAudioEncoderValues)(value.current) &&
    Array.isArray(value.options) &&
    value.options.every(
      (option) =>
        isRecord(option) &&
        isString(option.encoding) &&
        Array.isArray(option.sampleRatesKhz) &&
        option.sampleRatesKhz.every(isNumber) &&
        Array.isArray(option.bitratesKbps) &&
        option.bitratesKbps.every(isNumber),
    ) &&
    typeof value.canTurnOn === 'boolean' &&
    typeof value.recommendAac === 'boolean' &&
    isStringArray(value.notes)
  );
}

export function isAudioEncoderApplied(value: unknown): value is AudioEncoderApplied {
  return (
    isRecord(value) &&
    isNullable(isAudioEncoderValues)(value.applied) &&
    Array.isArray(value.differences) &&
    value.differences.every(
      (difference) =>
        isRecord(difference) &&
        isString(difference.field) &&
        isString(difference.wanted) &&
        isString(difference.actual),
    )
  );
}

// ---------- People, events, audit, notifications, cases, network and time ----------

const isStringArray = (value: unknown): value is string[] =>
  Array.isArray(value) && value.every(isString);

const isNullableIso = isNullable(isIso);

function isCameraScope(value: unknown): value is CameraScopeModel {
  return (
    isRecord(value) &&
    (value.kind === 'allExcept' || value.kind === 'noneExcept') &&
    isStringArray(value.cameras)
  );
}

/**
 * A list of permission names. A name this app does not know (from a newer server) is no reason to
 * refuse a session or a user: it is dropped from the list in place, so the app acts on the
 * permissions it knows and a newer server never locks anyone out.
 */
const isPermissions = (value: unknown): boolean => {
  if (!isStringArray(value)) return false;
  const known = value.filter((permission) => isOneOf(PERMISSIONS, permission));
  if (known.length !== value.length) value.splice(0, value.length, ...known);
  return true;
};

export function isMe(value: unknown): value is Me {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.name) &&
    isNullable(isString)(value.email) &&
    isOneOf(ACCESS_LEVELS, value.level) &&
    isPermissions(value.permissions) &&
    isBoolean(value.isAdmin) &&
    isBoolean(value.mustChangePassword) &&
    (value.playback === undefined ||
      (isRecord(value.playback) && isNumber(value.playback.eventLeadInSeconds))) &&
    (value.features === undefined || isFeatureLevels(value.features)) &&
    (value.theme === undefined ||
      value.theme === null ||
      value.theme === 'system' ||
      value.theme === 'light' ||
      value.theme === 'dark')
  );
}

/** Levels by feature id: each `none`, `view` or `manage`. */
function isFeatureLevels(value: unknown): value is Record<string, FeatureLevel> {
  return isRecord(value) && Object.values(value).every((level) => isOneOf(FEATURE_LEVELS, level));
}

export function isUserFeature(value: unknown): value is UserFeature {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.name) &&
    isString(value.view) &&
    isString(value.manage) &&
    isRecord(value.defaults) &&
    isOneOf(FEATURE_LEVELS, value.defaults.viewOnly) &&
    isOneOf(FEATURE_LEVELS, value.defaults.liveOnly) &&
    isNullable(isString)(value.module)
  );
}

export function isUserSummary(value: unknown): value is UserSummary {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.name) &&
    isNullable(isString)(value.email) &&
    isOneOf(ACCESS_LEVELS, value.level) &&
    isPermissions(value.permissions) &&
    isCameraScope(value.viewScope) &&
    isCameraScope(value.editScope) &&
    isOneOf(USER_STATUSES, value.status) &&
    isNullableIso(value.lastActiveAt) &&
    isBoolean(value.isYou) &&
    (value.features === undefined || isFeatureLevels(value.features))
  );
}

export function isInvite(value: unknown): value is Invite {
  return (
    isRecord(value) && isString(value.link) && isIso(value.expiresAt) && isBoolean(value.emailed)
  );
}

export function isUserCreated(value: unknown): value is UserCreated {
  return isRecord(value) && isUserSummary(value.user) && isNullable(isInvite)(value.invite);
}

export function isInviteInspected(value: unknown): value is InviteInspected {
  return isRecord(value) && isString(value.userName) && isIso(value.expiresAt);
}

export function isEventList(value: unknown): value is EventListResponse {
  return (
    isListOf(isBoxEvent)(value) &&
    isRecord(value) &&
    (value.next === undefined || isString(value.next))
  );
}

export function isBoxEvent(value: unknown): value is BoxEventModel {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.source) &&
    isString(value.kind) &&
    isNullable(isString)(value.cameraId) &&
    isOneOf(EVENT_SEVERITIES, value.severity) &&
    isIso(value.start) &&
    isNullableIso(value.end) &&
    isString(value.message) &&
    (value.ended === undefined || isString(value.ended)) &&
    (value.reason === undefined || isString(value.reason)) &&
    (value.count === undefined || isNumber(value.count)) &&
    (value.lostSeconds === undefined || isNumber(value.lostSeconds)) &&
    (value.moduleId === undefined || isString(value.moduleId))
  );
}

export function isCameraHealth(value: unknown): value is CameraHealth {
  return (
    isRecord(value) &&
    isString(value.from) &&
    isString(value.to) &&
    isString(value.mode) &&
    Array.isArray(value.spans) &&
    value.spans.every(
      (span) => isRecord(span) && isString(span.from) && isString(span.to) && isString(span.state),
    ) &&
    isNullable(isNumber)(value.availabilityPercent) &&
    isNumber(value.drops) &&
    isNumber(value.minutesLost)
  );
}

export function isHealthProblem(value: unknown): value is HealthProblem {
  return (
    isRecord(value) &&
    isBoxEvent(value.event) &&
    isBoolean(value.dismissed) &&
    isNumber(value.count) &&
    isNumber(value.lostSeconds)
  );
}

export function isCameraCounted(value: unknown): value is CameraCounted {
  return (
    isRecord(value) &&
    isString(value.camera) &&
    Array.isArray(value.counted) &&
    value.counted.every(
      (item) =>
        isRecord(item) && isString(item.source) && (item.kind === undefined || isString(item.kind)),
    )
  );
}

export function isEventKind(value: unknown): value is EventKind {
  return (
    isRecord(value) &&
    isString(value.source) &&
    isString(value.kind) &&
    isOneOf(EVENT_CLASSES, value.class)
  );
}

export function isAuditEntry(value: unknown): value is AuditEntryModel {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isIso(value.at) &&
    isOneOf(['user', 'token', 'module', 'share', 'system'], value.actorKind) &&
    isNullable(isString)(value.actorName) &&
    isString(value.action) &&
    (value.outcome === 'done' || value.outcome === 'refused') &&
    isNullable(isString)(value.cameraId) &&
    isString(value.description) &&
    isNumber(value.count)
  );
}

function isNotificationRule(value: unknown): value is NotificationRule {
  return (
    isRecord(value) &&
    (isOneOf(NOTIFICATION_TRIGGERS, value.trigger) ||
      (isString(value.trigger) && isAlertRuleTrigger(value.trigger))) &&
    isOneOf(NOTIFICATION_GROUPS, value.group) &&
    (value.name === undefined || isNullable(isString)(value.name)) &&
    isBoolean(value.push) &&
    isBoolean(value.email) &&
    isBoolean(value.pushAvailable) &&
    isBoolean(value.emailAvailable) &&
    isNullable(isString)(value.unavailableReason) &&
    isBoolean(value.recordedOff) &&
    isBoolean(value.alertOff) &&
    isNumber(value.cameras) &&
    isNumber(value.recordedOffCameras) &&
    isNumber(value.alertOffCameras)
  );
}

export function isNotificationRules(value: unknown): value is NotificationRules {
  return (
    isRecord(value) &&
    Array.isArray(value.rules) &&
    value.rules.every(isNotificationRule) &&
    isCameraScope(value.cameras)
  );
}

export function isNotificationTestResult(value: unknown): value is NotificationTestResult {
  return (
    isRecord(value) &&
    isNumber(value.sent) &&
    isNumber(value.failed) &&
    isNullable(isString)(value.problem)
  );
}

export function isPushKey(value: unknown): value is { publicKey: string; contactSet: boolean } {
  return (
    isRecord(value) &&
    isString(value.publicKey) &&
    value.publicKey !== '' &&
    typeof value.contactSet === 'boolean'
  );
}

export function isPushDevice(value: unknown): value is PushDevice {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.label) &&
    isIso(value.createdAt) &&
    isNullableIso(value.lastDeliveredAt) &&
    isBoolean(value.failing)
  );
}

export const isPushDeviceTest = (value: unknown): value is PushDeviceTest =>
  isRecord(value) &&
  isBoolean(value.sent) &&
  isNullable(isString)(value.problem) &&
  isNullable(isPushDevice)(value.device);

const isChannelList = (value: unknown): value is string[] => isStringArray(value);

export function isDeliverySettings(value: unknown): value is DeliverySettings {
  return (
    isRecord(value) &&
    isRecord(value.channels) &&
    isChannelList(value.channels.normal) &&
    isChannelList(value.channels.important) &&
    isChannelList(value.channels.critical) &&
    (value.quietHours === null || isStringArray(value.quietHours)) &&
    (value.timeZone === null || isString(value.timeZone)) &&
    isString(value.boxTimeZone) &&
    isNullableIso(value.pausedUntil) &&
    isStringArray(value.available) &&
    (value.unreachable === undefined ||
      (Array.isArray(value.unreachable) &&
        value.unreachable.every(
          (one) => isRecord(one) && isString(one.channel) && isString(one.reason),
        )))
  );
}

export function isPreferences(value: unknown): value is Preferences {
  return (
    isRecord(value) &&
    (value.theme === null ||
      value.theme === 'system' ||
      value.theme === 'light' ||
      value.theme === 'dark') &&
    (value.language === null || isString(value.language))
  );
}

export function isMyEmail(value: unknown): value is { email: string | null } {
  return isRecord(value) && (value.email === null || isString(value.email));
}

export function isUserDelivery(value: unknown): value is UserDelivery {
  return (
    isRecord(value) &&
    isDeliverySettings(value.delivery) &&
    Array.isArray(value.devices) &&
    value.devices.every(isPushDevice) &&
    (value.email === null || isString(value.email))
  );
}

/** A `password` member, whatever it holds, is a server mistake: the answer must fail loudly. */
export function isMailServer(value: unknown): value is MailServer {
  return (
    isRecord(value) &&
    !('password' in value) &&
    isBoolean(value.configured) &&
    isString(value.host) &&
    isNumber(value.port) &&
    isOneOf(MAIL_SECURITIES, value.security) &&
    isString(value.userName) &&
    isBoolean(value.passwordSet) &&
    isString(value.fromAddress)
  );
}

const isCaseStatus = (value: unknown): value is 'open' | 'closed' =>
  value === 'open' || value === 'closed';

export function isCaseSummary(value: unknown): value is CaseSummary {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.title) &&
    isCaseStatus(value.status) &&
    isNumber(value.clipCount) &&
    isStringArray(value.cameraIds) &&
    isString(value.ownerName) &&
    isIso(value.updatedAt) &&
    (value.canDelete === undefined || isBoolean(value.canDelete))
  );
}

export function isCaseClip(value: unknown): value is CaseClip {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.cameraId) &&
    isString(value.cameraName) &&
    isOneOf(STREAM_ROLES, value.stream) &&
    isIso(value.start) &&
    isIso(value.end) &&
    isString(value.note) &&
    isString(value.addedBy) &&
    isIso(value.addedAt) &&
    (value.eventId === undefined || value.eventId === null || isString(value.eventId))
  );
}

function isShareLink(value: unknown): value is ShareLinkModel {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isIso(value.createdAt) &&
    isIso(value.expiresAt) &&
    isNumber(value.maxViewers) &&
    isNumber(value.viewers) &&
    (value.state === 'active' || value.state === 'expired' || value.state === 'revoked')
  );
}

export function isCase(value: unknown): value is Case {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.title) &&
    isString(value.summary) &&
    isCaseStatus(value.status) &&
    isString(value.ownerName) &&
    isIso(value.createdAt) &&
    isIso(value.updatedAt) &&
    Array.isArray(value.clips) &&
    value.clips.every(isCaseClip) &&
    Array.isArray(value.shares) &&
    value.shares.every(isShareLink) &&
    isBoolean(value.canShare) &&
    (value.canEdit === undefined || isBoolean(value.canEdit)) &&
    (value.canDelete === undefined || isBoolean(value.canDelete))
  );
}

export function isShareCreated(value: unknown): value is ShareCreated {
  return isRecord(value) && isShareLink(value.share) && isString(value.link);
}

function isSharedClip(value: unknown): value is SharedClip {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.cameraName) &&
    isOneOf(STREAM_ROLES, value.stream) &&
    isIso(value.start) &&
    isIso(value.end) &&
    isString(value.note)
  );
}

export function isSharedCase(value: unknown): value is SharedCase {
  return (
    isRecord(value) &&
    isString(value.title) &&
    isString(value.summary) &&
    isIso(value.expiresAt) &&
    Array.isArray(value.clips) &&
    value.clips.every(isSharedClip)
  );
}

/**
 * A path on this origin: no scheme, not protocol-relative, and no backslash (a slash followed by
 * a backslash acts as protocol-relative in a browser), whitespace or control character.
 */
export function isSameOriginPath(value: string): boolean {
  return (
    value !== '' &&
    !/^[a-z][a-z0-9+.-]*:/i.test(value) &&
    !/[\\\s]/.test(value) &&
    !Array.from({ length: value.length }, (_, index) => value.charCodeAt(index)).some(
      (code) => code <= 0x1f || code === 0x7f,
    ) &&
    !value.startsWith('//')
  );
}

export function isSharedDownload(value: unknown): value is SharedDownload {
  return isRecord(value) && isString(value.url) && isSameOriginPath(value.url);
}

function isNetworkInterface(value: unknown): value is NetworkInterfaceFacts {
  return (
    isRecord(value) &&
    isString(value.name) &&
    isBoolean(value.up) &&
    isNullable(isString)(value.mac) &&
    isStringArray(value.addresses)
  );
}

export function isNetworkFacts(value: unknown): value is NetworkFacts {
  return (
    isRecord(value) &&
    isString(value.hostname) &&
    isBoolean(value.inContainer) &&
    Array.isArray(value.interfaces) &&
    value.interfaces.every(isNetworkInterface) &&
    isStringArray(value.gateways) &&
    isStringArray(value.dnsServers) &&
    isNullable(isNumber)(value.httpsPort) &&
    isNullable(isNumber)(value.httpPort) &&
    isBoolean(value.plainHttp) &&
    isBoolean(value.proxyMode) &&
    isString(value.basePath) &&
    isStringArray(value.trustedProxies) &&
    isStringArray(value.hostnames) &&
    isStringArray(value.certificateAddresses) &&
    isNullable(isString)(value.publicUrl) &&
    (value.certificate === 'local' ||
      value.certificate === 'own' ||
      value.certificate === 'proxy') &&
    isNullable(isCameraCertificate)(value.localCa)
  );
}

export function isNetworkChecks(value: unknown): value is NetworkChecks {
  return (
    isRecord(value) &&
    Array.isArray(value.checks) &&
    value.checks.every(
      (check) =>
        isRecord(check) && isString(check.target) && isBoolean(check.ok) && isString(check.detail),
    )
  );
}

function isUpdateOffer(value: unknown): value is UpdateOffer {
  return (
    isRecord(value) &&
    isString(value.version) &&
    isString(value.notes) &&
    isBoolean(value.breaking) &&
    isBoolean(value.oneClick) &&
    (value.manualReason === null ||
      value.manualReason === 'breaking' ||
      value.manualReason === 'compose' ||
      value.manualReason === 'min-upgrade-from' ||
      value.manualReason === 'updater-absent') &&
    isNullable(isString)(value.published)
  );
}

function isUpdateResult(value: unknown): value is UpdateResult {
  return (
    isRecord(value) &&
    (value.state === 'updated' ||
      value.state === 'rolled-back' ||
      value.state === 'interrupted' ||
      value.state === 'failed' ||
      value.state === 'refused') &&
    isNullable(isString)(value.from) &&
    isNullable(isString)(value.to) &&
    isNullable(isString)(value.error) &&
    isNullable(isString)(value.at) &&
    isBoolean(value.automatic)
  );
}

export function isUpdates(value: unknown): value is Updates {
  return (
    isRecord(value) &&
    isString(value.running) &&
    isNullable(isString)(value.note) &&
    (value.channel === 'stable' || value.channel === 'staging') &&
    isBoolean(value.check) &&
    isNullable(isString)(value.lastCheck) &&
    (value.lastCheckResult === null ||
      value.lastCheckResult === 'ok' ||
      value.lastCheckResult === 'no-info' ||
      value.lastCheckResult === 'failed') &&
    isNullable(isUpdateOffer)(value.available) &&
    (value.updater === 'absent' ||
      value.updater === 'idle' ||
      value.updater === 'busy' ||
      value.updater === 'failed') &&
    isNullable(isString)(value.updaterStep) &&
    isNullable(isUpdateResult)(value.lastResult) &&
    isNullable(isString)(value.manualSteps) &&
    isNullable(isUpdateResult)(value.lastAutomatic) &&
    (value.auto === 'off' || value.auto === 'notify' || value.auto === 'install')
  );
}

export function isBoxTime(value: unknown): value is BoxTime {
  return (
    isRecord(value) &&
    isString(value.zone) &&
    (value.clockFormat === '24h' || value.clockFormat === '12h') &&
    (value.dateFormat === 'dmy' || value.dateFormat === 'mdy' || value.dateFormat === 'ymd') &&
    isIso(value.now) &&
    isRecord(value.ntp) &&
    isString(value.ntp.server) &&
    (value.ntp.state === 'ok' ||
      value.ntp.state === 'no-answer' ||
      value.ntp.state === 'unchecked') &&
    isNullable(isNumber)(value.ntp.offsetMs) &&
    isNullableIso(value.ntp.answeredAt)
  );
}

export function isCameraClock(value: unknown): value is CameraClock {
  return (
    isRecord(value) &&
    isString(value.cameraId) &&
    (value.mode === 'box' || value.mode === 'ntp' || value.mode === 'off') &&
    isOneOf(CLOCK_STATES, value.state) &&
    isNullable(isNumber)(value.offsetMs) &&
    isNullableIso(value.measuredAt) &&
    (value.zoneTakenAs === null ||
      value.zoneTakenAs === 'posix-rule' ||
      value.zoneTakenAs === 'fixed-offset') &&
    isNullableIso(value.lastSetAt) &&
    isNullable(isString)(value.problem)
  );
}

export function isCameraEventPath(value: unknown): value is CameraEventPath {
  return (
    isRecord(value) &&
    (value.path === 'pullpoint' ||
      value.path === 'basic' ||
      value.path === 'none' ||
      value.path === null) &&
    (value.state === 'checking' ||
      value.state === 'blocked' ||
      value.state === 'receiving' ||
      value.state === 'subscribing' ||
      value.state === 'failing' ||
      value.state === 'none') &&
    isNullableIso(value.lastEventAt) &&
    isNullable(isString)(value.reason) &&
    (value.profiles === undefined ||
      value.profiles === null ||
      (Array.isArray(value.profiles) && value.profiles.every(isString)))
  );
}

/* Live views. */

const isWholeNumber = (value: unknown): value is number =>
  isNumber(value) && Number.isInteger(value);

/** The slots of a preset, from its name: `CxR` is C × R, `1+N` is N + 1. The layout keeps its own copy. */
function slotsOfPreset(preset: LiveViewPreset): number {
  if (preset.includes('+')) return Number(preset.split('+')[1]) + 1;
  const [columns = 0, rows = 0] = preset.split('x').map(Number);
  return columns * rows;
}

function isLiveViewLayout(value: unknown): value is LiveViewLayout {
  if (!isRecord(value)) return false;
  if (value.kind === 'auto') return true;
  return (
    value.kind === 'fixed' &&
    isOneOf(LIVE_VIEW_PRESETS, value.preset) &&
    isWholeNumber(value.pages) &&
    value.pages >= 1 &&
    value.pages <= LIVE_VIEW_MAX_PAGES
  );
}

function isLiveViewCycle(value: unknown): value is LiveViewCycle {
  return (
    isRecord(value) &&
    typeof value.on === 'boolean' &&
    isWholeNumber(value.seconds) &&
    value.seconds >= LIVE_VIEW_CYCLE_MIN_S &&
    value.seconds <= LIVE_VIEW_CYCLE_MAX_S
  );
}

export function isLiveView(value: unknown): value is LiveView {
  if (!(
    isRecord(value) &&
    isString(value.id) &&
    isString(value.name) &&
    typeof value.shared === 'boolean' &&
    typeof value.mine === 'boolean' &&
    isNullable(isString)(value.ownerName) &&
    typeof value.mayEdit === 'boolean' &&
    isLiveViewLayout(value.layout) &&
    Array.isArray(value.slots) &&
    value.slots.every(isNullable(isString)) &&
    isLiveViewCycle(value.cycle) &&
    isWholeNumber(value.revision) &&
    isIso(value.updatedAt)
  ))
    return false;
  const layout = value.layout;
  const slots: unknown[] = value.slots;
  // A fixed grid holds exactly pages × the preset's slots; an automatic one has no empty slot.
  if (layout.kind === 'fixed') return slots.length === layout.pages * slotsOfPreset(layout.preset);
  return slots.every((slot) => slot !== null);
}

export function isLiveViewsResponse(value: unknown): value is LiveViewsResponse {
  return (
    isRecord(value) &&
    Array.isArray(value.views) &&
    value.views.every(isLiveView) &&
    Array.isArray(value.order) &&
    value.order.every(isString)
  );
}

export function isLiveOrder(value: unknown): value is { order: string[] } {
  return isRecord(value) && Array.isArray(value.order) && value.order.every(isString);
}
// ---------- Search, footage days and the still ----------

function isEventDetails(value: unknown): value is EventDetails {
  return (
    isRecord(value) &&
    isNullable(isString)(value.rule) &&
    isNullable(isString)(value.objectClass) &&
    isNullable(isNumber)(value.confidence) &&
    (value.timeSource === null || isOneOf(EVENT_TIME_SOURCES, value.timeSource)) &&
    (value.objectId === undefined || isNullable(isString)(value.objectId)) &&
    (value.foundLater === undefined || typeof value.foundLater === 'boolean') &&
    (value.ptzAway === undefined || typeof value.ptzAway === 'boolean')
  );
}

export function isEventHit(value: unknown): value is EventHit {
  return (
    isRecord(value) &&
    isBoxEvent(value.event) &&
    isEventDetails(value.details) &&
    isOneOf(FOOTAGE_STATES, value.footage) &&
    (value.preRollMs === undefined || isNumber(value.preRollMs)) &&
    (value.postRollMs === undefined || isNumber(value.postRollMs))
  );
}

export function isEventSearchResponse(value: unknown): value is EventSearchResponse {
  return (
    isListOf(isEventHit)(value) &&
    isRecord(value) &&
    (value.next === undefined || isString(value.next)) &&
    (value.total === undefined ||
      (isRecord(value.total) && isNumber(value.total.count) && isBoolean(value.total.more)))
  );
}

function isFootageDayStream(value: unknown): value is FootageDayStream {
  return (
    isRecord(value) &&
    isOneOf(STREAM_ROLES, value.role) &&
    isNumber(value.recordedMs) &&
    isNumber(value.holes) &&
    isNumber(value.droppedMs) &&
    isNullableIso(value.first) &&
    isNullableIso(value.last)
  );
}

function isFootageDay(value: unknown): value is FootageDay {
  if (
    !isRecord(value) ||
    !isString(value.date) ||
    !isIso(value.start) ||
    !isIso(value.end) ||
    !Array.isArray(value.streams) ||
    !value.streams.every(isFootageDayStream)
  ) {
    return false;
  }
  // One entry for each stream role.
  const roles = value.streams.map((stream: FootageDayStream) => stream.role);
  return roles.length === STREAM_ROLES.length && STREAM_ROLES.every((role) => roles.includes(role));
}

export function isFootageDays(value: unknown): value is FootageDays {
  return (
    isRecord(value) &&
    isString(value.zone) &&
    Array.isArray(value.days) &&
    value.days.every(isFootageDay)
  );
}

// ---------- Zones, the review feed and intelligence ----------

const isUnit = (value: unknown): value is number => isNumber(value) && value >= 0 && value <= 1;

function isZonePoint(value: unknown): value is ZonePoint {
  return isRecord(value) && isUnit(value.x) && isUnit(value.y);
}

export function isZone(value: unknown): value is Zone {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.name) &&
    isOneOf(ZONE_KINDS, value.kind) &&
    Array.isArray(value.points) &&
    value.points.every(isZonePoint) &&
    Array.isArray(value.labels) &&
    value.labels.every((label) => isOneOf(DETECTOR_LABELS, label)) &&
    isNullable(isNumber)(value.minBoxHeight) &&
    isString(value.color) &&
    (value.usedBy === undefined ||
      (Array.isArray(value.usedBy) &&
        value.usedBy.every((user) => isRecord(user) && isString(user.id) && isString(user.name))))
  );
}

export const isPrivacyMasksAnswer = (value: unknown): value is PrivacyMasksAnswer =>
  isRecord(value) &&
  Array.isArray(value.masks) &&
  value.masks.every((mask) => Array.isArray(mask) && mask.every(isZonePoint));

export const isZoneList = (value: unknown): value is Zone[] =>
  Array.isArray(value) && value.every(isZone);

const isRulePick = (value: unknown): boolean =>
  isRecord(value) && isStringArray(value.include) && isStringArray(value.leaveOut);

const isZonePick = (value: unknown): boolean =>
  isRecord(value) && isNullable(isString)(value.name) && isNullable(isString)(value.id);

const isZonePicks = (value: unknown): boolean =>
  isRecord(value) &&
  Array.isArray(value.include) &&
  value.include.every(isZonePick) &&
  Array.isArray(value.leaveOut) &&
  value.leaveOut.every(isZonePick);

function isRuleConditions(value: unknown): value is RuleConditions {
  return (
    isRecord(value) &&
    isRulePick(value.cameras) &&
    isZonePicks(value.zones) &&
    isRulePick(value.labels) &&
    isRulePick(value.sources) &&
    isRulePick(value.kinds)
  );
}

export function isAlertRule(value: unknown): value is AlertRule {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.name) &&
    isBoolean(value.enabled) &&
    isNullable(isString)(value.builtin) &&
    isRuleConditions(value.conditions) &&
    isRecord(value.trigger) &&
    isOneOf(RULE_TRIGGERS, value.trigger.kind) &&
    isNullable(isNumber)(value.trigger.staysSeconds) &&
    isNullable(isStringArray)(value.schedule) &&
    isNullable(isNumber)(value.minScore) &&
    isOneOf(RULE_URGENCIES, value.urgency) &&
    isBoolean(value.push) &&
    isNullable(isNumber)(value.cooldownSeconds) &&
    isBoolean(value.ptzAwayWholeFrame) &&
    isNumber(value.position) &&
    isString(value.summary) &&
    isNumber(value.hiddenCameras) &&
    isNullable(isIso)(value.mutedUntil)
  );
}

export const isAlertRuleList = (value: unknown): value is AlertRule[] =>
  Array.isArray(value) && value.every(isAlertRule);

const isRulePreviewRow = (value: unknown): boolean =>
  isRecord(value) &&
  isString(value.cameraId) &&
  isIso(value.at) &&
  isString(value.trigger) &&
  isString(value.label) &&
  isStringArray(value.zones) &&
  isNullable(isString)(value.objectId) &&
  isString(value.eventId);

export const isRulePreview = (value: unknown): value is RulePreview =>
  isRecord(value) &&
  isNumber(value.count) &&
  isBoolean(value.estimated) &&
  isBoolean(value.staysApproximate) &&
  Array.isArray(value.rows) &&
  value.rows.every(isRulePreviewRow);

export const isRuleSummary = (value: unknown): value is RuleSummary =>
  isRecord(value) && isNumber(value.matchesToday) && isNullable(isIso)(value.lastMatch);

export const isRuleMute = (value: unknown): value is { mutedUntil: string } =>
  isRecord(value) && isIso(value.mutedUntil);

const INTELLIGENCE_DEVICES = ['cuda', 'openvino-gpu', 'openvino-cpu', 'cpu', 'fake'] as const;
const WAKE_VALUES = ['always', 'motion', 'camera_events', 'sound'] as const;

export function isModelLinkProgress(value: unknown): value is ModelLinkProgress {
  return (
    isRecord(value) &&
    isOneOf(MODEL_LINK_STATES, value.state) &&
    isNumber(value.done) &&
    isNullable(isNumber)(value.total) &&
    isNullable(isString)(value.reason)
  );
}

export function isModelCard(value: unknown): value is ModelCard {
  return (
    isRecord(value) &&
    isString(value.name) &&
    isString(value.version) &&
    isString(value.task) &&
    isNullable(isString)(value.module) &&
    isString(value.family) &&
    isNumber(value.size) &&
    isString(value.licence) &&
    isNullable(isString)(value.licenceUrl) &&
    isString(value.trainingData) &&
    isOneOf(MODEL_STATES, value.state) &&
    isBoolean(value.custom) &&
    isBoolean(value.downloadable) &&
    isBoolean(value.offered) &&
    isBoolean(value.inUse) &&
    isNullable(isNumber)(value.done) &&
    isNullable(isNumber)(value.inferenceMs) &&
    isBoolean(value.notTakenByAiHost) &&
    isBoolean(value.notLoadedByAiHost) &&
    isBoolean(value.refusedByAiHost) &&
    (value.usage === 'in_use' ||
      value.usage === 'fallback' ||
      value.usage === 'when_needed' ||
      value.usage === 'not_used') &&
    (value.choice === null ||
      (isRecord(value.choice) &&
        isString(value.choice.setting) &&
        isString(value.choice.value) &&
        isString(value.choice.label)))
  );
}

export function isModelLibrary(value: unknown): value is ModelLibrary {
  return (
    isRecord(value) &&
    Array.isArray(value.models) &&
    value.models.every(isModelCard) &&
    Array.isArray(value.customFamilies) &&
    value.customFamilies.every(isString)
  );
}

export function isModelTest(value: unknown): value is ModelTest {
  return (
    isRecord(value) &&
    isNumber(value.inferenceMs) &&
    isString(value.device) &&
    Array.isArray(value.detections) &&
    value.detections.every(
      (found: unknown) =>
        isRecord(found) &&
        isString(found.label) &&
        isNullable(isString)(found.subLabel) &&
        isNumber(found.score) &&
        isNumber(found.x) &&
        isNumber(found.y) &&
        isNumber(found.width) &&
        isNumber(found.height),
    )
  );
}

export function isIntelligenceStatus(value: unknown): value is IntelligenceStatus {
  return (
    isRecord(value) &&
    isBoolean(value.running) &&
    isString(value.siteId) &&
    (value.device === null || isOneOf(INTELLIGENCE_DEVICES, value.device)) &&
    isNullable(isString)(value.model) &&
    isNullable(isString)(value.modelVersion) &&
    isBoolean(value.modelLoaded) &&
    Array.isArray(value.models) &&
    value.models.every(
      (entry: unknown) =>
        isRecord(entry) &&
        isString(entry.name) &&
        isString(entry.version) &&
        isString(entry.family) &&
        isString(entry.licence) &&
        isString(entry.trainingData) &&
        isNullable(isString)(entry.refused),
    ) &&
    isNullable(isNumber)(value.gpuBusy) &&
    isNullable(isNumber)(value.gpuMemoryBytes) &&
    isNullable(isNumber)(value.capacityEstimate) &&
    isRecord(value.wrongDetections) &&
    isNumber(value.wrongDetections.count) &&
    isNumber(value.wrongDetections.bytes) &&
    Array.isArray(value.cameras) &&
    value.cameras.every(
      (entry: unknown) =>
        isRecord(entry) &&
        isString(entry.camera) &&
        isBoolean(entry.enabled) &&
        Array.isArray(entry.wake) &&
        entry.wake.every((value: unknown) => isOneOf(WAKE_VALUES, value)) &&
        isNullable(isNumber)(entry.decodeMsPerFrame) &&
        isNullable(isNumber)(entry.inferenceMs) &&
        isNullable(isNumber)(entry.decodedFps) &&
        isNullable(isNumber)(entry.rateInForce) &&
        isNullable(isNumber)(entry.shedFramesHour) &&
        isNullable(isString)(entry.feed) &&
        isBoolean(entry.ptzAway) &&
        isNullable(isString)(entry.note) &&
        isBoolean(entry.lowerSubFpsAdvised),
    )
  );
}

const VERDICT_STATES = ['ok', 'warning', 'problem'] as const;

const isVerdict = (value: unknown) =>
  isRecord(value) &&
  isOneOf(VERDICT_STATES, value.state) &&
  isString(value.sentence) &&
  isNullable(isString)(value.evidence) &&
  Array.isArray(value.cameraIds) &&
  value.cameraIds.every(isString);

const isStreamFigures = (value: unknown) =>
  isRecord(value) &&
  isString(value.role) &&
  isNullable(isNumber)(value.inBitsPerSecond) &&
  isNullable(isNumber)(value.receivedFps) &&
  isNullable(isNumber)(value.writtenFps) &&
  isNullable(isNumber)(value.lostPercent);

const isCameraFigures = (value: unknown) =>
  isRecord(value) &&
  isString(value.id) &&
  isString(value.name) &&
  isNullable(isNumber)(value.inBitsPerSecond) &&
  isNullable(isNumber)(value.receivedFps) &&
  isNullable(isNumber)(value.writtenFps) &&
  isNullable(isNumber)(value.lostPercent) &&
  isNullable(isString)(value.lostCause) &&
  isNullable(isNumber)(value.decodedFps) &&
  isNullable(isNumber)(value.analysedFps) &&
  isNullable(isNumber)(value.detectMs) &&
  isNullable(isNumber)(value.decodeMs) &&
  isNullable(isString)(value.decodePath) &&
  isNullable(isNumber)(value.skippedPercent) &&
  isBoolean(value.detecting) &&
  Array.isArray(value.streams) &&
  value.streams.every(isStreamFigures) &&
  isNullable(isNumber)(value.shadowEarlyTotal) &&
  isNullable(isNumber)(value.shadowRescuedTotal) &&
  isNullable(isNumber)(value.shadowEarlyPerMinute) &&
  isNullable(isNumber)(value.shadowRescuedPerMinute);

const isSystemHardware = (value: unknown) =>
  isRecord(value) &&
  isNullable(isString)(value.processor) &&
  isNullable(isNumber)(value.cores) &&
  isNullable(isNumber)(value.cpuLimit) &&
  isNullable(isNumber)(value.memoryBytes) &&
  isNullable(isNumber)(value.swapBytes) &&
  isNullable(isNumber)(value.diskBytes) &&
  isNullable(isNumber)(value.daysKept) &&
  isNullable(isNumber)(value.linkBitsPerSecond) &&
  isNullable(isNumber)(value.upSinceUnixMs) &&
  isNullable(isString)(value.detectionDevice) &&
  isNullable(isBoolean)(value.gpuForDetectionUnused) &&
  isNullable(isString)(value.gpuName) &&
  isNullable(isNumber)(value.gpuBusy) &&
  isNullable(isNumber)(value.gpuMemoryBytes) &&
  isCodecList(value.codecs);

const isCodecList = (value: unknown) =>
  Array.isArray(value) &&
  value.every(
    (codec: unknown) =>
      isRecord(codec) &&
      isString(codec.codec) &&
      isBoolean(codec.records) &&
      isNullable(isString)(codec.boxDecodes),
  );

/** `GET system/codecs`: the Codecs table alone. */
export const isSystemCodecs = (value: unknown): value is { codecs: CodecFigures[] } =>
  isRecord(value) && isCodecList(value.codecs);

const isMetricsSeries = (value: unknown) =>
  isRecord(value) &&
  isString(value.key) &&
  isNumber(value.startUnixMs) &&
  isNumber(value.stepMs) &&
  Array.isArray(value.values) &&
  value.values.every(isNullable(isNumber));

const isAiLoadCamera = (value: unknown) =>
  isRecord(value) &&
  isString(value.id) &&
  isString(value.name) &&
  isNullable(isNumber)(value.analysedPerSecond) &&
  isNullable(isNumber)(value.skippedBusyPerMinute) &&
  isNullable(isNumber)(value.skippedRatePerMinute) &&
  isNullable(isNumber)(value.frameGapMsP50) &&
  isNullable(isNumber)(value.frameGapMsP95) &&
  isNullable(isNumber)(value.frameGapMsMax) &&
  isNullable(isNumber)(value.lookbackFramesPerWake) &&
  isNullable(isNumber)(value.shadowEarlyPerMinute) &&
  isNullable(isNumber)(value.shadowEarlyMs) &&
  isNullable(isNumber)(value.shadowRescuedPerMinute) &&
  isNullable(isNumber)(value.shadowEarlyTotal) &&
  isNullable(isNumber)(value.shadowRescuedTotal);

const isAiLoadFigure = (value: unknown) =>
  isRecord(value) &&
  isString(value.id) &&
  isString(value.label) &&
  isString(value.unit) &&
  isString(value.kind) &&
  isNullable(isNumber)(value.value);

const AI_LOAD_STATES: readonly unknown[] = ['active', 'loaded', 'idle', 'failed', 'stuck'];

const isAiLoadSource = (value: unknown) =>
  isRecord(value) &&
  isString(value.id) &&
  isString(value.kind) &&
  isString(value.name) &&
  (value.state === null || AI_LOAD_STATES.includes(value.state)) &&
  isNullable(isNumber)(value.stuckSinceUnixMs) &&
  isNullable(isNumber)(value.cpuSecondsPerMinute) &&
  isNullable(isNumber)(value.acceleratorSecondsPerMinute) &&
  isNullable(isNumber)(value.memoryBytes) &&
  isNullable(isNumber)(value.ratePerSecond) &&
  isString(value.rateUnit) &&
  isNullable(isNumber)(value.skippedPerMinute) &&
  isNullable(isNumber)(value.skippedBusyPerMinute) &&
  isNullable(isNumber)(value.skippedRatePerMinute) &&
  isNullable(isNumber)(value.errorsPerMinute) &&
  isNullable(isNumber)(value.queue) &&
  isNullable(isNumber)(value.jobMsP50) &&
  isNullable(isNumber)(value.jobMsP95) &&
  isNullable(isNumber)(value.restarts) &&
  isBoolean(value.overUsual) &&
  isNumber(value.sparkStartUnixMs) &&
  isNumber(value.sparkStepMs) &&
  Array.isArray(value.spark) &&
  value.spark.every(isNullable(isNumber)) &&
  Array.isArray(value.figures) &&
  value.figures.every(isAiLoadFigure) &&
  Array.isArray(value.cameras) &&
  value.cameras.every(isAiLoadCamera) &&
  (value.backgroundSecondsPerMinute === undefined ||
    isNullable(isNumber)(value.backgroundSecondsPerMinute));

/** `GET system/ai-load`. */
export const isAiLoad = (value: unknown): value is AiLoad =>
  isRecord(value) &&
  isNumber(value.nowUnixMs) &&
  Array.isArray(value.sources) &&
  value.sources.every(isAiLoadSource);

/** `GET system/ai-load/series`. */
export const isAiLoadSeries = (value: unknown): value is { series: MetricsSeries[] } =>
  isRecord(value) && Array.isArray(value.series) && value.series.every(isMetricsSeries);

export function isSystemMetrics(value: unknown): value is SystemMetrics {
  return (
    isRecord(value) &&
    isNumber(value.nowUnixMs) &&
    isVerdict(value.recording) &&
    isVerdict(value.detection) &&
    isSystemHardware(value.hardware) &&
    Array.isArray(value.cameras) &&
    value.cameras.every(isCameraFigures) &&
    Array.isArray(value.series) &&
    value.series.every(isMetricsSeries) &&
    typeof value.version === 'string'
  );
}

const isOptionalRulePick = (value: unknown): boolean => value === undefined || isRulePick(value);

/** A filter as a view keeps it: every list may be left out. */
function isFeedFilter(value: unknown): value is FeedFilter {
  return (
    isRecord(value) &&
    isOptionalRulePick(value.cameras) &&
    (value.zones === undefined || isZonePicks(value.zones)) &&
    isOptionalRulePick(value.labels) &&
    isOptionalRulePick(value.sources) &&
    isOptionalRulePick(value.kinds) &&
    isOptionalRulePick(value.rules) &&
    (value.urgency === undefined ||
      value.urgency === null ||
      isOneOf(RULE_URGENCIES, value.urgency))
  );
}

const FEED_ROW_SHOWS = ['alert', 'detection', 'event'] as const;

function isFeedRow(value: unknown): value is FeedRow {
  return (
    isRecord(value) &&
    (value.foundLater === undefined || typeof value.foundLater === 'boolean') &&
    (value.ptzAway === undefined || typeof value.ptzAway === 'boolean') &&
    isString(value.id) &&
    isOneOf(FEED_ROW_SHOWS, value.show) &&
    isNullable(isString)(value.cameraId) &&
    isIso(value.start) &&
    isNullableIso(value.end) &&
    isNullable(isString)(value.eventId) &&
    isNullable(isString)(value.objectId) &&
    isNullable(isString)(value.reviewItemId) &&
    isString(value.source) &&
    isNullable(isString)(value.kind) &&
    isNullable(isString)(value.label) &&
    isNullable(isNumber)(value.score) &&
    isStringArray(value.zones) &&
    isOptionalString(value.ruleId) &&
    isOptionalString(value.ruleName) &&
    (value.urgency === undefined || isOneOf(RULE_URGENCIES, value.urgency)) &&
    isOptionalString(value.trigger) &&
    (value.pushed === undefined || isBoolean(value.pushed)) &&
    (value.reviewed === undefined || isBoolean(value.reviewed)) &&
    isOptionalString(value.bestFrame) &&
    (value.preRollMs === undefined || isNumber(value.preRollMs)) &&
    (value.postRollMs === undefined || isNumber(value.postRollMs))
  );
}

const isFeedGroup = (value: unknown): value is FeedGroup =>
  isRecord(value) &&
  isString(value.ruleId) &&
  isString(value.name) &&
  isNumber(value.count) &&
  isNumber(value.unreviewed);

export const isFeedPage = (value: unknown): value is FeedPage =>
  isRecord(value) &&
  Array.isArray(value.items) &&
  value.items.every(isFeedRow) &&
  isOptionalString(value.next) &&
  (value.groups === undefined ||
    (Array.isArray(value.groups) && value.groups.every(isFeedGroup))) &&
  (value.groupsCapped === undefined || isBoolean(value.groupsCapped));

export const isUnreviewedCount = (value: unknown): value is UnreviewedCount =>
  isRecord(value) && isNumber(value.count) && isBoolean(value.more);

export const isFeedMarked = (value: unknown): value is { marked: number } =>
  isRecord(value) && isNumber(value.marked);

export const isFalseAlarmResult = (value: unknown): value is FalseAlarmResult =>
  isRecord(value) && isBoolean(value.reviewed) && isBoolean(value.recorded);

const isWhyZone = (value: unknown): boolean =>
  isRecord(value) && isString(value.id) && isNullable(isString)(value.name);

export function isAlertWhy(value: unknown): value is AlertWhy {
  if (!isRecord(value) || !isRecord(value.matched) || !isRecord(value.push)) return false;
  const { matched, push } = value;
  return (
    isString(value.alertId) &&
    isString(value.ruleId) &&
    isString(value.ruleName) &&
    isBoolean(value.ruleExists) &&
    isOptionalString(value.conditions) &&
    isOneOf(RULE_URGENCIES, value.urgency) &&
    Array.isArray(matched.zones) &&
    matched.zones.every(isWhyZone) &&
    isNullable(isString)(matched.label) &&
    isNullable(isNumber)(matched.score) &&
    isString(matched.trigger) &&
    isBoolean(matched.scheduled) &&
    isOneOf(WHY_PUSH_STATES, push.state) &&
    Array.isArray(push.reasons) &&
    push.reasons.every((reason) => isOneOf(WHY_PUSH_REASONS, reason))
  );
}

export const isFeedView = (value: unknown): value is FeedView =>
  isRecord(value) &&
  isString(value.id) &&
  isString(value.name) &&
  isFeedFilter(value.filter) &&
  isNumber(value.position);

export const isFeedViewList = (value: unknown): value is FeedView[] =>
  Array.isArray(value) && value.every(isFeedView);
// ---------- Modules, the tier-2 queue, licence plates and re-index ----------

const isTexts = (value: unknown): value is string[] =>
  Array.isArray(value) && value.every(isString);

const isModuleModelDownload = (value: unknown): value is ModuleModelDownload =>
  isRecord(value) &&
  isNumber(value.size) &&
  isNumber(value.done) &&
  isNumber(value.models) &&
  typeof value.running === 'boolean' &&
  isNullable(isString)(value.failed);

function isModuleInfo(value: unknown): value is ModuleInfo {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.version) &&
    isString(value.name) &&
    typeof value.on === 'boolean' &&
    isTexts(value.onCameras) &&
    typeof value.licensed === 'boolean' &&
    isOneOf(MODULE_STATES, value.state) &&
    isNullable(isString)(value.worker) &&
    isRecord(value.budget) &&
    isNumber(value.budget.memoryMiB) &&
    isNumber(value.budget.cpuShare) &&
    isNumber(value.budget.gpuSecondsPerHour) &&
    typeof value.measured === 'boolean' &&
    isNullable(isNumber)(value.backlog) &&
    isString(value.switch) &&
    isTexts(value.settings) &&
    Array.isArray(value.screens) &&
    value.screens.every(
      (screen) =>
        isRecord(screen) &&
        isString(screen.id) &&
        isString(screen.route) &&
        isOneOf(MODULE_MENUS, screen.menu),
    ) &&
    isTexts(value.searchFilters) &&
    isTexts(value.eventKinds) &&
    isString(value.apiPrefix) &&
    isTexts(value.switchScopes) &&
    isRecord(value.contributes) &&
    (value.contributes.filterConditions === undefined ||
      isTexts(value.contributes.filterConditions)) &&
    (value.contributes.byName === undefined ||
      value.contributes.byName === null ||
      (isRecord(value.contributes.byName) &&
        isString(value.contributes.byName.label) &&
        isString(value.contributes.byName.read) &&
        isString(value.contributes.byName.route))) &&
    Array.isArray(value.contributes.settings) &&
    value.contributes.settings.every(
      (entry) =>
        isRecord(entry) &&
        isString(entry.target) &&
        isString(entry.title) &&
        isNumber(entry.order) &&
        isTexts(entry.rows),
    ) &&
    isOneOf(MODULE_LICENCE_KINDS, value.licenceKind) &&
    isString(value.signing) &&
    isTexts(value.models) &&
    isTexts(value.prefers) &&
    Array.isArray(value.permissions) &&
    value.permissions.every(
      (permission) =>
        isRecord(permission) &&
        isString(permission.name) &&
        isOneOf(MODULE_PERMISSION_LEVELS, permission.level),
    ) &&
    Array.isArray(value.tables) &&
    value.tables.every(
      (table) =>
        isRecord(table) &&
        isString(table.database) &&
        isString(table.table) &&
        typeof table.shared === 'boolean',
    ) &&
    isTexts(value.problems) &&
    isTexts(value.unmet) &&
    (value.missingModels === undefined ||
      (Array.isArray(value.missingModels) &&
        value.missingModels.every(
          (need) => isRecord(need) && isString(need.task) && isString(need.family),
        ))) &&
    (value.modelDownload === undefined || isNullable(isModuleModelDownload)(value.modelDownload))
  );
}

export function isModuleData(value: unknown): value is ModuleDataInfo {
  return (
    isRecord(value) &&
    Array.isArray(value.dependents) &&
    value.dependents.every(
      (one) =>
        isRecord(one) &&
        typeof one.module === 'string' &&
        typeof one.moduleName === 'string' &&
        typeof one.what === 'string' &&
        typeof one.count === 'number',
    )
  );
}

export function isModuleList(value: unknown): value is ModuleInfo[] {
  return Array.isArray(value) && value.every(isModuleInfo);
}

function isTier2BacklogRow(value: unknown): value is Tier2BacklogRow {
  return (
    isRecord(value) &&
    isString(value.camera) &&
    isString(value.module) &&
    isRecord(value.queued) &&
    TIER2_CLASSES.every((name) => isNumber((value.queued as Record<string, unknown>)[name])) &&
    isNullable(isIso)(value.oldestAt) &&
    isNumber(value.skippedFootageGone) &&
    isNumber(value.usedSeconds)
  );
}

const isTier2CatchUp = (value: unknown) =>
  isRecord(value) &&
  isString(value.module) &&
  isNumber(value.objects) &&
  isNumber(value.hours) &&
  isNumber(value.noFootage) &&
  isNumber(value.failed);

const isTier2Recheck = (value: unknown) =>
  isRecord(value) &&
  isNumber(value.waiting) &&
  isNumber(value.waitingSeconds) &&
  isNumber(value.looked) &&
  isNumber(value.found) &&
  isNumber(value.footageGone) &&
  isNumber(value.tooMany) &&
  isNumber(value.failed);

export function isTier2Backlog(value: unknown): value is Tier2Backlog {
  return (
    isRecord(value) &&
    Array.isArray(value.rows) &&
    value.rows.every(isTier2BacklogRow) &&
    (value.catchUp === undefined ||
      (Array.isArray(value.catchUp) && value.catchUp.every(isTier2CatchUp))) &&
    (value.recheck === undefined || value.recheck === null || isTier2Recheck(value.recheck))
  );
}

const isNamedRef = (value: unknown): value is PlateListRef =>
  isRecord(value) && isString(value.id) && isString(value.name);

function isPlateRead(value: unknown): value is PlateRead {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.objectId) &&
    isString(value.camera) &&
    isIso(value.at) &&
    isString(value.text) &&
    isNumber(value.confidence) &&
    Array.isArray(value.lists) &&
    value.lists.every(isNamedRef) &&
    isNullable(isNamedRef)(value.vehicle) &&
    isString(value.cropUrl) &&
    isString(value.contextUrl) &&
    (value.low === undefined || typeof value.low === 'boolean') &&
    (value.match === undefined ||
      value.match === null ||
      PLATE_READ_MATCHES.includes(value.match as PlateReadMatch)) &&
    (value.part === undefined || value.part === null || isPlateReadPart(value.part)) &&
    (value.format === undefined || isNullable(isString)(value.format)) &&
    (value.country === undefined || isNullable(isString)(value.country))
  );
}

function isPlateReadPart(value: unknown): value is PlateReadPart {
  return (
    isRecord(value) &&
    Number.isInteger(value.start) &&
    Number.isInteger(value.length) &&
    (value.start as number) >= 0 &&
    (value.length as number) > 0
  );
}

export function isPlateReadsPage(value: unknown): value is PlateReadsPage {
  return (
    isRecord(value) &&
    Array.isArray(value.items) &&
    value.items.every(isPlateRead) &&
    isNullable(isString)(value.next)
  );
}

export function isPlateList(value: unknown): value is PlateList {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.name) &&
    isNumber(value.memberCount) &&
    isNullable(isString)(value.ruleId)
  );
}

export function isModuleThingsResponse(value: unknown): value is ModuleThingsResponse {
  return (
    isRecord(value) &&
    Array.isArray(value.items) &&
    value.items.every(
      (thing) =>
        isRecord(thing) &&
        isString(thing.id) &&
        isString(thing.name) &&
        (thing.ruleId === undefined || isNullable(isString)(thing.ruleId)),
    )
  );
}

export function isPlateListsResponse(value: unknown): value is PlateListsResponse {
  return isRecord(value) && Array.isArray(value.items) && value.items.every(isPlateList);
}

export function isPlateListMember(value: unknown): value is PlateListMember {
  return (
    isRecord(value) &&
    isString(value.identityId) &&
    isNullable(isString)(value.name) &&
    isTexts(value.texts)
  );
}

export function isPlateListMembersResponse(value: unknown): value is PlateListMembersResponse {
  return isRecord(value) && Array.isArray(value.items) && value.items.every(isPlateListMember);
}

export function isVehicle(value: unknown): value is Vehicle {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.name) &&
    isTexts(value.texts) &&
    Array.isArray(value.lists) &&
    value.lists.every(isNamedRef)
  );
}

export function isVehiclesResponse(value: unknown): value is VehiclesResponse {
  return isRecord(value) && Array.isArray(value.items) && value.items.every(isVehicle);
}

const STATIC_PLACE_STATES: readonly string[] = ['candidate', 'learned', 'blocked'];

export function isStaticPlace(value: unknown): value is StaticPlace {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.camera) &&
    isString(value.cameraName) &&
    isString(value.state) &&
    STATIC_PLACE_STATES.includes(value.state) &&
    isRecord(value.box) &&
    isNumber(value.box.x) &&
    isNumber(value.box.y) &&
    isNumber(value.box.width) &&
    isNumber(value.box.height) &&
    isString(value.firstSeenAt) &&
    isString(value.lastSeenAt) &&
    isNullable(isString)(value.learnedAt) &&
    isNullable(isString)(value.blockedAt) &&
    isNumber(value.tracks)
  );
}

export function isStaticPlacesResponse(value: unknown): value is StaticPlacesResponse {
  return isRecord(value) && Array.isArray(value.items) && value.items.every(isStaticPlace);
}

export function isReindexJob(value: unknown): value is ReindexJob {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isNullable(isString)(value.camera) &&
    isString(value.module) &&
    isIso(value.from) &&
    isIso(value.to) &&
    isOneOf(REINDEX_STATES, value.state) &&
    isNumber(value.objectsDone) &&
    isNumber(value.objectsTotal) &&
    isNumber(value.footageGone) &&
    isNumber(value.objectsFailed) &&
    isNumber(value.objectsUnchanged) &&
    isString(value.modelVersion) &&
    isString(value.requestedBy) &&
    isIso(value.requestedAt)
  );
}

export function isReindexJobsResponse(value: unknown): value is ReindexJobsResponse {
  return isRecord(value) && Array.isArray(value.items) && value.items.every(isReindexJob);
}

export function isReindexJobsPage(value: unknown): value is ReindexJobsPage {
  return (
    isRecord(value) &&
    (value.next === undefined || isString(value.next)) &&
    isReindexJobsResponse(value)
  );
}

function isReindexStale(value: unknown): value is ReindexStale {
  return (
    isRecord(value) &&
    isString(value.module) &&
    isNullable(isString)(value.model) &&
    isNullable(isString)(value.modelVersion) &&
    isNumber(value.hours) &&
    Array.isArray(value.cameras) &&
    value.cameras.every(
      (camera) =>
        isRecord(camera) &&
        isString(camera.camera) &&
        isNumber(camera.hours) &&
        isNumber(camera.objects),
    )
  );
}

export function isReindexStaleResponse(value: unknown): value is ReindexStaleResponse {
  return isRecord(value) && Array.isArray(value.items) && value.items.every(isReindexStale);
}

// ---------- Face recognition ----------

const isFaceRef = (value: unknown): value is FaceIdentityRef =>
  isRecord(value) && isString(value.id) && isString(value.name);

const isFaceRefs = (value: unknown): value is FaceIdentityRef[] =>
  Array.isArray(value) && value.every(isFaceRef);

function isFaceSighting(value: unknown): value is FaceSighting {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.objectId) &&
    isString(value.camera) &&
    isIso(value.at) &&
    isNullable(isFaceRef)(value.identity) &&
    isFaceRefs(value.lists) &&
    isOneOf(FACE_METHODS, value.method) &&
    isNullable(isNumber)(value.confidence) &&
    (value.word === null || isOneOf(FACE_CONFIDENCE_WORDS, value.word)) &&
    (value.suggestion === null ||
      (isRecord(value.suggestion) &&
        isFaceRef(value.suggestion.identity) &&
        isNumber(value.suggestion.confidence))) &&
    isString(value.cropUrl) &&
    isNullable(isNumber)(value.quality) &&
    (value.unclear === null || isOneOf(FACE_UNCLEAR_REASONS, value.unclear)) &&
    (value.matchedSample === null ||
      (isRecord(value.matchedSample) &&
        isString(value.matchedSample.id) &&
        isString(value.matchedSample.cropUrl))) &&
    isBoolean(value.heldAsSample)
  );
}

/** A correction's answer (Not <name>, Move to…): the sighting as it is now, or null. */
export function isFaceSightingAnswer(value: unknown): value is FaceSightingAnswer {
  return isRecord(value) && (value.sighting === null || isFaceSighting(value.sighting));
}

export function isFaceSightingsPage(value: unknown): value is FaceSightingsPage {
  return (
    isRecord(value) &&
    Array.isArray(value.items) &&
    value.items.every(isFaceSighting) &&
    isNullable(isString)(value.next)
  );
}

export function isFaceList(value: unknown): value is FaceList {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.name) &&
    isNumber(value.memberCount) &&
    isNullable(isString)(value.ruleId) &&
    isNullable(isNumber)(value.cooldownSeconds)
  );
}

export function isFaceListsResponse(value: unknown): value is FaceListsResponse {
  return isRecord(value) && Array.isArray(value.items) && value.items.every(isFaceList);
}

export function isFaceListMember(value: unknown): value is FaceListMember {
  return (
    isRecord(value) &&
    isString(value.identityId) &&
    isString(value.name) &&
    isNumber(value.sampleCount) &&
    isNullable(isString)(value.cropUrl)
  );
}

export function isFaceListMembersResponse(value: unknown): value is FaceListMembersResponse {
  return isRecord(value) && Array.isArray(value.items) && value.items.every(isFaceListMember);
}

export function isFaceSample(value: unknown): value is FaceSample {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isOneOf(FACE_SAMPLE_SOURCES, value.source) &&
    isNullable(isString)(value.sightingId) &&
    isNumber(value.quality) &&
    isString(value.addedBy) &&
    isIso(value.addedAt) &&
    isString(value.cropUrl)
  );
}

export function isFacePhotoCheck(value: unknown): value is FacePhotoCheck {
  return (
    isRecord(value) &&
    isString(value.token) &&
    isString(value.crop) &&
    value.crop.startsWith('data:image/jpeg;base64,') &&
    isNumber(value.sizePx) &&
    isNumber(value.quality)
  );
}

function isFaceIdentitySummary(value: unknown): value is FaceIdentitySummary {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.name) &&
    isNumber(value.sampleCount) &&
    isFaceRefs(value.lists) &&
    isNullable(isString)(value.cropUrl)
  );
}

export function isFaceIdentitiesResponse(value: unknown): value is FaceIdentitiesResponse {
  return isRecord(value) && Array.isArray(value.items) && value.items.every(isFaceIdentitySummary);
}

function isFaceSeen(value: unknown): value is FaceSeen {
  return (
    isRecord(value) && isString(value.identityId) && isNumber(value.count) && isIso(value.lastAt)
  );
}

export function isFaceSeenResponse(value: unknown): value is FaceSeenResponse {
  return isRecord(value) && Array.isArray(value.items) && value.items.every(isFaceSeen);
}

export function isFaceIdentity(value: unknown): value is FaceIdentity {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.name) &&
    isFaceRefs(value.lists) &&
    Array.isArray(value.samples) &&
    value.samples.every(isFaceSample) &&
    isIso(value.createdAt)
  );
}

export function isFaceGroupEnrolled(value: unknown): value is FaceGroupEnrolled {
  return (
    isFaceIdentity(value) &&
    isRecord(value) &&
    Number.isInteger(value.enrolled) &&
    Number.isInteger(value.leftOut)
  );
}

function isUnknownFaceGroup(value: unknown): value is UnknownFaceGroup {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isNumber(value.count) &&
    isIso(value.firstAt) &&
    isIso(value.lastAt) &&
    isTexts(value.cameras) &&
    isString(value.cropUrl) &&
    (value.linkedPerson === undefined ||
      value.linkedPerson === null ||
      (isRecord(value.linkedPerson) &&
        isString(value.linkedPerson.id) &&
        isString(value.linkedPerson.name)))
  );
}

export function isUnknownFaceGroupsResponse(value: unknown): value is UnknownFaceGroupsResponse {
  return (
    isRecord(value) &&
    Array.isArray(value.items) &&
    value.items.every(isUnknownFaceGroup) &&
    typeof value.truncated === 'boolean'
  );
}

export function isUnknownFaceGroupSightingsPage(
  value: unknown,
): value is UnknownFaceGroupSightingsPage {
  return (
    isRecord(value) &&
    Array.isArray(value.items) &&
    value.items.every(
      (item) =>
        isRecord(item) &&
        isString(item.id) &&
        isString(item.camera) &&
        isIso(item.at) &&
        isString(item.cropUrl),
    ) &&
    isNullable(isString)(value.next)
  );
}

export function isFaceGroupSplit(value: unknown): value is FaceGroupSplit {
  return (
    isRecord(value) &&
    isNullable(isString)(value.groupId) &&
    isNullable(isString)(value.splitGroupId)
  );
}

export function isFaceCalibration(value: unknown): value is FaceCalibration {
  return (
    isRecord(value) &&
    isNumber(value.reviewed) &&
    isNumber(value.wrong) &&
    isNullable(isNumber)(value.proposed) &&
    isNumber(value.current) &&
    isBoolean(value.calibrated) &&
    (value.rule === null || value.rule === 'lower' || value.rule === 'raise') &&
    isNullable(isNumber)(value.lowerNeeds) &&
    isNullable(isString)(value.calibratedAt) &&
    isNullable(isNumber)(value.calibratedThreshold)
  );
}

const isPrivacyPresetValue = (value: unknown): value is PrivacyPresetValue =>
  isRecord(value) &&
  isString(value.path) &&
  value.value !== null &&
  isSettingData(value.value) &&
  isString(value.reason);

const isPrivacyPreset = (value: unknown): value is PrivacyPreset =>
  isRecord(value) &&
  isString(value.id) &&
  isString(value.name) &&
  isBoolean(value.verified) &&
  isBoolean(value.hostedSearch) &&
  isString(value.summary) &&
  Array.isArray(value.values) &&
  value.values.every(isPrivacyPresetValue) &&
  isStringArray(value.sources);

/** The jurisdiction presets and their notice. */
export function isPrivacyPresets(value: unknown): value is PrivacyPresets {
  return (
    isRecord(value) &&
    isString(value.notice) &&
    Array.isArray(value.presets) &&
    value.presets.every(isPrivacyPreset)
  );
}
// ---------- Filters (F5a) ----------

/** The conditions' envelope: a version and a list. Each condition's own fields are the server's to check. */
const isFilterConditions = (value: unknown): value is FilterConditions =>
  isRecord(value) &&
  isNumber(value.version) &&
  Array.isArray(value.all) &&
  value.all.every((condition) => isRecord(condition) && isString(condition.kind));

export const isSavedFilter = (value: unknown): value is SavedFilter =>
  isRecord(value) &&
  isString(value.id) &&
  isString(value.name) &&
  isOneOf(FILTER_VISIBILITIES, value.visibility) &&
  isNullable(isString)(value.builtIn) &&
  isNullable(isString)(value.ownerUserId) &&
  isNullable(isString)(value.createdBy) &&
  isNullable(isFilterConditions)(value.conditions) &&
  isNumber(value.revision) &&
  isIso(value.created) &&
  isIso(value.updated) &&
  isNumber(value.hiddenCameras) &&
  isOptionalString(value.note);

export const isSavedFilterList = (value: unknown): value is SavedFilterList =>
  isRecord(value) &&
  Array.isArray(value.filters) &&
  value.filters.every(isSavedFilter) &&
  (value.others === undefined ||
    (Array.isArray(value.others) && value.others.every(isSavedFilter)));

const isFilterPlace = (value: unknown): value is FilterPlace =>
  isRecord(value) &&
  isString(value.filterId) &&
  isNumber(value.position) &&
  typeof value.pinned === 'boolean' &&
  typeof value.hidden === 'boolean';

export const isFilterPlaceList = (value: unknown): value is FilterPlace[] =>
  Array.isArray(value) && value.every(isFilterPlace);

const isFilterPreviewRow = (value: unknown): value is FilterPreviewRow =>
  isRecord(value) &&
  isString(value.eventId) &&
  isNullable(isString)(value.cameraId) &&
  isIso(value.at) &&
  isString(value.source) &&
  isString(value.kind) &&
  isNullable(isString)(value.objectId) &&
  isNullable(isString)(value.label) &&
  isStringArray(value.zones) &&
  (value.end === undefined || isIso(value.end)) &&
  (value.preRollMs === undefined || isNumber(value.preRollMs)) &&
  (value.postRollMs === undefined || isNumber(value.postRollMs));

export const isFilterPreview = (value: unknown): value is FilterPreview =>
  isRecord(value) &&
  isNumber(value.count) &&
  typeof value.capped === 'boolean' &&
  Array.isArray(value.rows) &&
  value.rows.every(isFilterPreviewRow);

export const isFilterSubscription = (value: unknown): value is FilterSubscription =>
  isRecord(value) &&
  isString(value.id) &&
  isString(value.userId) &&
  isString(value.filterId) &&
  Array.isArray(value.channels) &&
  value.channels.every((channel) => isOneOf(SUBSCRIPTION_CHANNELS, channel)) &&
  isOneOf(NOTICE_LEVELS, value.level) &&
  isNullable(isNumber)(value.breakSeconds) &&
  isNullable(isStringArray)(value.quietHours) &&
  isOneOf(SUBSCRIPTION_SET_BY, value.setBy) &&
  isNullable(isString)(value.setByUserId) &&
  isOneOf(SUBSCRIPTION_POLICIES, value.policy) &&
  isNullable(isIso)(value.pausedUntil) &&
  typeof value.mayLeave === 'boolean' &&
  typeof value.followsLevel === 'boolean' &&
  isNumber(value.nudge) &&
  isOneOf(NOTICE_LEVELS, value.urgency);

export const isFilterAudience = (value: unknown): value is FilterAudience =>
  isRecord(value) &&
  (value.audience === 'everyone' || value.audience === 'chosen') &&
  (value.channels === null ||
    (Array.isArray(value.channels) && value.channels.every((one) => typeof one === 'string'))) &&
  isNullable(isString)(value.level);

export const isFilterSubscriptionList = (value: unknown): value is FilterSubscription[] =>
  Array.isArray(value) && value.every(isFilterSubscription);

export const isMyFilterSubscription = (value: unknown): value is MyFilterSubscription =>
  isRecord(value) &&
  isNullable(isFilterSubscription)(value.subscription) &&
  isOneOf(NOTICE_LEVELS, value.urgency);

export const isFilterRule = (value: unknown): value is FilterRule =>
  isRecord(value) &&
  isString(value.id) &&
  isString(value.filterId) &&
  isString(value.kind) &&
  (value.params === null || isRecord(value.params)) &&
  typeof value.on === 'boolean' &&
  isNullable(isIso)(value.offUntil) &&
  isNullable(isString)(value.madeByUserId) &&
  isIso(value.created) &&
  isIso(value.updated);

export const isFilterRuleList = (value: unknown): value is FilterRule[] =>
  Array.isArray(value) && value.every(isFilterRule);

const isFilterRuleBadge = (value: unknown): value is FilterRuleBadge =>
  isRecord(value) &&
  typeof value.kind === 'string' &&
  typeof value.on === 'boolean' &&
  (value.offUntil === null || isIso(value.offUntil)) &&
  isNullable(isString)(value.level);

const isFilterSummary = (value: unknown): value is FilterSummary =>
  isRecord(value) &&
  typeof value.filterId === 'string' &&
  isNullable(isNumber)(value.count) &&
  typeof value.capped === 'boolean' &&
  typeof value.notifiesMe === 'boolean' &&
  typeof value.notifiesEveryone === 'boolean' &&
  Array.isArray(value.rules) &&
  value.rules.every(isFilterRuleBadge);

export const isFilterSummaryList = (value: unknown): value is FilterSummary[] =>
  Array.isArray(value) && value.every(isFilterSummary);

export const isCameraFilters = (value: unknown): value is CameraFilters =>
  isRecord(value) &&
  isString(value.cameraId) &&
  Array.isArray(value.filterIds) &&
  value.filterIds.every(isString) &&
  typeof value.heard === 'boolean' &&
  (value.others === undefined ||
    (isRecord(value.others) && Object.values(value.others).every(isNumber)));

const isNoticeLogRow = (value: unknown): value is NoticeLogRow =>
  isRecord(value) &&
  isString(value.id) &&
  isIso(value.at) &&
  isString(value.userId) &&
  isString(value.subscriptionId) &&
  isString(value.filterId) &&
  isNumber(value.filterRevision) &&
  isString(value.eventId) &&
  isString(value.phase) &&
  isString(value.trigger) &&
  isString(value.channel) &&
  isOneOf(NOTICE_LEVELS, value.level) &&
  isString(value.result) &&
  isOneOf(NOTICE_DELIVERIES, value.delivery);

export const isNoticeLogPage = (value: unknown): value is NoticeLogPage =>
  isRecord(value) &&
  Array.isArray(value.items) &&
  value.items.every(isNoticeLogRow) &&
  (value.next === undefined || isString(value.next));

const isExplainCondition = (value: unknown): value is ExplainCondition =>
  isRecord(value) &&
  isNumber(value.index) &&
  isString(value.kind) &&
  isOneOf(EXPLAIN_STATES, value.state) &&
  (value.score === undefined || isNumber(value.score)) &&
  (value.zonesEntered === undefined || isStringArray(value.zonesEntered));

const isExplainReason = (value: unknown): value is ExplainReason =>
  isRecord(value) &&
  isString(value.code) &&
  (value.since === undefined || isIso(value.since)) &&
  (value.limit === undefined || isNumber(value.limit));

const isExplainNotice = (value: unknown): value is ExplainNotice =>
  isRecord(value) &&
  isIso(value.at) &&
  typeof value.mine === 'boolean' &&
  isString(value.userName) &&
  isString(value.filterId) &&
  isNullable(isString)(value.filterName) &&
  isNumber(value.filterRevision) &&
  isString(value.channel) &&
  isOneOf(NOTICE_LEVELS, value.level) &&
  isString(value.result) &&
  isString(value.delivery) &&
  (value.reason === undefined || isExplainReason(value.reason));

export const isEventExplain = (value: unknown): value is EventExplain =>
  isRecord(value) &&
  isString(value.eventId) &&
  isSavedFilter(value.filter) &&
  isNumber(value.revision) &&
  typeof value.asItIsNow === 'boolean' &&
  Array.isArray(value.conditions) &&
  value.conditions.every(isExplainCondition) &&
  Array.isArray(value.notices) &&
  value.notices.every(isExplainNotice) &&
  isOneOf(RULE_URGENCIES, value.urgency) &&
  typeof value.keepsFootage === 'boolean';

const isSubscriptionActivity = (value: unknown): value is SubscriptionActivity =>
  isRecord(value) && isString(value.filterId) && isNumber(value.today) && isIso(value.lastAt);

export const isSubscriptionActivityList = (value: unknown): value is SubscriptionActivity[] =>
  Array.isArray(value) && value.every(isSubscriptionActivity);

export const isSubscriptionTest = (value: unknown): value is SubscriptionTest =>
  isRecord(value) &&
  isNumber(value.sent) &&
  isNumber(value.failed) &&
  isNullable(isString)(value.problem);

const isReplayValues = (value: unknown): value is ReplayValues =>
  isRecord(value) &&
  isNumber(value.minScore) &&
  isNumber(value.minBoxHeight) &&
  isNumber(value.motionSensitivity) &&
  isNumber(value.rateFps) &&
  Array.isArray(value.labels) &&
  value.labels.every(isString) &&
  typeof value.keepWeak === 'boolean';

/** The stream and the notes are codes kept as strings: a newer box's pass, and are worded as "Other". */
export const isReplayStarted = (value: unknown): value is ReplayStarted =>
  isRecord(value) &&
  isString(value.replayId) &&
  isString(value.stream) &&
  isNullable(isNumber)(value.offsetMs) &&
  Array.isArray(value.notes) &&
  value.notes.every(isString) &&
  isReplayValues(value.settings) &&
  isString(value.model) &&
  isString(value.liveModel);

const isAbsentOr =
  <Value>(isValue: Guard<Value>) =>
  (value: unknown): value is Value | undefined =>
    value === undefined || isValue(value);

/*
 * The replay's messages are forwarded from the AI host's proto3 batches, whose JSON leaves out a
 * field holding its default: an empty string, a zero, false. Such a field is read as that default
 * here, never as a reason to drop the message (one record would drop a whole batch, end included).
 */
const isNumberOrDefault = isAbsentOr(isNumber);
const isStringOrDefault = isAbsentOr(isString);

const isLooseTraceBox = (value: unknown): value is Record<string, unknown> =>
  isRecord(value) &&
  isNumberOrDefault(value.x1) &&
  isNumberOrDefault(value.y1) &&
  isNumberOrDefault(value.x2) &&
  isNumberOrDefault(value.y2) &&
  isNumberOrDefault(value.score) &&
  isStringOrDefault(value.label) &&
  isStringOrDefault(value.code) &&
  isNumberOrDefault(value.track);

const isLooseTraceRecord = (value: unknown): value is Record<string, unknown> =>
  isRecord(value) &&
  isNumber(value.atMs) &&
  isString(value.stage) &&
  isStringOrDefault(value.code) &&
  isNumberOrDefault(value.value) &&
  isNumberOrDefault(value.line) &&
  (value.boxes === undefined ||
    (Array.isArray(value.boxes) && value.boxes.every(isLooseTraceBox))) &&
  isNumberOrDefault(value.track) &&
  isStringOrDefault(value.zoneId) &&
  isStringOrDefault(value.cells) &&
  (value.weak === undefined || typeof value.weak === 'boolean') &&
  isStringOrDefault(value.hold);

const isLooseStart = (value: unknown): value is Record<string, unknown> =>
  isRecord(value) &&
  isStringOrDefault(value.stream) &&
  isNumberOrDefault(value.width) &&
  isNumberOrDefault(value.height) &&
  isStringOrDefault(value.model) &&
  isStringOrDefault(value.modelVersion);

const isLooseEnd = (value: unknown): value is Record<string, unknown> =>
  isRecord(value) &&
  isStringOrDefault(value.state) &&
  isStringOrDefault(value.reason) &&
  isNumberOrDefault(value.fragmentsSkipped);

const isLooseProgress = (value: unknown): value is Record<string, unknown> =>
  isRecord(value) && isStringOrDefault(value.phase) && isStringOrDefault(value.model);

const textOf = (value: unknown): string => (isString(value) ? value : '');
const countOf = (value: unknown): number => (isNumber(value) ? value : 0);

function traceBoxOf(box: Record<string, unknown>): TraceBox {
  return {
    x1: countOf(box.x1),
    y1: countOf(box.y1),
    x2: countOf(box.x2),
    y2: countOf(box.y2),
    score: countOf(box.score),
    label: textOf(box.label),
    code: textOf(box.code),
    track: countOf(box.track),
  };
}

/** The optional fields stay absent when left out: to the screens a missing `value` and a zero read alike. */
function traceRecordOf(record: Record<string, unknown>): TraceRecord {
  const read: TraceRecord = {
    atMs: countOf(record.atMs),
    stage: textOf(record.stage),
    code: textOf(record.code),
  };
  if (isNumber(record.value)) read.value = record.value;
  if (isNumber(record.line)) read.line = record.line;
  if (Array.isArray(record.boxes)) {
    read.boxes = record.boxes.filter(isLooseTraceBox).map(traceBoxOf);
  }
  if (isNumber(record.track)) read.track = record.track;
  if (isString(record.zoneId)) read.zoneId = record.zoneId;
  if (isString(record.cells)) read.cells = record.cells;
  if (typeof record.weak === 'boolean') read.weak = record.weak;
  if (isString(record.hold)) read.hold = record.hold;
  return read;
}

/**
 * A message of a replay's socket (`events/stream?replay=`), its left-out fields read as their
 * defaults; null for anything else on it, which is ignored.
 */
export function readReplayTraceMessage(value: unknown): ReplayTraceMessage | null {
  if (
    !isRecord(value) ||
    value.type !== 'replayTrace' ||
    !isString(value.replayId) ||
    !(value.start === undefined || isLooseStart(value.start)) ||
    !(
      value.records === undefined ||
      (Array.isArray(value.records) && value.records.every(isLooseTraceRecord))
    ) ||
    !isNumberOrDefault(value.reachedMs) ||
    !(value.end === undefined || isLooseEnd(value.end)) ||
    !(value.progress === undefined || isLooseProgress(value.progress))
  ) {
    return null;
  }
  const message: ReplayTraceMessage = { type: 'replayTrace', replayId: value.replayId };
  if (isLooseStart(value.start)) {
    message.start = {
      stream: textOf(value.start.stream),
      width: countOf(value.start.width),
      height: countOf(value.start.height),
      model: textOf(value.start.model),
      modelVersion: textOf(value.start.modelVersion),
    };
  }
  if (Array.isArray(value.records)) {
    message.records = value.records.filter(isLooseTraceRecord).map(traceRecordOf);
  }
  if (isNumber(value.reachedMs)) message.reachedMs = value.reachedMs;
  if (isLooseEnd(value.end)) {
    message.end = {
      state: textOf(value.end.state),
      reason: textOf(value.end.reason),
      fragmentsSkipped: countOf(value.end.fragmentsSkipped),
    };
  }
  if (isLooseProgress(value.progress)) {
    message.progress = { phase: textOf(value.progress.phase), model: textOf(value.progress.model) };
  }
  return message;
}

/** Whether a value is a message of a replay's socket, as `readReplayTraceMessage` reads it. */
export const isReplayTraceMessage = (value: unknown): value is ReplayTraceMessage =>
  readReplayTraceMessage(value) !== null;

// ---------- Smart search ----------

const isSmartSearchReason = (value: unknown): value is SmartSearchReason =>
  isRecord(value) &&
  isOneOf(SMART_SEARCH_REASON_KINDS, value.kind) &&
  isString(value.label) &&
  isNumber(value.score) &&
  isOneOf(SMART_SEARCH_REASON_WORDS, value.word);

const isSmartSearchItem = (value: unknown): value is SmartSearchItem =>
  isRecord(value) &&
  isOneOf(SMART_SEARCH_ITEM_KINDS, value.kind) &&
  isString(value.id) &&
  isString(value.cameraId) &&
  isIso(value.from) &&
  isIso(value.to) &&
  (value.score === undefined || isNumber(value.score)) &&
  Array.isArray(value.reasons) &&
  value.reasons.every(isSmartSearchReason) &&
  (value.label === undefined || value.label === null || isString(value.label)) &&
  (value.type === undefined || value.type === null || isString(value.type)) &&
  (value.objectId === undefined || value.objectId === null || isString(value.objectId));

const isSmartSearchSimilar = (value: unknown): boolean =>
  isRecord(value) &&
  isString(value.objectId) &&
  (value.eventId === null || isString(value.eventId)) &&
  isString(value.cameraId) &&
  isIso(value.from) &&
  isIso(value.to) &&
  (value.label === null || isString(value.label)) &&
  (value.type === null || isString(value.type)) &&
  (value.notComparable === null || isOneOf(SMART_SEARCH_NOT_COMPARABLE, value.notComparable));

export const isSmartSearchAnswer = (value: unknown): value is SmartSearchAnswer =>
  isRecord(value) &&
  Array.isArray(value.items) &&
  value.items.every(isSmartSearchItem) &&
  Array.isArray(value.notSearched) &&
  value.notSearched.every(
    (one) =>
      isRecord(one) &&
      isString(one.cameraId) &&
      isIso(one.from) &&
      isIso(one.to) &&
      isOneOf(SMART_SEARCH_NOT_SEARCHED, one.why),
  ) &&
  (value.textNotRead === null || isOneOf(SMART_SEARCH_TEXT_NOT_READ, value.textNotRead)) &&
  (value.missingFamily === undefined ||
    value.missingFamily === null ||
    isString(value.missingFamily)) &&
  (value.similar === undefined || isSmartSearchSimilar(value.similar)) &&
  (value.chips === undefined ||
    (Array.isArray(value.chips) &&
      value.chips.every(
        (chip) =>
          isRecord(chip) &&
          isOneOf(SMART_SEARCH_CHIP_KINDS, chip.kind) &&
          isString(chip.phrase) &&
          (chip.id === null || isString(chip.id)) &&
          (chip.from === null || isIso(chip.from)) &&
          (chip.to === null || isIso(chip.to)),
      )));

const isSmartSearchAttribute = (value: unknown): value is SmartSearchAttribute =>
  isRecord(value) &&
  isString(value.attribute) &&
  isString(value.value) &&
  isNumber(value.confidence) &&
  (value.word === null || isOneOf(SMART_SEARCH_WORDS, value.word)) &&
  isString(value.model) &&
  isString(value.modelVersion);

export const isSmartSearchObject = (value: unknown): value is SmartSearchObject =>
  isRecord(value) &&
  Array.isArray(value.attributes) &&
  value.attributes.every(isSmartSearchAttribute) &&
  (value.vector === null ||
    (isRecord(value.vector) &&
      isString(value.vector.model) &&
      isString(value.vector.modelVersion))) &&
  (value.canFindSimilar === undefined || typeof value.canFindSimilar === 'boolean');

export const isSmartSearchScene = (value: unknown): value is SmartSearchScene =>
  isRecord(value) &&
  isString(value.cameraId) &&
  isIso(value.from) &&
  isIso(value.to) &&
  isOneOf(SMART_SEARCH_SCENE_TRIGGERS, value.trigger) &&
  isString(value.stillUrl);

const isSmartSearchVocabularyEntry = (value: unknown): value is SmartSearchVocabularyEntry =>
  isRecord(value) &&
  isString(value.attribute) &&
  isString(value.word) &&
  Array.isArray(value.labels) &&
  value.labels.every(isString) &&
  Array.isArray(value.values) &&
  value.values.every((one) => isRecord(one) && isString(one.value) && isString(one.word));

export const isSmartSearchVocabulary = (value: unknown): value is SmartSearchVocabulary =>
  isRecord(value) &&
  isNumber(value.version) &&
  Array.isArray(value.items) &&
  value.items.every(isSmartSearchVocabularyEntry) &&
  isNumber(value.attributeStrong);

// ---------- Home and Away ----------

const isModeActor = (value: unknown): boolean =>
  isRecord(value) &&
  isOneOf(['user', 'token', 'module'], value.kind) &&
  isString(value.id) &&
  isString(value.name);

/** `GET modes`, and the answer of every route that changes the mode or its schedule. */
/** A mode's own values: each a setting that varies by mode, on or off. A path the app does not know is left alone, as an older app would. */
export function isModeSettingsView(value: unknown): value is ModeSettingsView {
  if (!isRecord(value) || !isString(value.mode) || !isRecord(value.values)) return false;
  const values = value.values;
  return MODE_SETTING_PATHS.every(
    (path) => values[path] === undefined || typeof values[path] === 'boolean',
  );
}

const isAccessRight = (value: unknown): value is AccessRight => isOneOf(ACCESS_RIGHTS, value);

/** An access token as listed: no key is expected, and none is read. */
export function isAccessToken(value: unknown): value is AccessToken {
  return (
    isRecord(value) &&
    isString(value.id) &&
    isString(value.name) &&
    Array.isArray(value.rights) &&
    value.rights.every(isAccessRight) &&
    (value.cameras === null || (Array.isArray(value.cameras) && value.cameras.every(isString))) &&
    isString(value.createdBy) &&
    isString(value.createdById) &&
    typeof value.makerActive === 'boolean' &&
    isIso(value.created) &&
    isNullable(isIso)(value.expires) &&
    isNullable(isIso)(value.lastUsed) &&
    isNullable(isString)(value.replacedBy) &&
    (value.refused === null ||
      (isRecord(value.refused) && isAccessRight(value.refused.right) && isIso(value.refused.at)))
  );
}

/** `GET access-tokens`. */
export function isAccessTokens(value: unknown): value is { items: AccessToken[] } {
  return isRecord(value) && Array.isArray(value.items) && value.items.every(isAccessToken);
}

/** `POST access-tokens` and a replacement: the token and its key. */
export function isAccessTokenCreated(value: unknown): value is AccessTokenCreated {
  return isRecord(value) && isAccessToken(value.token) && isString(value.key) && value.key !== '';
}

/** `POST modes/suggested`: the two filters' ids, and whether they were there already. */
export function isSuggestedSetupResult(value: unknown): value is SuggestedSetupResult {
  return (
    isRecord(value) &&
    Array.isArray(value.filterIds) &&
    value.filterIds.every(isString) &&
    typeof value.already === 'boolean'
  );
}

export function isModesView(value: unknown): value is ModesView {
  if (!isRecord(value)) return false;
  const { active, manual } = value;
  return (
    isRecord(active) &&
    isString(active.mode) &&
    isOneOf(MODE_REASONS, active.reason) &&
    isNullable(isIso)(active.until) &&
    Array.isArray(value.modes) &&
    value.modes.every(
      (mode: unknown) => isRecord(mode) && isString(mode.id) && typeof mode.builtIn === 'boolean',
    ) &&
    (value.schedule === null ||
      (Array.isArray(value.schedule) && value.schedule.every(isString))) &&
    (manual === null ||
      (isRecord(manual) &&
        isString(manual.mode) &&
        isIso(manual.setAt) &&
        (manual.hold === 'schedule' || manual.hold === 'indefinite') &&
        (manual.by === null || isModeActor(manual.by)))) &&
    isNullable(isIso)(value.nextChange)
  );
}
