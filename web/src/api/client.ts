import {
  isAdoption,
  isAuditEntry,
  isEventList,
  isHealthProblem,
  isCameraHealth,
  isEventHit,
  isEventSearchResponse,
  isFootageDays,
  isIntelligenceStatus,
  isModelCard,
  isModelLibrary,
  isModelLinkProgress,
  isModelTest,
  isSystemMetrics,
  isSystemCodecs,
  isAiLoad,
  isAiLoadSeries,
  isZoneList,
  isPrivacyMasksAnswer,
  isAlertRule,
  isAlertRuleList,
  isAlertWhy,
  isFalseAlarmResult,
  isFeedMarked,
  isFeedPage,
  isFeedView,
  isFeedViewList,
  isUnreviewedCount,
  isRuleMute,
  isRulePreview,
  isRuleSummary,
  isBoxTime,
  isModesView,
  isModeSettingsView,
  isModeTokens,
  isModeTokenCreated,
  isAccessToken,
  isAccessTokenCreated,
  isAccessTokens,
  isSuggestedSetupResult,
  isCameraClock,
  isCameraEventPath,
  isCase,
  isCaseClip,
  isCaseSummary,
  isCameraCounted,
  isEventKind,
  isInvite,
  isInviteInspected,
  isMailServer,
  isNetworkChecks,
  isUpdates,
  isNetworkFacts,
  isNotificationRules,
  isNotificationTestResult,
  isDeliverySettings,
  isMyEmail,
  isPreferences,
  isPushDevice,
  isPushDeviceTest,
  isUserDelivery,
  isPushKey,
  isShareCreated,
  isSharedCase,
  isSharedDownload,
  isUserCreated,
  isUserSummary,
  isUserFeature,
  withMe,
  isAudioEncoder,
  isAudioEncoderApplied,
  isCameraAudio,
  isCoverage,
  isDevice,
  isDiscoveredCamera,
  isEncoderApplied,
  isStreamEncoder,
  isStreamStats,
  isScan,
  isScanNetworks,
  isFootageExtent,
  isHealth,
  isDeletedCameraFootage,
  isDeletedCamera,
  isListOf,
  isLiveOrder,
  isLiveView,
  isLiveViewsResponse,
  isModuleData,
  isModuleList,
  isPlateList,
  isPlateListMember,
  isPlateListMembersResponse,
  isPlateListsResponse,
  isPlateReadsPage,
  isReindexJob,
  isReindexJobsPage,
  isReindexJobsResponse,
  isReindexStaleResponse,
  isTier2Backlog,
  isVehicle,
  isVehiclesResponse,
  isStaticPlacesResponse,
  isFaceCalibration,
  isPrivacyPresets,
  isSmartSearchAnswer,
  isSmartSearchObject,
  isSmartSearchScene,
  isSmartSearchVocabulary,
  isFaceIdentitiesResponse,
  isFaceSeenResponse,
  isFaceGroupEnrolled,
  isFaceIdentity,
  isFaceList,
  isFaceListMember,
  isFaceListMembersResponse,
  isFaceListsResponse,
  isFacePhotoCheck,
  isFaceSample,
  isFaceSightingAnswer,
  isFaceSightingsPage,
  isUnknownFaceGroupsResponse,
  isUnknownFaceGroupSightingsPage,
  isFaceGroupSplit,
  isPtzAction,
  isPtzCapabilities,
  isPtzDeleted,
  isPtzPresets,
  isPtzRewritten,
  isPtzFollow,
  isPtzFollowState,
  isCameraFollowRule,
  isPtzResponse,
  isPtzSelfTest,
  isPtzCalibrationPoint,
  isPtzCalibrationStart,
  isPtzCalibrationStep,
  isRecordedSegment,
  isSegmentList,
  isSession,
  isSettings,
  isStreamTest,
  isTimeRange,
  knownKind,
  toProblem,
  type Guard,
  isFilterPlaceList,
  isFilterPreview,
  isFilterRule,
  isFilterRuleList,
  isFilterAudience,
  isFilterSummaryList,
  isCameraFilters,
  isFilterSubscription,
  isFilterSubscriptionList,
  isMyFilterSubscription,
  isNoticeLogPage,
  isEventExplain,
  isSubscriptionActivityList,
  isSubscriptionTest,
  isSavedFilter,
  isSavedFilterList,
  isReplayStarted,
} from './shapes';
import { PROBLEM_PASSWORD_CHANGE_REQUIRED, SHARE_HEADER } from './types';
import { isFaceCoverageReport } from './faceCoverageShape';
import type {
  Adoption,
  CodecFigures,
  AuditEntryModel,
  AuditQuery,
  BoxEventModel,
  CameraCounted,
  EventKind,
  BoxTime,
  Updates,
  ModeHold,
  ModesView,
  ModeSettingValues,
  ModeSettingsView,
  AccessToken,
  AccessTokenCreated,
  AccessTokenDays,
  AccessTokenRequest,
  OldTokenStops,
  ModeToken,
  ModeTokenCreated,
  SuggestedSetupPick,
  SuggestedSetupResult,
  CameraClock,
  CameraEventPath,
  CameraScopeModel,
  Case,
  CaseClip,
  CaseSummary,
  EventListResponse,
  EventQuery,
  EventHit,
  EventSearchQuery,
  EventSearchResponse,
  FootageDays,
  IntelligenceStatus,
  ModelCard,
  ModelLibrary,
  ModelLinkProgress,
  ModelLinkRequest,
  ModelTest,
  AlertRule,
  AlertRuleDraft,
  AlertWhy,
  FalseAlarmResult,
  FeedFilter,
  FeedPage,
  FeedShow,
  FeedView,
  FeedViewDraft,
  MarkFeedReviewedRequest,
  UnreviewedCount,
  RulePreview,
  RuleSummary,
  RulePick,
  RuleZonePick,
  MetricsRange,
  SystemMetrics,
  AiLoad,
  MetricsSeries,
  Zone,
  ZonePoint,
  Invite,
  LiveView,
  LiveViewsResponse,
  SaveLiveViewRequest,
  AddPlateListMemberRequest,
  ModuleDataInfo,
  ModuleInfo,
  PlateList,
  PlateListMember,
  PlateReadsPage,
  PlateReadsQuery,
  ReindexJob,
  ReindexJobsPage,
  ReindexStale,
  FaceCoverageReport,
  FaceCoverageRequest,
  SavePlateListRequest,
  SaveVehicleRequest,
  StartReindexRequest,
  Tier2Backlog,
  Vehicle,
  StaticPlace,
  AddFaceListMemberRequest,
  AddFaceGroupToPersonRequest,
  AddFaceSampleRequest,
  EnrolFacePhotoRequest,
  FacePhotoCheck,
  FacePhotoPixels,
  AddFaceToListRequest,
  FaceSightingAnswer,
  MoveFaceSightingRequest,
  NotFacePersonRequest,
  CreateFaceIdentityRequest,
  FaceCalibration,
  SmartSearchAnswer,
  SmartSearchObject,
  SmartSearchRequest,
  SmartSearchScene,
  SmartSearchVocabulary,
  FaceGroupEnrolled,
  FaceIdentity,
  FaceIdentitySummary,
  FaceSeen,
  FaceList,
  FaceListMember,
  FaceSample,
  FaceSightingsPage,
  FaceSightingsQuery,
  FaceVerdict,
  MergeFaceIdentityRequest,
  NameFaceGroupRequest,
  SaveFaceIdentityRequest,
  SaveFaceListRequest,
  SaveFaceListCooldownRequest,
  UnknownFaceGroupsResponse,
  UnknownFaceGroupSightingsPage,
  UnknownFaceGroupSightingsQuery,
  SplitFaceGroupRequest,
  FaceGroupSplit,
  MailServer,
  MailServerRequest,
  NetworkFacts,
  NewUserRequest,
  NotificationChannel,
  NotificationRuleChoice,
  NotificationRules,
  NotificationTestResult,
  DeliverySettings,
  DeliverySettingsRequest,
  Preferences,
  PreferencesRequest,
  PushDevice,
  PushDeviceTest,
  UserDelivery,
  PushSubscriptionRequest,
  ShareCreated,
  ShareDuration,
  SharedCase,
  UpdateClipRequest,
  UpdateUserRequest,
  UserCreated,
  UserFeature,
  UserSummary,
  CaseStatus,
  ConfirmAdoptionRequest,
  ApiRoutes,
  AssignRolesRequest,
  AudioEncoder,
  AudioEncoderApplied,
  AudioEncoderValues,
  CameraAudio,
  Coverage,
  Credentials,
  SetupRequest,
  Device,
  DiscoveredCamera,
  EncoderApplied,
  EncoderOwner,
  EncoderValues,
  FootageExtent,
  Health,
  DeletedCamera,
  DeletedCameraFootage,
  HealthProblem,
  CameraHealth,
  CameraHealthRange,
  ManualAdoptionRequest,
  ProbeCameraRequest,
  PtzAction,
  PtzCapabilities,
  PtzCenterRequest,
  PtzDeleted,
  PtzMoveRequest,
  PtzNudgeRequest,
  PtzPresets,
  PtzFollow,
  PtzFollowState,
  CameraFollowChoice,
  CameraFollowRule,
  PtzResponse,
  PtzRewritten,
  PtzSelfTest,
  PtzZoomRequest,
  PtzCalibrationAxis,
  PtzCalibrationDirection,
  PtzCalibrationMeasured,
  PtzCalibrationPoint,
  PtzCalibrationRefused,
  PtzCalibrationStart,
  PtzCalibrationStep,
  Scan,
  ScanNetworks,
  StartScanRequest,
  TrustCertificateRequest,
  PrivacyPresets,
  ProblemDetails,
  RecordedSegment,
  SegmentList,
  RenameDeviceRequest,
  ReplaceLoginRequest,
  RouteKey,
  Session,
  Settings,
  StartAdoptionRequest,
  StreamEncoder,
  StreamStats,
  StreamRole,
  StreamTest,
  TimeRange,
  UpdateSettingsRequest,
  AdminSubscriptionDraft,
  FilterConditions,
  FilterPlace,
  FilterPlacesDraft,
  FilterPreview,
  EventExplain,
  FilterAudience,
  FilterAudienceDraft,
  FilterRule,
  FilterRuleChange,
  FilterRuleDraft,
  FilterSubscription,
  MyFilterSubscription,
  SubscriptionActivity,
  SubscriptionTest,
  ReplayRequest,
  ReplayStarted,
  FilterSubscriptionDraft,
  FilterSummary,
  CameraFilters,
  NoticeLogPage,
  SavedFilter,
  SavedFilterDraft,
  SavedFilterList,
} from './types';
import type { Reachability } from './connection';

/*
 * A call fails in exactly one of three ways, so callers can tell them apart:
 * the server answered with an error (ApiError), no answer arrived (NetworkError),
 * or a 2xx answer was not what the API promises (MalformedResponseError).
 */

/** A response outside 2xx, with the server's problem details. */
export class ApiError extends Error {
  readonly status: number;
  readonly problem: ProblemDetails;
  /** From the `Retry-After` header of a 429, in seconds; undefined when absent or not a number. */
  readonly retryAfterSeconds: number | undefined;
  /** A gateway answered for the box while it is away (`isUnreachable`): a 502/503/504 with no problem body of the box's. */
  readonly fromGateway: boolean;

  constructor(problem: ProblemDetails, retryAfterSeconds?: number, fromGateway = false) {
    super(problem.title);
    this.name = 'ApiError';
    this.status = problem.status;
    this.problem = problem;
    this.retryAfterSeconds = retryAfterSeconds;
    this.fromGateway = fromGateway;
  }
}

/** The request got no answer: the box is off, unreachable, or the connection dropped. */
export class NetworkError extends Error {
  constructor(cause: unknown) {
    super('Bullseye did not answer', { cause });
    this.name = 'NetworkError';
  }
}

/** A file whose answer began but whose body broke off before its end: the connection dropped mid-download. */
export class DownloadBrokenError extends Error {
  constructor(cause: unknown) {
    super('The download broke off', { cause });
    this.name = 'DownloadBrokenError';
  }
}

/** A 2xx answer that is not JSON or not the promised shape, such as a proxy's HTML page. */
export class MalformedResponseError extends Error {
  constructor(route: string, cause?: unknown) {
    super(`The answer to ${route} is not what the API promises`, { cause });
    this.name = 'MalformedResponseError';
  }
}

/**
 * A gateway's answer while the box behind it is away: a 502, 503 or 504 whose body is not a
 * problem of the box's (a proxy's page, or nothing). A 503 the box says itself comes as JSON.
 */
function isGatewayAnswer(status: number, body: unknown): boolean {
  return (
    (status === 502 || status === 503 || status === 504) &&
    (typeof body !== 'object' || body === null || Array.isArray(body))
  );
}

/** A request the app called off itself (its signal aborted): no news about the box. */
function isCalledOff(cause: unknown, signal: AbortSignal | null | undefined): boolean {
  return (
    signal?.aborted === true ||
    (typeof cause === 'object' && cause !== null && 'name' in cause && cause.name === 'AbortError')
  );
}

/**
 * The box could not be reached: no answer arrived, or a gateway answered for it while it is away.
 * The app shows this as the box reconnecting (`api/connection.ts`), never as a red error; a
 * request the app called off is not it.
 */
/** No answer arrived at all (not a request the app called off): the box is away, no doubt. */
export function isNoAnswer(error: unknown): boolean {
  return error instanceof NetworkError && !isCalledOff(error.cause, null);
}

export function isUnreachable(error: unknown): boolean {
  if (error instanceof NetworkError) return !isCalledOff(error.cause, null);
  return error instanceof ApiError && error.fromGateway;
}

export interface ApiClient {
  /** Tells whether to show the first-run screen, the sign-in screen or the app. */
  getSession(): Promise<Session>;
  /** Makes the first admin account and signs in. Only works while no account exists. */
  setUp(request: SetupRequest): Promise<Session>;
  signIn(request: Credentials): Promise<Session>;
  signOut(): Promise<void>;
  listDevices(): Promise<Device[]>;
  /**
   * Stops and forgets the camera. Its footage stays until retention removes it, unless `footage`
   * is `delete` (an admin only): then it is deleted too, but what open cases hold.
   */
  deleteDevice(deviceId: string, footage?: 'keep' | 'delete'): Promise<void>;
  /** Gives the camera another name; its id stays. */
  renameDevice(deviceId: string, request: RenameDeviceRequest): Promise<Device>;
  /** Gives the camera its login and stream addresses again. */
  replaceDeviceLogin(deviceId: string, request: ReplaceLoginRequest): Promise<void>;
  /** Trusts the certificate the camera presented instead of its trusted one, as the box saw it. */
  trustDeviceCertificate(deviceId: string, request: TrustCertificateRequest): Promise<Device>;
  getCoverage(
    deviceId: string,
    range: { from: string; to: string },
    signal?: AbortSignal,
  ): Promise<Coverage>;
  /**
   * Where footage of the stream is next from `after` on, as ranges oldest first (one unless
   * `count`, 1 to 10, asks for more); empty when there is none. One search of the box's index.
   */
  nextFootage(
    deviceId: string,
    query: { stream: StreamRole; after: string; count?: number },
  ): Promise<TimeRange[]>;
  /** Where footage of the stream was last before `before`, oldest first, the nearest last. */
  previousFootage(
    deviceId: string,
    query: { stream: StreamRole; before: string; count?: number },
  ): Promise<TimeRange[]>;
  /** The oldest start and the newest end of each stream's footage. */
  getFootageExtent(deviceId: string): Promise<FootageExtent>;
  /**
   * Every segment that overlaps the range, oldest first; `indexIncomplete` set while the recorder
   * is still indexing its recordings after a restart (older ones may be missing).
   */
  listSegments(
    deviceId: string,
    query: { stream: StreamRole; from: string; to: string },
  ): Promise<SegmentList>;
  listDiscoveredCameras(): Promise<DiscoveredCamera[]>;
  /** Asks one address for a camera that discovery did not list. */
  probeCamera(request: ProbeCameraRequest): Promise<DiscoveredCamera>;
  /** Trusts, for a camera being added, the HTTPS certificate it presented, as the box saw it. */
  trustCameraCertificate(
    cameraId: string,
    request: TrustCertificateRequest,
  ): Promise<DiscoveredCamera>;
  /** The networks the box offers to scan for cameras. */
  getScanNetworks(): Promise<ScanNetworks>;
  /** Starts a scan of one camera's ports or of a private network. One runs at a time. */
  startScan(request: StartScanRequest): Promise<Scan>;
  /** The scan running, or the last one; null when there is none. */
  getScan(): Promise<Scan | null>;
  /** Cancels the scan that runs, if any. */
  cancelScan(): Promise<void>;
  startAdoption(request: StartAdoptionRequest): Promise<Adoption>;
  /** Adds a camera by its stream addresses, for one without usable ONVIF. */
  startManualAdoption(request: ManualAdoptionRequest): Promise<Adoption>;
  assignRoles(adoptionId: string, request: AssignRolesRequest): Promise<Adoption>;
  /** Connects and measures both assigned streams. Takes up to twenty seconds. */
  testAdoption(adoptionId: string): Promise<StreamTest>;
  /** Ends the adoption: the camera becomes a device and recording starts. Needs a passed test. */
  confirmAdoption(adoptionId: string, request?: ConfirmAdoptionRequest): Promise<Device>;
  /** Abandons the adoption, so the server forgets the camera's credential. */
  cancelAdoption(adoptionId: string): Promise<void>;
  getSettings(): Promise<Settings>;
  updateSettings(request: UpdateSettingsRequest): Promise<Settings>;
  /** One camera's settings: its overrides and what it inherits. */
  getCameraSettings(deviceId: string): Promise<Settings>;
  updateCameraSettings(deviceId: string, request: UpdateSettingsRequest): Promise<Settings>;
  getHealth(): Promise<Health>;
  /** The deleted cameras whose footage is kept and that I may play back: Playback's Deleted cameras group. */
  listDeletedCameras(): Promise<DeletedCamera[]>;
  /** What deleting a deleted camera's footage would delete, and what open cases keep (admin). Deletes nothing. */
  getDeletedCameraFootage(cameraId: string): Promise<DeletedCameraFootage>;
  /** Deletes a deleted camera's footage but what open cases hold (admin). Cannot be undone. */
  deleteDeletedCameraFootage(cameraId: string): Promise<DeletedCameraFootage>;
  /** System, Health's active list (admin): the open server events, newest first. */
  getHealthProblems(): Promise<HealthProblem[]>;
  /** Dismisses an open warning (admin); 409 for an error, 404 once it is no longer open. */
  dismissProblem(eventId: string): Promise<void>;
  /** Asks the light, sign-in-free health check; resolves when the box answers 2xx (the connection's probe). */
  getReady(): Promise<void>;
  /** What a camera stream's video encoder holds and offers, over ONVIF (admin). */
  getStreamEncoder(owner: EncoderOwner, role: StreamRole): Promise<StreamEncoder>;
  /** Sets the encoder and reads it back; the answer lists what the camera did not take as asked. */
  setStreamEncoder(
    owner: EncoderOwner,
    role: StreamRole,
    change: EncoderValues,
  ): Promise<EncoderApplied>;
  /** Lets go of the codec set by hand on a stream: the next refresh applies the wanted codecs to it again. */
  followWantedVideoCodecs(deviceId: string, role: StreamRole): Promise<void>;
  /** Measurements of one stream for the stats overlay: the box's side of a freeze. */
  getStreamStats(deviceId: string, role: StreamRole): Promise<StreamStats>;
  /** What the PTZ panel may offer for a camera; `hasPtz` false is "No PTZ". */
  getPtzCapabilities(deviceId: string): Promise<PtzCapabilities>;
  /** A continuous move (resend while the control is held); all zeros is a stop. */
  movePtz(deviceId: string, move: PtzMoveRequest, signal?: AbortSignal): Promise<PtzAction>;
  /** A Stop; `letGo` is a person letting go of a control (the box then moves a tap at least 100 ms), anything else stops at once. */
  stopPtz(deviceId: string, letGo?: boolean): Promise<PtzAction>;
  /** Brings the point clicked, `x` and `y` in 0..1 from the top left, to the middle of the picture. */
  centerPtz(deviceId: string, request: PtzCenterRequest): Promise<PtzAction>;
  zoomPtz(deviceId: string, request: PtzZoomRequest): Promise<PtzAction>;
  /** A nudge: a short timed move on a camera that moves continuously, a small step on one that takes steps only (the pad buttons of such a camera, the axis test). Which kind of move it was is the answer's `method`. */
  nudgePtz(deviceId: string, request: PtzNudgeRequest): Promise<PtzAction>;
  /** Reads the camera's presets now: ask when the panel opens. */
  listPtzPresets(deviceId: string): Promise<PtzPresets>;
  /**
   * Saves a preset where the camera's capabilities say (`offer.saveStorage`). `slot` names the camera's slot (empty or absent: the camera
   * picks); a slot the camera already lists is a 409 `PROBLEM_PTZ_SLOT_TAKEN`. The answer's `preset.token` is the slot really used.
   */
  savePtzPreset(deviceId: string, name: string, slot?: string): Promise<PtzAction>;
  /** Renames in Bullseye; nothing is written to the camera. */
  renamePtzPreset(deviceId: string, key: string, name: string): Promise<PtzPresets>;
  /** Deletes; without `force`, a preset that something uses is a 409 `PROBLEM_PTZ_PRESET_IN_USE` that lists the uses. */
  deletePtzPreset(deviceId: string, key: string, force?: boolean): Promise<PtzDeleted>;
  /** Saves the current view over the preset; without `force`, a preset that something uses is a 409 `PROBLEM_PTZ_PRESET_IN_USE` that lists the uses. */
  rewritePtzPreset(deviceId: string, key: string, force?: boolean): Promise<PtzRewritten>;
  goToPtzPreset(deviceId: string, key: string): Promise<PtzAction>;
  goPtzHome(deviceId: string): Promise<PtzAction>;
  /** Sets home where the camera points; replacing a home that something uses (the move home after idle time) is a 409 `PROBLEM_PTZ_PRESET_IN_USE` unless `force`. */
  setPtzHome(deviceId: string, force?: boolean): Promise<PtzAction>;
  /** The PTZ self-test (admin): moves the camera and saves a test preset on it. Needs `consent: true`. */
  testPtz(deviceId: string, consent: boolean): Promise<PtzSelfTest>;
  /** Measures how the camera answers its commands, for autotrack (it moves for about twenty seconds); a press of any control ends it. */
  measurePtzResponse(deviceId: string): Promise<PtzResponse>;
  /** "Try steps again": the camera's next click tries its own steps again; the capabilities now. */
  resetPtzSteps(deviceId: string): Promise<PtzCapabilities>;
  /**
   * Starts following the person or vehicle at a point of the picture (0 to 1 from the left and the top). 409 `PROBLEM_AUTOTRACK_OFF`
   * says why the camera may not; 422 `PROBLEM_AUTOTRACK_NOTHING_THERE` when nothing is there.
   */
  followPtz(deviceId: string, x: number, y: number): Promise<PtzFollow>;
  /** Ends the camera's follow; the camera stays where it is. */
  stopPtzFollow(deviceId: string): Promise<void>;
  /** The camera's follow now. */
  getPtzFollow(deviceId: string): Promise<PtzFollowState>;
  /** Admins: which filter starts the camera's follows by itself, and the filters that may. */
  getCameraFollowRule(deviceId: string): Promise<CameraFollowRule>;
  /** Admins: the filter that starts the camera's follows, or null for none; writes the rule on the filter. */
  setCameraFollowRule(deviceId: string, choice: CameraFollowChoice): Promise<CameraFollowRule>;
  /** The camera's follow socket: `PtzFollowMessage`s, the target's box at every detector step and the end. */
  ptzFollowSocketUrl(deviceId: string): string;
  /** Starts a click-to-move calibration (the absolute move mode): the shares the camera uses now. */
  startPtzCalibration(deviceId: string): Promise<PtzCalibrationStart>;
  /**
   * Turns the camera from the start along one axis by `scale` of the usual turn (0.1 to 1.5); `refused`, why the last measurement
   * from the picture was refused, for the box's log; `direction`, the way to turn as the person sees it (without it, toward the
   * end of the range with more room). The answer says the way it turned and how much of the turn the camera made.
   */
  stepPtzCalibration(
    deviceId: string,
    axis: PtzCalibrationAxis,
    scale?: number,
    refused?: PtzCalibrationRefused,
    direction?: PtzCalibrationDirection,
  ): Promise<PtzCalibrationStep>;
  /**
   * Where the old middle went (0..1 from the top left): the box stores the share and returns the camera to the start.
   * `averageWith`: the share the axis measured turned the other way; the mean of the two is stored.
   */
  pointPtzCalibration(
    deviceId: string,
    axis: PtzCalibrationAxis,
    point: { x: number; y: number },
    measured?: PtzCalibrationMeasured,
    averageWith?: number,
  ): Promise<PtzCalibrationPoint>;
  /**
   * Returns the camera to the start and lets go: on Done, on Cancel and when the view is left half-way. `refused`: why the last
   * measurement from the picture was refused, for the box's log.
   */
  endPtzCalibration(deviceId: string, refused?: PtzCalibrationRefused): Promise<void>;
  /** The WebSocket address of a device's live stream, on this page's origin. */
  liveUrl(deviceId: string, stream: StreamRole): string;
  /** The WebSocket address of an adoption's preview while its test is open. */
  previewUrl(adoptionId: string, stream: StreamRole): string;
  /** The address of one segment file, relative like every API path. `start` is the segment's start. */
  segmentUrl(deviceId: string, stream: StreamRole, start: string): string;

  // ---------- Audio ----------

  /** What a camera's streams carry as audio (`ViewLive`). */
  getCameraAudio(deviceId: string): Promise<CameraAudio>;
  /** Reads the camera's audio and its talk side again, over ONVIF (`EditCamera`). */
  refreshCameraAudio(deviceId: string): Promise<CameraAudio>;
  /** What a stream's audio encoder holds and offers, over ONVIF (`TuneStream`). */
  getAudioEncoder(deviceId: string, role: StreamRole): Promise<AudioEncoder>;
  /** Sets the audio encoder and reads it back; only the members that change are sent. */
  putAudioEncoder(
    deviceId: string,
    role: StreamRole,
    values: AudioEncoderValues,
  ): Promise<AudioEncoderApplied>;
  /**
   * The WebSocket address of a stream's live audio from `fromMs` (Unix ms); `codec` is `pass` or
   * `opus`. Without `fromMs` the address has no `from`: the live player adds its own.
   */
  liveAudioUrl(deviceId: string, role: StreamRole, codec: string, fromMs?: number): string;
  /**
   * The WebSocket address that talks through a camera: the browser sends binary messages of 20 ms of
   * 16 kHz mono 16-bit little-endian PCM (640 bytes). Needs the `talk` permission.
   */
  talkUrl(deviceId: string): string;
  /**
   * With no view, the address of today's recording (video only). `{ tracks: 'all', audio }` is the
   * both-tracks view: `audio` is `<codec>@<rate>/<channels>`, and `after` (the last fragment
   * received) is carried only when given. The view has no Range: a growing file is followed by `after`.
   */
  recordingUrl(
    deviceId: string,
    role: StreamRole,
    startMs: number,
    view?: { tracks: 'all'; audio: string; after?: number },
  ): string;

  // ---------- People, events, audit, notifications, cases, network and time ----------

  /** Changes the signed-in user's own password. */
  changePassword(currentPassword: string, newPassword: string): Promise<void>;
  listUsers(): Promise<UserSummary[]>;
  /** The features users are given a level of (permissions layer 1). */
  listUserFeatures(): Promise<UserFeature[]>;
  createUser(request: NewUserRequest): Promise<UserCreated>;
  updateUser(userId: string, request: UpdateUserRequest): Promise<UserSummary>;
  deleteUser(userId: string): Promise<void>;
  /** A new invite; the old one stops working. */
  reinviteUser(userId: string): Promise<Invite>;
  setUserPassword(userId: string, newPassword: string): Promise<void>;
  inspectInvite(token: string): Promise<{ userName: string; expiresAt: string }>;
  acceptInvite(token: string, password: string): Promise<void>;
  listEvents(query: EventQuery): Promise<BoxEventModel[]>;
  /** The same list with the server's scan cursor: `next`, when there, is the `before` to go on with past rows the user may not see. */
  listEventsPage(query: EventQuery): Promise<EventListResponse>;
  /** The WebSocket address of the event stream, on this page's origin. */
  eventsSocketUrl(): string;
  listAudit(query: AuditQuery): Promise<AuditEntryModel[]>;
  getNotificationRules(): Promise<NotificationRules>;
  putNotificationRules(
    rules: NotificationRuleChoice[],
    cameras: CameraScopeModel,
  ): Promise<NotificationRules>;
  testNotification(channel: NotificationChannel): Promise<NotificationTestResult>;
  /** The box's public key for Web Push, base64url. */
  getPushKey(): Promise<string>;
  /** Whether the box has a contact address for the push services: Apple refuses push without one. */
  pushContactSet(): Promise<boolean>;
  listPushDevices(): Promise<PushDevice[]>;
  addPushDevice(subscription: PushSubscriptionRequest): Promise<PushDevice>;
  removePushDevice(subscriptionId: string): Promise<void>;
  /** Names one of my devices; the name stays when the browser subscribes again. */
  renamePushDevice(subscriptionId: string, label: string): Promise<PushDevice>;
  /** One test push to this device of mine only; one test every 10 s. */
  testPushDevice(subscriptionId: string): Promise<PushDeviceTest>;
  /** How notices reach me: channels per level, quiet hours, pause all. */
  getDelivery(): Promise<DeliverySettings>;
  putDelivery(request: DeliverySettingsRequest): Promise<DeliverySettings>;
  /** My own e-mail address, where e-mail notices go; null removes it. */
  putMyEmail(email: string | null): Promise<string | null>;
  /** An admin's read of another user's delivery. */
  getUserDelivery(userId: string): Promise<UserDelivery>;
  /** My own preferences (theme, language), kept with my account. */
  getPreferences(): Promise<Preferences>;
  putPreferences(request: PreferencesRequest): Promise<Preferences>;
  getMailServer(): Promise<MailServer>;
  putMailServer(request: MailServerRequest): Promise<MailServer>;
  deleteMailServer(): Promise<void>;
  listCases(): Promise<CaseSummary[]>;
  createCase(title: string): Promise<Case>;
  getCase(caseId: string): Promise<Case>;
  updateCase(
    caseId: string,
    change: { title?: string; summary?: string; status?: CaseStatus },
  ): Promise<Case>;
  deleteCase(caseId: string): Promise<void>;
  addClip(
    caseId: string,
    clip: { cameraId: string; stream: StreamRole; start: string; end: string; note?: string },
  ): Promise<CaseClip>;
  updateClip(caseId: string, clipId: string, change: UpdateClipRequest): Promise<CaseClip>;
  removeClip(caseId: string, clipId: string): Promise<void>;
  /** The address of a case's zip, relative like every API path. */
  caseDownloadUrl(caseId: string): string;
  /**
   * A span of a camera's footage as one MP4 (`GET devices/{id}/clip`, at most 30 minutes): the
   * file, the name the server gave it and the stream it holds (`X-Bullseye-Stream`). Without
   * `stream` the server takes the main stream; it takes the other stream wherever that one covers
   * more of the span than the one asked for. ApiError 403 without the Playback download
   * permission, 404 when nothing was kept of the span, 422 for a span the server will not make.
   */
  downloadClip(
    deviceId: string,
    range: { from: string; to: string; stream?: StreamRole },
    signal?: AbortSignal,
  ): Promise<{ blob: Blob; fileName: string; stream?: StreamRole }>;
  /** The link in the answer is shown once. */
  createShare(caseId: string, expiresIn: ShareDuration, maxViewers: number): Promise<ShareCreated>;
  revokeShare(caseId: string, shareId: string): Promise<void>;
  getNetwork(): Promise<NetworkFacts>;
  /** The address of the server's local CA (`GET network/ca.crt`), relative like every API path: a phone downloads and installs it. */
  localCaUrl(): string;
  checkNetwork(): Promise<{ target: string; ok: boolean; detail: string }[]>;
  getBoxTime(): Promise<BoxTime>;
  /** Admins: the running version, the release offered, the updater and the last update (`GET updates`). */
  getUpdates(): Promise<Updates>;
  /** Admins: Check now (`POST updates/check`); 409 `PROBLEM_UPDATE` `check-off` while the check is off. */
  checkForUpdates(): Promise<Updates>;
  /** Admins: Update now to the release offered (`POST updates/install`). */
  installUpdate(target: string): Promise<Updates>;
  /** Home and Away: the active mode and why, the schedule and the next scheduled change. */
  getModes(): Promise<ModesView>;
  /** Switches the mode (`switchMode`); the server stamps the time. */
  switchMode(mode: string, hold: ModeHold): Promise<ModesView>;
  /** Ends a switch: the schedule decides again (`switchMode`). */
  backToSchedule(): Promise<ModesView>;
  /** Admins: 168 mode ids, Monday 00:00 first, or null for no schedule (Home all week). */
  saveModeSchedule(hours: string[] | null): Promise<ModesView>;
  /** Admins: a mode's own values (`autotrack.enabled`); a path left out is as without a mode. */
  getModeSettings(modeId: string): Promise<ModeSettingsView>;
  /** Admins: replaces a mode's own values; a path left out is no longer set in the mode. */
  saveModeSettings(modeId: string, values: ModeSettingValues): Promise<ModeSettingsView>;
  /** Admins: the mode tokens, without their secrets. */
  listModeTokens(): Promise<ModeToken[]>;
  /** Admins: makes a mode token; the answer holds its secret, the one time it is shown. */
  createModeToken(name: string): Promise<ModeTokenCreated>;
  /** Admins: revokes a mode token; it is refused from the next request on. */
  revokeModeToken(tokenId: string): Promise<void>;
  /** Admins: the access tokens, without their keys. */
  listAccessTokens(): Promise<AccessToken[]>;
  /** Admins: makes an access token; the answer holds its key, the one time it is shown. */
  createAccessToken(request: AccessTokenRequest): Promise<AccessTokenCreated>;
  /** Admins: gives a token another end, counted from now (null: none). */
  extendAccessToken(tokenId: string, expiresInDays: AccessTokenDays): Promise<AccessToken>;
  /** Admins: makes a token in the place of another, which stops now or in 24 hours. */
  replaceAccessToken(
    tokenId: string,
    request: AccessTokenRequest & { oldStops: OldTokenStops },
  ): Promise<AccessTokenCreated>;
  /** Admins: revokes an access token. */
  revokeAccessToken(tokenId: string): Promise<void>;
  /** The address of the OpenAPI file for programs, relative like every API path: a link downloads it. */
  accessTokensOpenApiUrl(): string;
  /** Admins: Set up as suggested, with the perimeter picked; makes only what is missing. */
  setUpModesAsSuggested(pick: SuggestedSetupPick): Promise<SuggestedSetupResult>;
  getCameraClock(cameraId: string): Promise<CameraClock>;
  syncCameraClock(cameraId: string): Promise<CameraClock>;
  getCameraEventPath(cameraId: string): Promise<CameraEventPath>;
  /** The camera's health strip over the last day, week or month (Live on the camera). */
  getCameraHealth(cameraId: string, range: CameraHealthRange): Promise<CameraHealth>;
  listEventKinds(): Promise<EventKind[]>;
  /** The Alert types (`events.counted`) of each camera whose events the user may see. */
  listCountedEvents(): Promise<CameraCounted[]>;
  /** A 409 `PROBLEM_LIVE_VIEW_CHANGED` reaches the caller as an `ApiError`; it is not retried. */
  listLiveViews(): Promise<LiveViewsResponse>;
  createLiveView(request: SaveLiveViewRequest): Promise<LiveView>;
  duplicateLiveView(viewId: string): Promise<LiveView>;
  saveLiveView(viewId: string, request: SaveLiveViewRequest): Promise<LiveView>;
  deleteLiveView(viewId: string): Promise<void>;
  saveLiveOrder(order: string[]): Promise<{ order: string[] }>;

  // ---------- Search, footage days and the still ----------

  /**
   * Searches the event log. `cameras`, `sources` and `types` go as repeated `camera`, `source` and
   * `type` parameters in the given order; a type stays one string, `<source>.<kind>`. The whole
   * answer comes back: `next` and, on the first page, `total`.
   */
  searchEvents(query: EventSearchQuery): Promise<EventSearchResponse>;
  /** One event as a search result, by its id (a notice's link opens it); 404 when it is no longer kept or not the user's. */
  getEventHit(eventId: string): Promise<EventHit>;
  /** The days of a camera's footage, `from` and `to` as `YYYY-MM-DD` in the box's zone. */
  getFootageDays(deviceId: string, range: { from: string; to: string }): Promise<FootageDays>;
  /** The address of a still (a JPEG) made from the keyframe at or before `atMs`; bytes, never fetched through the JSON caller. */
  footageStillUrl(deviceId: string, atMs: number, stream?: StreamRole): string;
  /**
   * The address of the recording's own keyframes at some moments (at most 16), for this browser
   * to decode (trick play, `video/keyframeWire.ts`); bytes, never fetched through the JSON caller.
   */
  footageKeyframesUrl(deviceId: string, moments: readonly number[], stream?: StreamRole): string;

  // ---------- Zones, the review feed and intelligence ----------

  /** The camera's zones; `[]` for a camera with none. */
  getZones(deviceId: string): Promise<Zone[]>;
  /** The camera's privacy masks, for a player of its live or recorded picture. */
  getPrivacyMasks(deviceId: string): Promise<ZonePoint[][]>;
  /** Replaces the camera's whole zone list and gives back the list as kept. 422 on a refused field. */
  putZones(deviceId: string, zones: Zone[]): Promise<Zone[]>;
  /** The address of the camera's snapshot (a JPEG); bytes, never fetched through the JSON caller. */
  snapshotUrl(deviceId: string, width?: 320 | 640): string;
  /** The address of an object's best frame (a JPEG); bytes, never fetched through the JSON caller. */
  bestFrameUrl(objectId: string, width?: 320 | 480): string;
  /** Clears the whole wrong-detection dataset. */
  clearWrongDetections(): Promise<void>;
  getIntelligence(): Promise<IntelligenceStatus>;
  /** The model library. */
  getModelLibrary(): Promise<ModelLibrary>;
  /** Starts a catalogue model's download from the catalogue's own address. */
  downloadModel(name: string): Promise<void>;
  stopModelDownload(name: string): Promise<void>;
  /** Fetches a custom model from an https link; `getModelLink` says how it goes. */
  linkModel(name: string, request: ModelLinkRequest): Promise<void>;
  getModelLink(name: string): Promise<ModelLinkProgress>;
  stopModelLink(name: string): Promise<void>;
  /** Uploads a model's file; a name the catalogue does not have needs the custom model's `family`. */
  uploadModel(name: string, file: Blob, family?: string, signal?: AbortSignal): Promise<ModelCard>;
  confirmModel(name: string): Promise<void>;
  removeModel(name: string): Promise<void>;
  /** Runs the model once on a picture given as BGR rows. */
  testModel(
    name: string,
    width: number,
    height: number,
    bgr: Uint8Array<ArrayBuffer>,
  ): Promise<ModelTest>;
  /** The alert rules, in order. */
  listAlertRules(): Promise<AlertRule[]>;
  /** Makes a rule (admins); push starts off. 422 on a refused field. */
  createAlertRule(rule: AlertRuleDraft): Promise<AlertRule>;
  /** Replaces a rule (admins). */
  updateAlertRule(ruleId: string, rule: AlertRuleDraft): Promise<AlertRule>;
  /** Deletes a rule (admins); 409 for the built-in rule. */
  deleteAlertRule(ruleId: string): Promise<void>;
  /** Puts every rule in this order (admins). */
  orderAlertRules(ids: string[]): Promise<AlertRule[]>;
  /** What the draft would have matched in the last 24 h (admins). */
  previewAlertRule(rule: AlertRuleDraft): Promise<RulePreview>;
  /** Matches today and the last match. */
  getAlertRuleSummary(ruleId: string): Promise<RuleSummary>;
  /** Mutes the rule's notices for this user. */
  muteAlertRule(ruleId: string, minutes: number): Promise<{ mutedUntil: string }>;
  /** Ends this user's mute of the rule. */
  unmuteAlertRule(ruleId: string): Promise<void>;
  /** A page of the feed: alerts (critical first), detections or every event, under the one filter. */
  getFeed(show: FeedShow, filter?: FeedFilter, page?: FeedPageQuery): Promise<FeedPage>;
  /** The user's unreviewed alerts ("12 new alerts"). */
  getUnreviewedCount(): Promise<UnreviewedCount>;
  /** Marks (`true`) or unmarks (`false`) one alert reviewed for this user. */
  setAlertReviewed(alertId: string, reviewed: boolean): Promise<void>;
  /** Marks many alerts reviewed: by ids, or every one before a time that the filter keeps. */
  /** `filter`: a saved filter's id; "mark all" then marks only what that filtered feed shows. */
  markFeedReviewed(request: MarkFeedReviewedRequest, filter?: string): Promise<{ marked: number }>;
  /** "False alarm" (`true`), or its Undo (`false`). */
  setFalseAlarm(alertId: string, falseAlarm: boolean): Promise<FalseAlarmResult | undefined>;
  /** "Why is this here?". */
  getAlertWhy(alertId: string): Promise<AlertWhy>;
  /** The user's own views of the feed. */
  listFeedViews(): Promise<FeedView[]>;
  createFeedView(view: FeedViewDraft): Promise<FeedView>;
  updateFeedView(viewId: string, view: FeedViewDraft): Promise<FeedView>;
  deleteFeedView(viewId: string): Promise<void>;
  orderFeedViews(ids: string[]): Promise<FeedView[]>;
  /** The System page's figures for the range; with `since` (Unix ms) only the series points after it. Needs `ChangeSystemSettings`. */
  getSystemMetrics(range: MetricsRange, since?: number): Promise<SystemMetrics>;
  /** The Codecs table alone: what the box records and decodes. Every signed-in user. */
  getSystemCodecs(): Promise<{ codecs: CodecFigures[] }>;
  /** The AI load now: a row for the detector and each module. Needs `ChangeSystemSettings`. */
  getAiLoad(): Promise<AiLoad>;
  /** One row's series over the last 24 h; every series of the row without `metric`. Needs `ChangeSystemSettings`. */
  getAiLoadSeries(source: string, metric?: string): Promise<{ series: MetricsSeries[] }>;

  // ---------- Modules, the tier-2 queue, licence plates and re-index ----------

  /** Every module and whether it is on. A module's switch is its setting: save it with `updateSettings`. */
  listModules(): Promise<ModuleInfo[]>;
  /** Admin: deletes everything a module made; answers while the module is off. */
  /** What deleting a module's data would take with it: other modules' rows, by module. */
  getModuleData(moduleId: string): Promise<ModuleDataInfo>;
  /** `dependents` is the total of `getModuleData`'s dependents the confirmation named; needed when there are any. */
  deleteModuleData(moduleId: string, dependents?: number): Promise<void>;
  /**
   * Admin: downloads every model the module still needs; `listModules` says how it goes. `size`:
   * the bytes the admin was shown (`modelDownload.size`); refused when they are others by now.
   */
  downloadModuleModels(moduleId: string, size: number): Promise<void>;
  stopModuleModels(moduleId: string): Promise<void>;
  getTier2Backlog(): Promise<Tier2Backlog>;
  listPlateReads(query?: PlateReadsQuery): Promise<PlateReadsPage>;
  listPlateLists(): Promise<PlateList[]>;
  createPlateList(request: SavePlateListRequest): Promise<PlateList>;
  savePlateList(listId: string, request: SavePlateListRequest): Promise<PlateList>;
  deletePlateList(listId: string): Promise<void>;
  listPlateListMembers(listId: string): Promise<PlateListMember[]>;
  addPlateListMember(listId: string, request: AddPlateListMemberRequest): Promise<PlateListMember>;
  removePlateListMember(listId: string, identityId: string): Promise<void>;
  listVehicles(): Promise<Vehicle[]>;
  createVehicle(request: SaveVehicleRequest): Promise<Vehicle>;
  saveVehicle(vehicleId: string, request: SaveVehicleRequest): Promise<Vehicle>;
  deleteVehicle(vehicleId: string): Promise<void>;
  /** Admin: the plates' static places in every state, on one camera or on every camera. */
  listStaticPlaces(camera?: string): Promise<StaticPlace[]>;
  /** Admin: forgets one static place and its sightings; resolves whether or not it was there. */
  forgetStaticPlace(placeId: string): Promise<void>;
  startReindex(request: StartReindexRequest): Promise<ReindexJob>;
  getReindex(jobId: string): Promise<ReindexJob>;
  /** The first page's runs: every run still waiting or running is on it. */
  listReindex(): Promise<ReindexJob[]>;
  /** A page of the runs: those still going first, then up to `limit` finished ones newest first, older than `before`. */
  listReindexPage(query?: { before?: string; limit?: number }): Promise<ReindexJobsPage>;
  cancelReindex(jobId: string): Promise<ReindexJob>;
  getReindexStale(): Promise<ReindexStale[]>;
  /** A run per camera over that camera's stale hours of the module: what a set switch asks for. */
  startStaleReindex(module: string): Promise<ReindexJob[]>;
  /** Admin: measures where good faces are lost (the analysis now, a dense re-read queued). */
  startFaceCoverage(request: FaceCoverageRequest): Promise<FaceCoverageReport>;
  /** Admin: the latest face coverage measurement; 404 before the first. */
  getFaceCoverage(): Promise<FaceCoverageReport>;

  // ---------- Face recognition ----------

  listFaceSightings(query?: FaceSightingsQuery): Promise<FaceSightingsPage>;
  listFaceLists(): Promise<FaceList[]>;
  createFaceList(request: SaveFaceListRequest): Promise<FaceList>;
  saveFaceList(listId: string, request: SaveFaceListRequest): Promise<FaceList>;
  /** A face list's own break between pushes, or null to follow `faces.list_cooldown`. */
  saveFaceListCooldown(listId: string, request: SaveFaceListCooldownRequest): Promise<FaceList>;
  deleteFaceList(listId: string): Promise<void>;
  listFaceListMembers(listId: string): Promise<FaceListMember[]>;
  addFaceListMember(listId: string, request: AddFaceListMemberRequest): Promise<FaceListMember>;
  removeFaceListMember(listId: string, identityId: string): Promise<void>;
  listFaceIdentities(): Promise<FaceIdentitySummary[]>;
  /** How often each person shown was seen and when last (the People tab), most recent first. */
  listFacesSeen(): Promise<FaceSeen[]>;
  createFaceIdentity(request: CreateFaceIdentityRequest): Promise<FaceIdentity>;
  getFaceIdentity(identityId: string): Promise<FaceIdentity>;
  saveFaceIdentity(identityId: string, request: SaveFaceIdentityRequest): Promise<FaceIdentity>;
  /** Admin, audited: everything for one person goes. */
  deleteFaceIdentity(identityId: string): Promise<void>;
  /** Faces manage on every camera of both, audited: `request.from` is merged into `identityId` and goes. */
  mergeFaceIdentity(identityId: string, request: MergeFaceIdentityRequest): Promise<FaceIdentity>;
  addFaceSample(identityId: string, request: AddFaceSampleRequest): Promise<FaceSample>;
  removeFaceSample(identityId: string, sampleId: string): Promise<void>;
  /** The groups, and whether Bullseye's bounds cut them short (only the newest faces grouped). */
  listUnknownFaceGroups(): Promise<UnknownFaceGroupsResponse>;
  /** Names a group: only its faces that look alike are enrolled; the answer counts those left out. */
  nameFaceGroup(groupId: string, request: NameFaceGroupRequest): Promise<FaceGroupEnrolled>;
  /** A group's sightings, newest first, a page at a time. */
  listUnknownFaceGroupSightings(
    groupId: string,
    query?: UnknownFaceGroupSightingsQuery,
  ): Promise<UnknownFaceGroupSightingsPage>;
  /** Split off: the sightings given go into a group of their own; nothing is deleted. */
  splitFaceGroup(groupId: string, request: SplitFaceGroupRequest): Promise<FaceGroupSplit>;
  /** Add to person on a group: its faces alike to the person chosen; 409 `PROBLEM_FACE_GROUP_LINKED` asks first. */
  addFaceGroupToPerson(
    groupId: string,
    request: AddFaceGroupToPersonRequest,
  ): Promise<FaceGroupEnrolled>;
  /** The face in a photo's pixels (decoded in the browser), held for `enrolFacePhoto`. */
  checkFacePhoto(photo: FacePhotoPixels): Promise<FacePhotoCheck>;
  /** Saves a checked photo's face to a person, or as a new person. */
  enrolFacePhoto(request: EnrolFacePhotoRequest): Promise<FaceIdentity>;
  /** "Add to list" on one face; 409 `PROBLEM_FACE_GROUP_LINKED` asks first. */
  addFaceToList(sightingId: string, request: AddFaceToListRequest): Promise<FaceIdentity>;
  /** Not <name>: the sighting is not this person; answers it as it is now. */
  notFaceSighting(sightingId: string, request: NotFacePersonRequest): Promise<FaceSightingAnswer>;
  /** Move to…: Not `from`, then added to someone else by the add's rule, or a new person. */
  moveFaceSighting(
    sightingId: string,
    request: MoveFaceSightingRequest,
  ): Promise<FaceSightingAnswer>;
  setFaceVerdict(sightingId: string, verdict: FaceVerdict): Promise<void>;
  getFaceCalibration(): Promise<FaceCalibration>;
  /** Accepts the proposal the caller was shown, `threshold`; 409 when another is proposed now. */
  acceptFaceCalibration(threshold: number): Promise<FaceCalibration>;
  /** Admin: the jurisdiction presets and their notice; the choice is `privacy.jurisdiction`. */
  getPrivacyPresets(): Promise<PrivacyPresets>;
  // Smart search.
  /** The ranked answer; a sentence the worker could not read is answered with `textNotRead`. */
  smartSearch(request: SmartSearchRequest): Promise<SmartSearchAnswer>;
  getSmartSearchObject(objectId: string): Promise<SmartSearchObject>;
  getSmartSearchScene(sceneId: string): Promise<SmartSearchScene>;
  getSmartSearchVocabulary(): Promise<SmartSearchVocabulary>;
  // Filters (F5a).
  listFilters(): Promise<SavedFilterList>;
  createFilter(draft: SavedFilterDraft): Promise<SavedFilter>;
  getFilter(filterId: string): Promise<SavedFilter>;
  updateFilter(filterId: string, draft: SavedFilterDraft): Promise<SavedFilter>;
  deleteFilter(filterId: string): Promise<void>;
  previewFilter(filterId: string, signal?: AbortSignal): Promise<FilterPreview>;
  /** The editor's draft, before a save. */
  previewFilterDraft(conditions: FilterConditions, signal?: AbortSignal): Promise<FilterPreview>;
  /** Every subscription of mine. */
  listMySubscriptions(): Promise<FilterSubscription[]>;
  /** The list's rules, bells and 24 h counts in one read. */
  getFilterSummary(): Promise<FilterSummary[]>;
  /** The filters that can notify me about one camera, as the box's dispatcher reads them. */
  listCameraFilters(cameraId: string): Promise<CameraFilters>;
  getFilterPlaces(): Promise<FilterPlace[]>;
  putFilterPlaces(places: FilterPlacesDraft): Promise<FilterPlace[]>;
  /** Null when I have none. */
  getMyFilterSubscription(filterId: string): Promise<FilterSubscription | null>;
  /** Mine (null when I have none) and the filter's urgency, which a new one follows. */
  readMyFilterSubscription(filterId: string): Promise<MyFilterSubscription>;
  putMyFilterSubscription(
    filterId: string,
    draft: FilterSubscriptionDraft,
  ): Promise<FilterSubscription>;
  leaveMyFilterSubscription(filterId: string): Promise<void>;
  /** Admins. */
  listSubscriptions(query?: { user?: string; filter?: string }): Promise<FilterSubscription[]>;
  /** Admins: for a user. */
  putSubscription(draft: AdminSubscriptionDraft): Promise<FilterSubscription>;
  deleteSubscription(subscriptionId: string): Promise<void>;
  /** Admins: a public filter's audience, everyone (people added later included) or chosen. */
  getFilterAudience(filterId: string): Promise<FilterAudience>;
  setFilterAudience(filterId: string, draft: FilterAudienceDraft): Promise<FilterAudience>;
  listFilterRules(filterId: string): Promise<FilterRule[]>;
  addFilterRule(filterId: string, draft: FilterRuleDraft): Promise<FilterRule>;
  changeFilterRule(filterId: string, ruleId: string, change: FilterRuleChange): Promise<FilterRule>;
  removeFilterRule(filterId: string, ruleId: string): Promise<void>;
  getNoticeLog(query?: { user?: string; before?: string; limit?: number }): Promise<NoticeLogPage>;
  /** "Why is this here?": the event in the filter, worked out when asked. */
  explainEvent(eventId: string, filterId: string, signal?: AbortSignal): Promise<EventExplain>;
  /** My notices per filter today and the last one's time (the Notifications tab). */
  getMySubscriptionActivity(): Promise<SubscriptionActivity[]>;
  /** "Send a test": one notice of my subscription, marked as a test, to me only. */
  testSubscription(subscriptionId: string): Promise<SubscriptionTest>;
  /** Analysis replay (admin): runs a span of the camera's recording through its analysis; the records come on `replaySocketUrl`. */
  startReplay(
    cameraId: string,
    request: ReplayRequest,
    signal?: AbortSignal,
  ): Promise<ReplayStarted>;
  /** Stops a replay and frees the box for the next one. */
  cancelReplay(cameraId: string, replayId: string): Promise<void>;
  /** The events socket bound to one replay: it carries only that replay's `ReplayTraceMessage`s. */
  replaySocketUrl(replayId: string): string;
}

/**
 * The client of the public share page. The share's token goes in a header on every request and
 * never in an address; the only cookie is the viewer cookie the browser keeps.
 */
export interface ShareClient {
  getSharedCase(): Promise<SharedCase>;
  listSharedSegments(clipId: string): Promise<RecordedSegment[]>;
  /** The address of one segment file; the player must send `headers` with it. */
  sharedSegmentUrl(clipId: string, start: string): string;
  /** Headers every shared request carries; the player passes them to its fetch. */
  readonly headers: Readonly<Record<string, string>>;
  /** Asks for a download ticket; the answer is a same-origin path, valid 60 s, once. */
  requestSharedDownload(): Promise<string>;
}

export type Fetch = (input: string, init?: RequestInit) => Promise<Response>;

export interface ApiClientOptions {
  /** The transport. The development and test builds pass the mock here. */
  fetch?: Fetch;
  /** Relative by default, so the app works under any base path. */
  baseUrl?: string;
  /** Called when the server answers 401: the session ended. The call still fails with its ApiError. */
  onSessionLost?: () => void;
  /**
   * Told for every answer what it says of the box (`api/connection.ts`): 'unreachable' for no
   * answer, 'gateway' for a gateway's 502/503/504 with no answer of the box behind it (the probe
   * confirms it), 'reached' for any other answer. A request the app called off tells nothing.
   */
  onReachability?: (found: Reachability) => void;
}

/** How to check each route's 2xx body; null where the answer has none. */
const SHAPES: { [Key in RouteKey]: Guard<ApiRoutes[Key]['response']> | null } = {
  'GET session': isSession,
  'POST setup': isSession,
  'POST session': isSession,
  'DELETE session': null,
  'GET devices': isListOf(isDevice),
  'DELETE devices/{id}': null,
  'PATCH devices/{id}': isDevice,
  'PUT devices/{id}/login': null,
  'GET devices/{id}/streams/{role}/stats': isStreamStats,
  'GET devices/{id}/streams/{role}/encoder': isStreamEncoder,
  'PUT devices/{id}/streams/{role}/encoder': isEncoderApplied,
  'DELETE devices/{id}/streams/{role}/encoder/by-hand': null,
  'GET adoptions/{id}/streams/{role}/encoder': isStreamEncoder,
  'PUT adoptions/{id}/streams/{role}/encoder': isEncoderApplied,
  'POST devices/{id}/certificate': isDevice,
  'GET devices/{id}/coverage': isCoverage,
  'GET devices/{id}/segments': isSegmentList,
  'GET devices/{id}/audio': isCameraAudio,
  'POST devices/{id}/audio/refresh': isCameraAudio,
  'GET devices/{id}/streams/{role}/audio-encoder': isAudioEncoder,
  'PUT devices/{id}/streams/{role}/audio-encoder': isAudioEncoderApplied,
  'GET devices/{id}/footage/next': isListOf(isTimeRange),
  'GET devices/{id}/footage/previous': isListOf(isTimeRange),
  'GET devices/{id}/footage/extent': isFootageExtent,
  'GET discovery/cameras': isListOf(isDiscoveredCamera),
  'POST discovery/probe': isDiscoveredCamera,
  'POST discovery/cameras/{cameraId}/certificate': isDiscoveredCamera,
  'GET discovery/networks': isScanNetworks,
  'POST discovery/scan': isScan,
  'GET discovery/scan': isScan,
  'DELETE discovery/scan': null,
  'POST adoptions': isAdoption,
  'POST adoptions/manual': isAdoption,
  'PUT adoptions/{id}/roles': isAdoption,
  'POST adoptions/{id}/test': isStreamTest,
  'POST adoptions/{id}/confirm': isDevice,
  'DELETE adoptions/{id}': null,
  'GET settings': isSettings,
  'PATCH settings': isSettings,
  'GET devices/{id}/settings': isSettings,
  'PATCH devices/{id}/settings': isSettings,
  'GET health': isHealth,
  // Only whether it answers matters (the probe): its body is not read.
  'GET health/ready': null,
  'GET deleted-cameras': isListOf(isDeletedCamera),
  'GET deleted-cameras/{id}/footage': isDeletedCameraFootage,
  'DELETE deleted-cameras/{id}/footage': isDeletedCameraFootage,
  'GET health/problems': isListOf(isHealthProblem),
  'POST health/problems/{eventId}/dismiss': null,
  'GET devices/{id}/ptz/capabilities': isPtzCapabilities,
  'POST devices/{id}/ptz/move': isPtzAction,
  'POST devices/{id}/ptz/stop': isPtzAction,
  'POST devices/{id}/ptz/center': isPtzAction,
  'POST devices/{id}/ptz/zoom': isPtzAction,
  'POST devices/{id}/ptz/nudge': isPtzAction,
  'GET devices/{id}/ptz/presets': isPtzPresets,
  'POST devices/{id}/ptz/presets': isPtzAction,
  'PATCH devices/{id}/ptz/presets/{key}': isPtzPresets,
  'DELETE devices/{id}/ptz/presets/{key}': isPtzDeleted,
  'POST devices/{id}/ptz/presets/{key}/go': isPtzAction,
  'POST devices/{id}/ptz/presets/{key}/rewrite': isPtzRewritten,
  'POST devices/{id}/ptz/home/go': isPtzAction,
  'POST devices/{id}/ptz/home/set': isPtzAction,
  'POST devices/{id}/ptz/self-test': isPtzSelfTest,
  'POST devices/{id}/ptz/calibration/start': isPtzCalibrationStart,
  'POST devices/{id}/ptz/calibration/step': isPtzCalibrationStep,
  'POST devices/{id}/ptz/calibration/point': isPtzCalibrationPoint,
  'POST devices/{id}/ptz/calibration/end': null,
  'POST devices/{id}/ptz/response/measure': isPtzResponse,
  'POST devices/{id}/ptz/steps/reset': isPtzCapabilities,
  'POST devices/{id}/ptz/follow': isPtzFollow,
  'POST devices/{id}/ptz/follow/stop': null,
  'GET devices/{id}/ptz/follow': isPtzFollowState,
  'GET devices/{id}/ptz/follow/rule': isCameraFollowRule,
  'PUT devices/{id}/ptz/follow/rule': isCameraFollowRule,
  'PUT session/password': null,
  'GET users': isListOf(isUserSummary),
  'GET users/features': isListOf(isUserFeature),
  'POST users': isUserCreated,
  'PATCH users/{userId}': isUserSummary,
  'DELETE users/{userId}': null,
  'POST users/{userId}/invite': isInvite,
  'PUT users/{userId}/password': null,
  'POST invites/inspect': isInviteInspected,
  'POST invites/accept': null,
  'GET events': isEventList,
  'GET search/events': isEventSearchResponse,
  'GET search/events/{id}': isEventHit,
  'GET devices/{id}/footage/days': isFootageDays,
  'GET devices/{id}/zones': isZoneList,
  'GET devices/{id}/privacy-masks': isPrivacyMasksAnswer,
  'PUT devices/{id}/zones': isZoneList,
  'DELETE intelligence/wrong-detections': null,
  'GET intelligence': isIntelligenceStatus,
  'GET intelligence/models': isModelLibrary,
  'POST intelligence/models/{name}/download': null,
  'DELETE intelligence/models/{name}/download': null,
  'POST intelligence/models/{name}/link': null,
  'GET intelligence/models/{name}/link': isModelLinkProgress,
  'DELETE intelligence/models/{name}/link': null,
  'PUT intelligence/models/{name}': isModelCard,
  'POST intelligence/models/{name}/confirm': null,
  'DELETE intelligence/models/{name}': null,
  'POST intelligence/models/{name}/test': isModelTest,
  'GET alert-rules': isAlertRuleList,
  'POST alert-rules': isAlertRule,
  'PUT alert-rules/{id}': isAlertRule,
  'DELETE alert-rules/{id}': null,
  'PUT alert-rules/order': isAlertRuleList,
  'POST alert-rules/preview': isRulePreview,
  'GET alert-rules/{id}/summary': isRuleSummary,
  'PUT alert-rules/{id}/mute': isRuleMute,
  'DELETE alert-rules/{id}/mute': null,
  'GET feed': isFeedPage,
  'GET feed/unreviewed-count': isUnreviewedCount,
  'POST feed/reviewed': isFeedMarked,
  'PUT feed/{alertId}/reviewed': null,
  'DELETE feed/{alertId}/reviewed': null,
  'POST feed/{alertId}/false-alarm': isFalseAlarmResult,
  'DELETE feed/{alertId}/false-alarm': null,
  'GET feed/{alertId}/why': isAlertWhy,
  'GET feed-views': isFeedViewList,
  'POST feed-views': isFeedView,
  'PUT feed-views/{id}': isFeedView,
  'DELETE feed-views/{id}': null,
  'PUT feed-views/order': isFeedViewList,
  'GET system/metrics': isSystemMetrics,
  'GET system/codecs': isSystemCodecs,
  'GET system/ai-load': isAiLoad,
  'GET system/ai-load/series': isAiLoadSeries,
  'GET events/kinds': isListOf(isEventKind),
  'GET events/counted': isListOf(isCameraCounted),
  'GET logs/audit': isListOf(isAuditEntry),
  'GET notifications/rules': isNotificationRules,
  'PUT notifications/rules': isNotificationRules,
  'POST notifications/test': isNotificationTestResult,
  'GET notifications/push/key': isPushKey,
  'GET notifications/push/subscriptions': isListOf(isPushDevice),
  'POST notifications/push/subscriptions': isPushDevice,
  'DELETE notifications/push/subscriptions/{subscriptionId}': null,
  'PATCH notifications/push/subscriptions/{subscriptionId}': isPushDevice,
  'POST notifications/push/subscriptions/{subscriptionId}/test': isPushDeviceTest,
  'GET notifications/delivery': isDeliverySettings,
  'PUT notifications/delivery': isDeliverySettings,
  'PUT notifications/email': isMyEmail,
  'GET users/{userId}/delivery': isUserDelivery,
  'GET me/preferences': isPreferences,
  'PUT me/preferences': isPreferences,
  'GET notifications/mail': isMailServer,
  'PUT notifications/mail': isMailServer,
  'DELETE notifications/mail': null,
  'GET cases': isListOf(isCaseSummary),
  'POST cases': isCase,
  'GET cases/{caseId}': isCase,
  'PATCH cases/{caseId}': isCase,
  'DELETE cases/{caseId}': null,
  'POST cases/{caseId}/clips': isCaseClip,
  'PATCH cases/{caseId}/clips/{clipId}': isCaseClip,
  'DELETE cases/{caseId}/clips/{clipId}': null,
  'POST cases/{caseId}/shares': isShareCreated,
  'DELETE cases/{caseId}/shares/{shareId}': null,
  'GET shared': isSharedCase,
  'GET shared/clips/{clipId}/segments': isListOf(isRecordedSegment),
  'POST shared/download': isSharedDownload,
  'GET network': isNetworkFacts,
  'POST network/check': isNetworkChecks,
  'GET time': isBoxTime,
  'GET updates': isUpdates,
  'POST updates/check': isUpdates,
  'POST updates/install': isUpdates,
  'GET modes': isModesView,
  'PUT modes/active': isModesView,
  'DELETE modes/active': isModesView,
  'PUT modes/schedule': isModesView,
  'GET settings/modes/{modeId}': isModeSettingsView,
  'PUT settings/modes/{modeId}': isModeSettingsView,
  'GET modes/tokens': isModeTokens,
  'POST modes/tokens': isModeTokenCreated,
  'DELETE modes/tokens/{tokenId}': null,
  'POST modes/suggested': isSuggestedSetupResult,
  'GET access-tokens': isAccessTokens,
  'POST access-tokens': isAccessTokenCreated,
  'PUT access-tokens/{tokenId}/expiry': isAccessToken,
  'POST access-tokens/{tokenId}/replacement': isAccessTokenCreated,
  'DELETE access-tokens/{tokenId}': null,
  'GET devices/{id}/clock': isCameraClock,
  'POST devices/{id}/clock/sync': isCameraClock,
  'GET devices/{id}/events': isCameraEventPath,
  'GET devices/{id}/health': isCameraHealth,
  'GET live-views': isLiveViewsResponse,
  'POST live-views': isLiveView,
  'POST live-views/{viewId}/duplicate': isLiveView,
  'PUT live-views/{viewId}': isLiveView,
  'DELETE live-views/{viewId}': null,
  'PUT live-views/order': isLiveOrder,
  'GET modules': isModuleList,
  'GET modules/{id}/data': isModuleData,
  'DELETE modules/{id}/data': null,
  'POST modules/{id}/models': null,
  'DELETE modules/{id}/models': null,
  'GET tier2/backlog': isTier2Backlog,
  'GET plates/reads': isPlateReadsPage,
  'GET plates/lists': isPlateListsResponse,
  'POST plates/lists': isPlateList,
  'PUT plates/lists/{id}': isPlateList,
  'DELETE plates/lists/{id}': null,
  'GET plates/lists/{id}/members': isPlateListMembersResponse,
  'POST plates/lists/{id}/members': isPlateListMember,
  'DELETE plates/lists/{id}/members/{identityId}': null,
  'GET plates/vehicles': isVehiclesResponse,
  'POST plates/vehicles': isVehicle,
  'PUT plates/vehicles/{id}': isVehicle,
  'DELETE plates/vehicles/{id}': null,
  'GET plates/static-places': isStaticPlacesResponse,
  'DELETE plates/static-places/{id}': null,
  'POST reindex': isReindexJob,
  'GET reindex/{id}': isReindexJob,
  'GET reindex': isReindexJobsPage,
  'POST reindex/{id}/cancel': isReindexJob,
  'GET reindex/stale': isReindexStaleResponse,
  'POST reindex/stale': isReindexJobsResponse,
  'POST faces/coverage': isFaceCoverageReport,
  'GET faces/coverage': isFaceCoverageReport,
  'GET faces/sightings': isFaceSightingsPage,
  'GET faces/lists': isFaceListsResponse,
  'POST faces/lists': isFaceList,
  'PUT faces/lists/{id}': isFaceList,
  'PUT faces/lists/{id}/cooldown': isFaceList,
  'DELETE faces/lists/{id}': null,
  'GET faces/lists/{id}/members': isFaceListMembersResponse,
  'POST faces/lists/{id}/members': isFaceListMember,
  'DELETE faces/lists/{id}/members/{identityId}': null,
  'GET faces/identities': isFaceIdentitiesResponse,
  'GET faces/seen': isFaceSeenResponse,
  'POST faces/identities': isFaceIdentity,
  'GET faces/identities/{id}': isFaceIdentity,
  'PUT faces/identities/{id}': isFaceIdentity,
  'DELETE faces/identities/{id}': null,
  'POST faces/identities/{id}/merge': isFaceIdentity,
  'POST faces/identities/{id}/samples': isFaceSample,
  'DELETE faces/identities/{id}/samples/{sampleId}': null,
  'GET faces/unknown-groups': isUnknownFaceGroupsResponse,
  'GET faces/unknown-groups/{id}/sightings': isUnknownFaceGroupSightingsPage,
  'POST faces/unknown-groups/{id}/split': isFaceGroupSplit,
  'POST faces/unknown-groups/{id}/name': isFaceGroupEnrolled,
  'POST faces/unknown-groups/{id}/samples': isFaceGroupEnrolled,
  'POST faces/photos/check': isFacePhotoCheck,
  'POST faces/photos/enrol': isFaceIdentity,
  'POST faces/sightings/{id}/lists': isFaceIdentity,
  'POST faces/sightings/{id}/not-person': isFaceSightingAnswer,
  'POST faces/sightings/{id}/move': isFaceSightingAnswer,
  'POST faces/sightings/{id}/verdict': null,
  'GET faces/calibration': isFaceCalibration,
  'POST faces/calibration/accept': isFaceCalibration,
  'GET privacy/presets': isPrivacyPresets,
  'POST smart-search/search': isSmartSearchAnswer,
  'GET smart-search/objects/{id}': isSmartSearchObject,
  'GET smart-search/scenes/{id}': isSmartSearchScene,
  'GET smart-search/vocabulary': isSmartSearchVocabulary,
  'GET filters': isSavedFilterList,
  'POST filters': isSavedFilter,
  'GET filters/places': isFilterPlaceList,
  'PUT filters/places': isFilterPlaceList,
  'GET filters/{id}': isSavedFilter,
  'PUT filters/{id}': isSavedFilter,
  'DELETE filters/{id}': null,
  'GET filters/{id}/preview': isFilterPreview,
  'POST filters/preview': isFilterPreview,
  'GET filters/{id}/subscription': isMyFilterSubscription,
  'PUT filters/{id}/subscription': isFilterSubscription,
  'DELETE filters/{id}/subscription': null,
  'GET subscriptions': isFilterSubscriptionList,
  'GET subscriptions/mine': isFilterSubscriptionList,
  'GET filters/summary': isFilterSummaryList,
  'GET filters/notifying': isCameraFilters,
  'POST subscriptions': isFilterSubscription,
  'DELETE subscriptions/{id}': null,
  'GET filters/{id}/audience': isFilterAudience,
  'PUT filters/{id}/audience': isFilterAudience,
  'GET filters/{id}/rules': isFilterRuleList,
  'POST filters/{id}/rules': isFilterRule,
  'PUT filters/{id}/rules/{ruleId}': isFilterRule,
  'DELETE filters/{id}/rules/{ruleId}': null,
  'GET notice-log': isNoticeLogPage,
  'GET events/{id}/explain': isEventExplain,
  'GET subscriptions/mine/activity': isSubscriptionActivityList,
  'POST subscriptions/{id}/test': isSubscriptionTest,
  'POST devices/{id}/replay': isReplayStarted,
  'DELETE devices/{id}/replay/{replayId}': null,
};

/** A 403 that says the password must be changed first: the session is as good as lost for the app, which must ask who is signed in again. */
function isPasswordChangeRequired(parsed: unknown): boolean {
  return (
    typeof parsed === 'object' &&
    parsed !== null &&
    (parsed as { type?: unknown }).type === PROBLEM_PASSWORD_CHANGE_REQUIRED
  );
}

/** `Retry-After` is a number of seconds or an HTTP date; only the first is kept. */
function retryAfterOf(header: string | null): number | undefined {
  return header !== null && /^\d+$/.test(header.trim()) ? Number(header) : undefined;
}

/** A WebSocket needs an absolute address; it is the page's own origin, with the socket scheme. */
function socketUrl(path: string): string {
  const url = new URL(path, document.baseURI);
  url.protocol = url.protocol === 'https:' ? 'wss:' : 'ws:';
  return url.toString();
}

/** The query parameters that are set, as strings; undefined ones are left out. */
function queryOf(query: object): Record<string, string> {
  return Object.fromEntries(
    Object.entries(query)
      .filter(([, value]) => value !== undefined)
      .map(([name, value]) => [name, String(value)]),
  );
}

/** The event list's query: `camera` once for each of `cameras`, as the server takes a set. */
function eventsQuery(query: EventQuery): URLSearchParams {
  const { cameras, severity, notKind, ...single } = query;
  const search = new URLSearchParams(queryOf(single));
  for (const camera of cameras ?? []) search.append('camera', camera);
  for (const each of severity ?? []) search.append('severity', each);
  for (const each of notKind ?? []) search.append('notKind', each);
  return search;
}

/** The page of `GET feed`: `before` is the last row's id of the page before. */
export interface FeedPageQuery {
  reviewed?: 'unreviewed' | 'all';
  from?: string;
  to?: string;
  before?: string;
  limit?: number;
  /** A saved filter's id: the rows' events must also pass it. 404 when the user may not use it. */
  filter?: string;
  /** "Every day from 20:00 to 02:30" on the box's clock (`HH:mm`, both or neither), as the search takes it. */
  timeOfDayFrom?: string;
  timeOfDayTo?: string;
}

/**
 * The one filter of the feed as a query: each list a repeatable parameter, its leave-out list the
 * same name with `not`; a zone by name is `name:<name>`.
 */
export function feedFilterQuery(filter: FeedFilter): URLSearchParams {
  const query = new URLSearchParams();
  const lists: [string, RulePick | undefined][] = [
    ['camera', filter.cameras],
    ['label', filter.labels],
    ['source', filter.sources],
    ['kind', filter.kinds],
    ['rule', filter.rules],
  ];
  const not = (name: string) => `not${name.charAt(0).toUpperCase()}${name.slice(1)}`;
  for (const [name, pick] of lists) {
    for (const value of pick?.include ?? []) query.append(name, value);
    for (const value of pick?.leaveOut ?? []) query.append(not(name), value);
  }
  const zone = (pick: RuleZonePick) => pick.id ?? `name:${pick.name ?? ''}`;
  for (const pick of filter.zones?.include ?? []) query.append('zone', zone(pick));
  for (const pick of filter.zones?.leaveOut ?? []) query.append('notZone', zone(pick));
  if (filter.urgency) query.set('urgency', filter.urgency);
  if (filter.saved !== undefined) query.set('filter', filter.saved);
  return query;
}

/** The header that names this tab to the box's PTZ (`PtzApi.ClientHeader`). */
export const PTZ_CLIENT_HEADER = 'X-Bullseye-Ptz-Client';

/** This tab's name for the PTZ: made once per page, never stored. Not a secret; it grants nothing. */
export const PTZ_CLIENT_ID = (() => {
  const random = (): string => Math.random().toString(36).slice(2, 10);
  try {
    return globalThis.crypto.randomUUID();
  } catch {
    // Not a secure origin (a box on plain HTTP): any unlikely-to-repeat name does.
    return `${random()}-${random()}-${Date.now().toString(36)}`;
  }
})();

/**
 * The one way a JSON route is called: `headers` go on every request (the share client's token),
 * and a 401 tells `onSessionLost`, when given.
 */
function createCaller(
  send: Fetch,
  baseUrl: string,
  headers: Readonly<Record<string, string>>,
  onSessionLost?: () => void,
  onReachability?: (found: Reachability) => void,
) {
  return async function call<Key extends RouteKey>(
    route: Key,
    id: string | null,
    body: ApiRoutes[Key]['request'],
    query?: Record<string, string> | URLSearchParams,
    role?: string,
    signal?: AbortSignal,
  ): Promise<ApiRoutes[Key]['response']> {
    const [method = 'GET', template = ''] = route.split(' ');
    // A route has at most two parameters: the first takes `id`, the second `role` (a stream's
    // `{role}`, a preset's `{key}`, a clip's `{clipId}`, and so on).
    let slot = 0;
    const path = template.replace(/\{\w+\}/g, () =>
      encodeURIComponent((slot++ === 0 ? id : role) ?? ''),
    );
    const text = new URLSearchParams(query).toString();
    const search = text === '' ? '' : `?${text}`;

    // A PTZ command says which tab it comes from: every control of one tab is one holder of the camera.
    const ptz = template.includes('/ptz/');
    // A file goes as it is (a model's upload, a test picture's rows), a form as a form (a photo's
    // pixels, whose boundary the browser writes); every other body is JSON.
    const raw = body instanceof Blob;
    const form = body instanceof FormData;
    let response: Response;
    try {
      response = await send(`${baseUrl}/${path}${search}`, {
        method,
        headers: {
          Accept: 'application/json',
          ...headers,
          ...(ptz ? { [PTZ_CLIENT_HEADER]: PTZ_CLIENT_ID } : {}),
          ...(body === undefined || form
            ? {}
            : { 'Content-Type': raw ? 'application/octet-stream' : 'application/json' }),
        },
        body: body === undefined ? undefined : raw || form ? body : JSON.stringify(body),
        signal,
        // A Stop sent as the tab closes still reaches the box.
        ...(route === 'POST devices/{id}/ptz/stop' ? { keepalive: true } : {}),
      });
    } catch (cause) {
      if (!isCalledOff(cause, signal)) onReachability?.('unreachable');
      throw new NetworkError(cause);
    }

    if (!response.ok) {
      const parsed: unknown = await response.json().catch(() => null);
      if (response.status === 401 || (response.status === 403 && isPasswordChangeRequired(parsed)))
        onSessionLost?.();
      const gateway = isGatewayAnswer(response.status, parsed);
      onReachability?.(gateway ? 'gateway' : 'reached');
      throw new ApiError(
        toProblem(parsed, response.status),
        retryAfterOf(response.headers.get('Retry-After')),
        gateway,
      );
    }
    onReachability?.('reached');

    const isExpected: Guard<ApiRoutes[Key]['response']> | null = SHAPES[route];
    if (isExpected === null) return undefined;

    let parsed: unknown;
    try {
      parsed = await response.json();
    } catch (cause) {
      throw new MalformedResponseError(route, cause);
    }
    if (!isExpected(parsed)) throw new MalformedResponseError(route);
    return parsed;
  };
}

/** A segment's address, `start` as Unix milliseconds; a start that is no time is a programming error. */
/** A segment answer from a server that predates audio has no `audio` key: it reads as no audio. */
function withAudio(segment: RecordedSegment): RecordedSegment {
  return { ...segment, audio: segment.audio ?? null };
}

function segmentFile(start: string): string {
  const at = Date.parse(start);
  if (Number.isNaN(at)) throw new RangeError('A segment start must be an ISO 8601 time');
  return `${at}.mp4`;
}

export function createShareClient(token: string, options: ApiClientOptions = {}): ShareClient {
  const send: Fetch = options.fetch ?? ((input, init) => fetch(input, init));
  const baseUrl = options.baseUrl ?? 'api/v1';
  const headers = Object.freeze({ [SHARE_HEADER]: token });
  // A share has no session to lose, so a 401 tells nobody.
  const call = createCaller(send, baseUrl, headers);
  return {
    headers,
    getSharedCase() {
      return call('GET shared', null, undefined);
    },
    async listSharedSegments(clipId) {
      const answer = await call('GET shared/clips/{clipId}/segments', clipId, undefined);
      return answer.items.map(withAudio);
    },
    sharedSegmentUrl(clipId, start) {
      return `${baseUrl}/shared/clips/${encodeURIComponent(clipId)}/recordings/${segmentFile(start)}`;
    },
    async requestSharedDownload() {
      return (await call('POST shared/download', null, undefined)).url;
    },
  };
}

export function createApiClient(options: ApiClientOptions = {}): ApiClient {
  const send: Fetch = options.fetch ?? ((input, init) => fetch(input, init));
  const baseUrl = options.baseUrl ?? 'api/v1';
  const call = createCaller(send, baseUrl, {}, options.onSessionLost, options.onReachability);

  return {
    getSession() {
      return call('GET session', null, undefined).then(withMe);
    },
    setUp(body) {
      return call('POST setup', null, body).then(withMe);
    },
    signIn(body) {
      return call('POST session', null, body).then(withMe);
    },
    signOut() {
      return call('DELETE session', null, undefined);
    },
    async listDevices() {
      return (await call('GET devices', null, undefined)).items.map(knownKind);
    },
    deleteDevice(deviceId, footage = 'keep') {
      return call(
        'DELETE devices/{id}',
        deviceId,
        undefined,
        footage === 'delete' ? { footage } : undefined,
      );
    },
    renameDevice(deviceId, body) {
      return call('PATCH devices/{id}', deviceId, body).then(knownKind);
    },
    replaceDeviceLogin(deviceId, body) {
      return call('PUT devices/{id}/login', deviceId, body);
    },
    trustDeviceCertificate(deviceId, body) {
      return call('POST devices/{id}/certificate', deviceId, body).then(knownKind);
    },
    getCoverage(deviceId, range, signal) {
      return call('GET devices/{id}/coverage', deviceId, undefined, range, undefined, signal);
    },
    async nextFootage(deviceId, { stream, after, count }) {
      const query: Record<string, string> = { stream, after };
      if (count !== undefined) query.count = String(count);
      return (await call('GET devices/{id}/footage/next', deviceId, undefined, query)).items;
    },
    async previousFootage(deviceId, { stream, before, count }) {
      const query: Record<string, string> = { stream, before };
      if (count !== undefined) query.count = String(count);
      return (await call('GET devices/{id}/footage/previous', deviceId, undefined, query)).items;
    },
    getFootageExtent(deviceId) {
      return call('GET devices/{id}/footage/extent', deviceId, undefined);
    },
    async listSegments(deviceId, query) {
      const answer = await call('GET devices/{id}/segments', deviceId, undefined, query);
      const found: SegmentList = answer.items.map(withAudio);
      if (answer.indexIncomplete === true) found.indexIncomplete = true;
      return found;
    },
    async listDiscoveredCameras() {
      return (await call('GET discovery/cameras', null, undefined)).items;
    },
    probeCamera(body) {
      return call('POST discovery/probe', null, body);
    },
    trustCameraCertificate(cameraId, body) {
      return call('POST discovery/cameras/{cameraId}/certificate', cameraId, body);
    },
    getScanNetworks() {
      return call('GET discovery/networks', null, undefined);
    },
    startScan(body) {
      return call('POST discovery/scan', null, body);
    },
    async getScan() {
      try {
        return await call('GET discovery/scan', null, undefined);
      } catch (error) {
        // No scan has run, or the last one was forgotten.
        if (error instanceof ApiError && error.status === 404) return null;
        throw error;
      }
    },
    cancelScan() {
      return call('DELETE discovery/scan', null, undefined);
    },
    startAdoption(body) {
      return call('POST adoptions', null, body);
    },
    startManualAdoption(body) {
      return call('POST adoptions/manual', null, body);
    },
    assignRoles(adoptionId, body) {
      return call('PUT adoptions/{id}/roles', adoptionId, body);
    },
    testAdoption(adoptionId) {
      return call('POST adoptions/{id}/test', adoptionId, undefined);
    },
    confirmAdoption(adoptionId, request) {
      return call('POST adoptions/{id}/confirm', adoptionId, request).then(knownKind);
    },
    cancelAdoption(adoptionId) {
      return call('DELETE adoptions/{id}', adoptionId, undefined);
    },
    getSettings() {
      return call('GET settings', null, undefined);
    },
    updateSettings(body) {
      return call('PATCH settings', null, body);
    },
    getCameraSettings(deviceId) {
      return call('GET devices/{id}/settings', deviceId, undefined);
    },
    updateCameraSettings(deviceId, body) {
      return call('PATCH devices/{id}/settings', deviceId, body);
    },
    async getReady() {
      await call('GET health/ready', null, undefined);
    },
    getHealth() {
      return call('GET health', null, undefined);
    },
    async listDeletedCameras() {
      return (await call('GET deleted-cameras', null, undefined)).items;
    },
    getDeletedCameraFootage(cameraId) {
      return call('GET deleted-cameras/{id}/footage', cameraId, undefined);
    },
    deleteDeletedCameraFootage(cameraId) {
      return call('DELETE deleted-cameras/{id}/footage', cameraId, undefined);
    },
    async getHealthProblems() {
      return (await call('GET health/problems', null, undefined)).items;
    },
    async dismissProblem(eventId) {
      await call('POST health/problems/{eventId}/dismiss', eventId, undefined);
    },
    getStreamEncoder(owner, role) {
      return 'device' in owner
        ? call('GET devices/{id}/streams/{role}/encoder', owner.device, undefined, undefined, role)
        : call(
            'GET adoptions/{id}/streams/{role}/encoder',
            owner.adoption,
            undefined,
            undefined,
            role,
          );
    },
    setStreamEncoder(owner, role, change) {
      return 'device' in owner
        ? call('PUT devices/{id}/streams/{role}/encoder', owner.device, change, undefined, role)
        : call(
            'PUT adoptions/{id}/streams/{role}/encoder',
            owner.adoption,
            change,
            undefined,
            role,
          );
    },
    async followWantedVideoCodecs(deviceId, role) {
      await call(
        'DELETE devices/{id}/streams/{role}/encoder/by-hand',
        deviceId,
        undefined,
        undefined,
        role,
      );
    },
    getStreamStats(deviceId, role) {
      return call('GET devices/{id}/streams/{role}/stats', deviceId, undefined, undefined, role);
    },
    getPtzCapabilities(deviceId) {
      return call('GET devices/{id}/ptz/capabilities', deviceId, undefined);
    },
    movePtz(deviceId, move, signal) {
      return call('POST devices/{id}/ptz/move', deviceId, move, undefined, undefined, signal);
    },
    stopPtz(deviceId, letGo) {
      return call(
        'POST devices/{id}/ptz/stop',
        deviceId,
        undefined,
        letGo === true ? { letGo: 'true' } : undefined,
      );
    },
    centerPtz(deviceId, request) {
      return call('POST devices/{id}/ptz/center', deviceId, request);
    },
    zoomPtz(deviceId, request) {
      return call('POST devices/{id}/ptz/zoom', deviceId, request);
    },
    nudgePtz(deviceId, request) {
      return call('POST devices/{id}/ptz/nudge', deviceId, request);
    },
    listPtzPresets(deviceId) {
      return call('GET devices/{id}/ptz/presets', deviceId, undefined);
    },
    savePtzPreset(deviceId, name, slot) {
      return call(
        'POST devices/{id}/ptz/presets',
        deviceId,
        slot === undefined || slot === '' ? { name } : { name, slot },
      );
    },
    renamePtzPreset(deviceId, key, name) {
      return call('PATCH devices/{id}/ptz/presets/{key}', deviceId, { name }, undefined, key);
    },
    deletePtzPreset(deviceId, key, force = false) {
      return call(
        'DELETE devices/{id}/ptz/presets/{key}',
        deviceId,
        undefined,
        force ? { force: 'true' } : undefined,
        key,
      );
    },
    rewritePtzPreset(deviceId, key, force = false) {
      return call(
        'POST devices/{id}/ptz/presets/{key}/rewrite',
        deviceId,
        undefined,
        force ? { force: 'true' } : undefined,
        key,
      );
    },
    goToPtzPreset(deviceId, key) {
      return call('POST devices/{id}/ptz/presets/{key}/go', deviceId, undefined, undefined, key);
    },
    goPtzHome(deviceId) {
      return call('POST devices/{id}/ptz/home/go', deviceId, undefined);
    },
    setPtzHome(deviceId, force = false) {
      return call(
        'POST devices/{id}/ptz/home/set',
        deviceId,
        undefined,
        force ? { force: 'true' } : undefined,
      );
    },
    testPtz(deviceId, consent) {
      return call('POST devices/{id}/ptz/self-test', deviceId, { consent });
    },
    measurePtzResponse(deviceId) {
      return call('POST devices/{id}/ptz/response/measure', deviceId, undefined);
    },
    resetPtzSteps(deviceId) {
      return call('POST devices/{id}/ptz/steps/reset', deviceId, undefined);
    },
    followPtz(deviceId, x, y) {
      return call('POST devices/{id}/ptz/follow', deviceId, { x, y });
    },
    async stopPtzFollow(deviceId) {
      await call('POST devices/{id}/ptz/follow/stop', deviceId, undefined);
    },
    getPtzFollow(deviceId) {
      return call('GET devices/{id}/ptz/follow', deviceId, undefined);
    },
    getCameraFollowRule(deviceId) {
      return call('GET devices/{id}/ptz/follow/rule', deviceId, undefined);
    },
    setCameraFollowRule(deviceId, choice) {
      return call('PUT devices/{id}/ptz/follow/rule', deviceId, choice);
    },
    ptzFollowSocketUrl(deviceId) {
      return socketUrl(`${baseUrl}/devices/${encodeURIComponent(deviceId)}/ptz/follow/stream`);
    },
    startPtzCalibration(deviceId) {
      return call('POST devices/{id}/ptz/calibration/start', deviceId, undefined);
    },
    stepPtzCalibration(deviceId, axis, scale, refused, direction) {
      return call('POST devices/{id}/ptz/calibration/step', deviceId, {
        axis,
        ...(scale === undefined ? {} : { scale }),
        ...(refused === undefined ? {} : { refused }),
        ...(direction === undefined ? {} : { direction }),
      });
    },
    pointPtzCalibration(deviceId, axis, point, measured, averageWith) {
      return call('POST devices/{id}/ptz/calibration/point', deviceId, {
        axis,
        x: point.x,
        y: point.y,
        ...(measured === undefined ? {} : { measured }),
        ...(averageWith === undefined ? {} : { averageWith }),
      });
    },
    async endPtzCalibration(deviceId, refused) {
      await call(
        'POST devices/{id}/ptz/calibration/end',
        deviceId,
        refused === undefined ? undefined : { refused },
      );
    },
    liveUrl(deviceId, stream) {
      return socketUrl(`${baseUrl}/devices/${encodeURIComponent(deviceId)}/live/${stream}`);
    },
    previewUrl(adoptionId, stream) {
      return socketUrl(`${baseUrl}/adoptions/${encodeURIComponent(adoptionId)}/preview/${stream}`);
    },
    segmentUrl(deviceId, stream, start) {
      return `${baseUrl}/devices/${encodeURIComponent(deviceId)}/recordings/${stream}/${segmentFile(start)}`;
    },
    getCameraAudio(deviceId) {
      return call('GET devices/{id}/audio', deviceId, undefined);
    },
    refreshCameraAudio(deviceId) {
      return call('POST devices/{id}/audio/refresh', deviceId, undefined);
    },
    getAudioEncoder(deviceId, role) {
      return call(
        'GET devices/{id}/streams/{role}/audio-encoder',
        deviceId,
        undefined,
        undefined,
        role,
      );
    },
    putAudioEncoder(deviceId, role, values) {
      return call(
        'PUT devices/{id}/streams/{role}/audio-encoder',
        deviceId,
        values,
        undefined,
        role,
      );
    },
    liveAudioUrl(deviceId, role, codec, fromMs) {
      const query = new URLSearchParams(
        fromMs === undefined ? { codec } : { codec, from: String(fromMs) },
      ).toString();
      return socketUrl(
        `${baseUrl}/devices/${encodeURIComponent(deviceId)}/live/${role}/audio?${query}`,
      );
    },
    talkUrl(deviceId) {
      return socketUrl(`${baseUrl}/devices/${encodeURIComponent(deviceId)}/talk`);
    },
    recordingUrl(deviceId, role, startMs, view) {
      // Without a view this is today's address, built by `segmentUrl` itself.
      const plain = `${baseUrl}/devices/${encodeURIComponent(deviceId)}/recordings/${role}/${segmentFile(new Date(startMs).toISOString())}`;
      if (view === undefined) return plain;
      const query = new URLSearchParams({
        tracks: view.tracks,
        audio: view.audio,
        ...(view.after === undefined ? {} : { after: String(view.after) }),
      });
      return `${plain}?${query.toString()}`;
    },

    changePassword(currentPassword, newPassword) {
      return call('PUT session/password', null, { currentPassword, newPassword });
    },
    async listUsers() {
      return (await call('GET users', null, undefined)).items;
    },
    async listUserFeatures() {
      return (await call('GET users/features', null, undefined)).items;
    },
    createUser(request) {
      return call('POST users', null, request);
    },
    updateUser(userId, request) {
      return call('PATCH users/{userId}', userId, request);
    },
    deleteUser(userId) {
      return call('DELETE users/{userId}', userId, undefined);
    },
    reinviteUser(userId) {
      return call('POST users/{userId}/invite', userId, undefined);
    },
    setUserPassword(userId, newPassword) {
      return call('PUT users/{userId}/password', userId, { newPassword });
    },
    inspectInvite(token) {
      return call('POST invites/inspect', null, { token });
    },
    acceptInvite(token, password) {
      return call('POST invites/accept', null, { token, password });
    },
    listEventsPage(query) {
      return call('GET events', null, undefined, eventsQuery(query));
    },
    async listEvents(query) {
      return (await call('GET events', null, undefined, eventsQuery(query))).items;
    },
    eventsSocketUrl() {
      return socketUrl(`${baseUrl}/events/stream`);
    },
    async listAudit(query) {
      return (await call('GET logs/audit', null, undefined, queryOf(query))).items;
    },
    getNotificationRules() {
      return call('GET notifications/rules', null, undefined);
    },
    putNotificationRules(rules, cameras) {
      return call('PUT notifications/rules', null, { rules, cameras });
    },
    testNotification(channel) {
      return call('POST notifications/test', null, { channel });
    },
    async getPushKey() {
      return (await call('GET notifications/push/key', null, undefined)).publicKey;
    },
    async pushContactSet() {
      return (await call('GET notifications/push/key', null, undefined)).contactSet;
    },
    async listPushDevices() {
      return (await call('GET notifications/push/subscriptions', null, undefined)).items;
    },
    addPushDevice(subscription) {
      return call('POST notifications/push/subscriptions', null, subscription);
    },
    removePushDevice(subscriptionId) {
      return call(
        'DELETE notifications/push/subscriptions/{subscriptionId}',
        subscriptionId,
        undefined,
      );
    },
    renamePushDevice(subscriptionId, label) {
      return call('PATCH notifications/push/subscriptions/{subscriptionId}', subscriptionId, {
        label,
      });
    },
    testPushDevice(subscriptionId) {
      return call(
        'POST notifications/push/subscriptions/{subscriptionId}/test',
        subscriptionId,
        undefined,
      );
    },
    getDelivery() {
      return call('GET notifications/delivery', null, undefined);
    },
    putDelivery(request) {
      return call('PUT notifications/delivery', null, request);
    },
    async putMyEmail(email) {
      return (await call('PUT notifications/email', null, { email })).email;
    },
    getUserDelivery(userId) {
      return call('GET users/{userId}/delivery', userId, undefined);
    },
    getPreferences() {
      return call('GET me/preferences', null, undefined);
    },
    putPreferences(request) {
      return call('PUT me/preferences', null, request);
    },
    getMailServer() {
      return call('GET notifications/mail', null, undefined);
    },
    putMailServer(request) {
      return call('PUT notifications/mail', null, request);
    },
    deleteMailServer() {
      return call('DELETE notifications/mail', null, undefined);
    },
    async listCases() {
      return (await call('GET cases', null, undefined)).items;
    },
    createCase(title) {
      return call('POST cases', null, { title });
    },
    getCase(caseId) {
      return call('GET cases/{caseId}', caseId, undefined);
    },
    updateCase(caseId, change) {
      return call('PATCH cases/{caseId}', caseId, change);
    },
    deleteCase(caseId) {
      return call('DELETE cases/{caseId}', caseId, undefined);
    },
    addClip(caseId, clip) {
      return call('POST cases/{caseId}/clips', caseId, clip);
    },
    updateClip(caseId, clipId, change) {
      return call('PATCH cases/{caseId}/clips/{clipId}', caseId, change, undefined, clipId);
    },
    removeClip(caseId, clipId) {
      return call('DELETE cases/{caseId}/clips/{clipId}', caseId, undefined, undefined, clipId);
    },
    caseDownloadUrl(caseId) {
      return `${baseUrl}/cases/${encodeURIComponent(caseId)}/download`;
    },
    async downloadClip(deviceId, range, signal) {
      const search = new URLSearchParams({
        from: range.from,
        to: range.to,
        ...(range.stream === undefined ? {} : { stream: range.stream }),
      }).toString();
      let response: Response;
      try {
        response = await send(`${baseUrl}/devices/${encodeURIComponent(deviceId)}/clip?${search}`, {
          method: 'GET',
          headers: { Accept: 'video/mp4, application/problem+json' },
          signal,
        });
      } catch (cause) {
        if (!isCalledOff(cause, signal)) options.onReachability?.('unreachable');
        throw new NetworkError(cause);
      }
      if (!response.ok) {
        const parsed: unknown = await response.json().catch(() => null);
        if (response.status === 401) options.onSessionLost?.();
        const gateway = isGatewayAnswer(response.status, parsed);
        options.onReachability?.(gateway ? 'gateway' : 'reached');
        throw new ApiError(
          toProblem(parsed, response.status),
          retryAfterOf(response.headers.get('Retry-After')),
          gateway,
        );
      }
      options.onReachability?.('reached');
      const named = /filename="?([^";]+)"?/.exec(
        response.headers.get('Content-Disposition') ?? '',
      )?.[1];
      // The stream the file holds: the box takes the other where the one asked for is not kept.
      const held = response.headers.get('X-Bullseye-Stream');
      let blob: Blob;
      try {
        blob = await response.blob();
      } catch (cause) {
        // The box sent the start of the file, then the connection ended (or the box cut it off).
        throw new DownloadBrokenError(cause);
      }
      return {
        blob,
        fileName: named ?? 'clip.mp4',
        ...(held === 'main' || held === 'sub' ? { stream: held } : {}),
      };
    },
    createShare(caseId, expiresIn, maxViewers) {
      return call('POST cases/{caseId}/shares', caseId, { expiresIn, maxViewers });
    },
    revokeShare(caseId, shareId) {
      return call('DELETE cases/{caseId}/shares/{shareId}', caseId, undefined, undefined, shareId);
    },
    getNetwork() {
      return call('GET network', null, undefined);
    },
    localCaUrl() {
      return `${baseUrl}/network/ca.crt`;
    },
    async checkNetwork() {
      return (await call('POST network/check', null, undefined)).checks;
    },
    getBoxTime() {
      return call('GET time', null, undefined);
    },
    getUpdates() {
      return call('GET updates', null, undefined);
    },
    checkForUpdates() {
      return call('POST updates/check', null, undefined);
    },
    installUpdate(target) {
      return call('POST updates/install', null, { target });
    },
    getModes() {
      return call('GET modes', null, undefined);
    },
    switchMode(mode, hold) {
      return call('PUT modes/active', null, { mode, hold });
    },
    backToSchedule() {
      return call('DELETE modes/active', null, undefined);
    },
    saveModeSchedule(hours) {
      return call('PUT modes/schedule', null, { hours });
    },
    getModeSettings(modeId) {
      return call('GET settings/modes/{modeId}', modeId, undefined);
    },
    saveModeSettings(modeId, values) {
      return call('PUT settings/modes/{modeId}', modeId, { values });
    },
    async listModeTokens() {
      return (await call('GET modes/tokens', null, undefined)).items;
    },
    createModeToken(name) {
      return call('POST modes/tokens', null, { name });
    },
    async revokeModeToken(tokenId) {
      await call('DELETE modes/tokens/{tokenId}', tokenId, undefined);
    },
    async listAccessTokens() {
      return (await call('GET access-tokens', null, undefined)).items;
    },
    createAccessToken(request) {
      return call('POST access-tokens', null, request);
    },
    extendAccessToken(tokenId, expiresInDays) {
      return call('PUT access-tokens/{tokenId}/expiry', tokenId, { expiresInDays });
    },
    replaceAccessToken(tokenId, request) {
      return call('POST access-tokens/{tokenId}/replacement', tokenId, request);
    },
    async revokeAccessToken(tokenId) {
      await call('DELETE access-tokens/{tokenId}', tokenId, undefined);
    },
    accessTokensOpenApiUrl() {
      return `${baseUrl}/access-tokens/openapi.json`;
    },
    setUpModesAsSuggested(pick) {
      return call('POST modes/suggested', null, pick);
    },
    getCameraClock(cameraId) {
      return call('GET devices/{id}/clock', cameraId, undefined);
    },
    syncCameraClock(cameraId) {
      return call('POST devices/{id}/clock/sync', cameraId, undefined);
    },
    getCameraEventPath(cameraId) {
      return call('GET devices/{id}/events', cameraId, undefined);
    },
    getCameraHealth(cameraId, range) {
      return call('GET devices/{id}/health', cameraId, undefined, { range });
    },
    async listEventKinds() {
      return (await call('GET events/kinds', null, undefined)).items;
    },
    async listCountedEvents() {
      return (await call('GET events/counted', null, undefined)).items;
    },
    listLiveViews() {
      return call('GET live-views', null, undefined);
    },
    createLiveView(request) {
      return call('POST live-views', null, request);
    },
    duplicateLiveView(viewId) {
      return call('POST live-views/{viewId}/duplicate', viewId, undefined);
    },
    saveLiveView(viewId, request) {
      return call('PUT live-views/{viewId}', viewId, request);
    },
    deleteLiveView(viewId) {
      return call('DELETE live-views/{viewId}', viewId, undefined);
    },
    saveLiveOrder(order) {
      return call('PUT live-views/order', null, { order });
    },
    searchEvents(query) {
      const { cameras, sources, types, lists, people, unknownFaces, ...single } = query;
      const search = new URLSearchParams(queryOf(single));
      for (const camera of cameras ?? []) search.append('camera', camera);
      for (const source of sources ?? []) search.append('source', source);
      for (const type of types ?? []) search.append('type', type);
      for (const list of lists ?? []) search.append('list', list);
      for (const person of people ?? []) search.append('person', person);
      if (unknownFaces === true) search.append('unknownFaces', 'true');
      return call('GET search/events', null, undefined, search);
    },
    getEventHit(eventId) {
      return call('GET search/events/{id}', eventId, undefined);
    },
    getFootageDays(deviceId, range) {
      return call('GET devices/{id}/footage/days', deviceId, undefined, { ...range });
    },
    footageStillUrl(deviceId, atMs, stream = 'sub') {
      return `${baseUrl}/devices/${encodeURIComponent(deviceId)}/footage/still?at=${String(Math.trunc(atMs))}&stream=${stream}`;
    },
    footageKeyframesUrl(deviceId, moments, stream = 'sub') {
      const at = moments.map((moment) => String(Math.trunc(moment))).join(',');
      return `${baseUrl}/devices/${encodeURIComponent(deviceId)}/footage/keyframes?at=${at}&stream=${stream}`;
    },
    getZones(deviceId) {
      return call('GET devices/{id}/zones', deviceId, undefined);
    },
    async getPrivacyMasks(deviceId) {
      return (await call('GET devices/{id}/privacy-masks', deviceId, undefined)).masks;
    },
    putZones(deviceId, zones) {
      return call('PUT devices/{id}/zones', deviceId, zones);
    },
    snapshotUrl(deviceId, width) {
      const search = width === undefined ? '' : `?width=${String(width)}`;
      return `${baseUrl}/devices/${encodeURIComponent(deviceId)}/snapshot${search}`;
    },
    bestFrameUrl(objectId, width) {
      const search = width === undefined ? '' : `?width=${String(width)}`;
      return `${baseUrl}/objects/${encodeURIComponent(objectId)}/best-frame${search}`;
    },
    clearWrongDetections() {
      return call('DELETE intelligence/wrong-detections', null, undefined);
    },
    getIntelligence() {
      return call('GET intelligence', null, undefined);
    },
    getModelLibrary() {
      return call('GET intelligence/models', null, undefined);
    },
    downloadModel(name) {
      return call('POST intelligence/models/{name}/download', name, undefined);
    },
    stopModelDownload(name) {
      return call('DELETE intelligence/models/{name}/download', name, undefined);
    },
    linkModel(name, request) {
      return call('POST intelligence/models/{name}/link', name, request);
    },
    getModelLink(name) {
      return call('GET intelligence/models/{name}/link', name, undefined);
    },
    stopModelLink(name) {
      return call('DELETE intelligence/models/{name}/link', name, undefined);
    },
    uploadModel(name, file, family, signal) {
      return call(
        'PUT intelligence/models/{name}',
        name,
        file,
        family ? { family } : undefined,
        undefined,
        signal,
      );
    },
    confirmModel(name) {
      return call('POST intelligence/models/{name}/confirm', name, undefined);
    },
    removeModel(name) {
      return call('DELETE intelligence/models/{name}', name, undefined);
    },
    testModel(name, width, height, bgr) {
      return call('POST intelligence/models/{name}/test', name, new Blob([bgr]), {
        width: String(width),
        height: String(height),
      });
    },
    listAlertRules() {
      return call('GET alert-rules', null, undefined);
    },
    createAlertRule(rule) {
      return call('POST alert-rules', null, rule);
    },
    updateAlertRule(ruleId, rule) {
      return call('PUT alert-rules/{id}', ruleId, rule);
    },
    deleteAlertRule(ruleId) {
      return call('DELETE alert-rules/{id}', ruleId, undefined);
    },
    orderAlertRules(ids) {
      return call('PUT alert-rules/order', null, { ids });
    },
    previewAlertRule(rule) {
      return call('POST alert-rules/preview', null, rule);
    },
    getAlertRuleSummary(ruleId) {
      return call('GET alert-rules/{id}/summary', ruleId, undefined);
    },
    muteAlertRule(ruleId, minutes) {
      return call('PUT alert-rules/{id}/mute', ruleId, { minutes });
    },
    unmuteAlertRule(ruleId) {
      return call('DELETE alert-rules/{id}/mute', ruleId, undefined);
    },
    getFeed(show, filter = {}, page = {}) {
      const query = feedFilterQuery(filter);
      query.set('show', show);
      for (const [name, value] of Object.entries(page)) {
        if (value !== undefined) query.set(name, String(value));
      }
      return call('GET feed', null, undefined, query);
    },
    getUnreviewedCount() {
      return call('GET feed/unreviewed-count', null, undefined);
    },
    setAlertReviewed(alertId, reviewed) {
      return call(
        reviewed ? 'PUT feed/{alertId}/reviewed' : 'DELETE feed/{alertId}/reviewed',
        alertId,
        undefined,
      );
    },
    markFeedReviewed(request, filter) {
      return call(
        'POST feed/reviewed',
        null,
        request,
        filter === undefined ? undefined : { filter },
      );
    },
    async setFalseAlarm(alertId, falseAlarm) {
      if (falseAlarm) return call('POST feed/{alertId}/false-alarm', alertId, undefined);
      await call('DELETE feed/{alertId}/false-alarm', alertId, undefined);
      return undefined;
    },
    getAlertWhy(alertId) {
      return call('GET feed/{alertId}/why', alertId, undefined);
    },
    listFeedViews() {
      return call('GET feed-views', null, undefined);
    },
    createFeedView(view) {
      return call('POST feed-views', null, view);
    },
    updateFeedView(viewId, view) {
      return call('PUT feed-views/{id}', viewId, view);
    },
    deleteFeedView(viewId) {
      return call('DELETE feed-views/{id}', viewId, undefined);
    },
    orderFeedViews(ids) {
      return call('PUT feed-views/order', null, { ids });
    },
    getSystemMetrics(range, since) {
      const query = new URLSearchParams({ range });
      if (since !== undefined) query.set('since', String(Math.trunc(since)));
      return call('GET system/metrics', null, undefined, query);
    },
    getSystemCodecs() {
      return call('GET system/codecs', null, undefined);
    },
    getAiLoad() {
      return call('GET system/ai-load', null, undefined);
    },
    getAiLoadSeries(source, metric) {
      const query = new URLSearchParams({ source });
      if (metric !== undefined) query.set('metric', metric);
      return call('GET system/ai-load/series', null, undefined, query);
    },
    listModules() {
      return call('GET modules', null, undefined);
    },
    getModuleData(moduleId) {
      return call('GET modules/{id}/data', moduleId, undefined);
    },
    downloadModuleModels(moduleId, size) {
      return call('POST modules/{id}/models', moduleId, undefined, { size: String(size) });
    },
    stopModuleModels(moduleId) {
      return call('DELETE modules/{id}/models', moduleId, undefined);
    },
    deleteModuleData(moduleId, dependents) {
      return call('DELETE modules/{id}/data', moduleId, undefined, {
        confirm: moduleId,
        ...(dependents === undefined ? {} : { dependents: String(dependents) }),
      });
    },
    getTier2Backlog() {
      return call('GET tier2/backlog', null, undefined);
    },
    listPlateReads(query = {}) {
      const { objects, ...single } = query;
      const asked = new URLSearchParams(queryOf(single));
      for (const object of objects ?? []) asked.append('object', object);
      return call('GET plates/reads', null, undefined, asked);
    },
    async listPlateLists() {
      return (await call('GET plates/lists', null, undefined)).items;
    },
    createPlateList(request) {
      return call('POST plates/lists', null, request);
    },
    savePlateList(listId, request) {
      return call('PUT plates/lists/{id}', listId, request);
    },
    deletePlateList(listId) {
      return call('DELETE plates/lists/{id}', listId, undefined);
    },
    async listPlateListMembers(listId) {
      return (await call('GET plates/lists/{id}/members', listId, undefined)).items;
    },
    addPlateListMember(listId, request) {
      return call('POST plates/lists/{id}/members', listId, request);
    },
    removePlateListMember(listId, identityId) {
      return call(
        'DELETE plates/lists/{id}/members/{identityId}',
        listId,
        undefined,
        undefined,
        identityId,
      );
    },
    async listVehicles() {
      return (await call('GET plates/vehicles', null, undefined)).items;
    },
    createVehicle(request) {
      return call('POST plates/vehicles', null, request);
    },
    saveVehicle(vehicleId, request) {
      return call('PUT plates/vehicles/{id}', vehicleId, request);
    },
    deleteVehicle(vehicleId) {
      return call('DELETE plates/vehicles/{id}', vehicleId, undefined);
    },
    async listStaticPlaces(camera) {
      const asked = new URLSearchParams(camera === undefined ? {} : { camera });
      return (await call('GET plates/static-places', null, undefined, asked)).items;
    },
    forgetStaticPlace(placeId) {
      return call('DELETE plates/static-places/{id}', placeId, undefined);
    },
    startReindex(request) {
      return call('POST reindex', null, request);
    },
    getReindex(jobId) {
      return call('GET reindex/{id}', jobId, undefined);
    },
    async listReindex() {
      return (await call('GET reindex', null, undefined)).items;
    },
    listReindexPage(query = {}) {
      return call('GET reindex', null, undefined, queryOf(query));
    },
    cancelReindex(jobId) {
      return call('POST reindex/{id}/cancel', jobId, undefined);
    },
    async getReindexStale() {
      return (await call('GET reindex/stale', null, undefined)).items;
    },
    async startStaleReindex(module) {
      return (await call('POST reindex/stale', null, { module })).items;
    },
    startFaceCoverage(request) {
      return call('POST faces/coverage', null, request);
    },
    getFaceCoverage() {
      return call('GET faces/coverage', null, undefined);
    },
    listFaceSightings(query = {}) {
      const { objects, ...single } = query;
      const search = new URLSearchParams(queryOf(single));
      for (const objectId of objects ?? []) search.append('object', objectId);
      return call('GET faces/sightings', null, undefined, search);
    },
    async listFaceLists() {
      return (await call('GET faces/lists', null, undefined)).items;
    },
    createFaceList(request) {
      return call('POST faces/lists', null, request);
    },
    saveFaceList(listId, request) {
      return call('PUT faces/lists/{id}', listId, request);
    },
    saveFaceListCooldown(listId, request) {
      return call('PUT faces/lists/{id}/cooldown', listId, request);
    },
    deleteFaceList(listId) {
      return call('DELETE faces/lists/{id}', listId, undefined);
    },
    async listFaceListMembers(listId) {
      return (await call('GET faces/lists/{id}/members', listId, undefined)).items;
    },
    addFaceListMember(listId, request) {
      return call('POST faces/lists/{id}/members', listId, request);
    },
    removeFaceListMember(listId, identityId) {
      return call(
        'DELETE faces/lists/{id}/members/{identityId}',
        listId,
        undefined,
        undefined,
        identityId,
      );
    },
    async listFaceIdentities() {
      return (await call('GET faces/identities', null, undefined)).items;
    },
    async listFacesSeen() {
      return (await call('GET faces/seen', null, undefined)).items;
    },
    createFaceIdentity(request) {
      return call('POST faces/identities', null, request);
    },
    getFaceIdentity(identityId) {
      return call('GET faces/identities/{id}', identityId, undefined);
    },
    saveFaceIdentity(identityId, request) {
      return call('PUT faces/identities/{id}', identityId, request);
    },
    deleteFaceIdentity(identityId) {
      return call('DELETE faces/identities/{id}', identityId, undefined, { confirm: identityId });
    },
    mergeFaceIdentity(identityId, request) {
      return call('POST faces/identities/{id}/merge', identityId, request);
    },
    addFaceSample(identityId, request) {
      return call('POST faces/identities/{id}/samples', identityId, request);
    },
    removeFaceSample(identityId, sampleId) {
      return call(
        'DELETE faces/identities/{id}/samples/{sampleId}',
        identityId,
        undefined,
        undefined,
        sampleId,
      );
    },
    listUnknownFaceGroups() {
      return call('GET faces/unknown-groups', null, undefined);
    },
    nameFaceGroup(groupId, request) {
      return call('POST faces/unknown-groups/{id}/name', groupId, request);
    },
    listUnknownFaceGroupSightings(groupId, query = {}) {
      return call('GET faces/unknown-groups/{id}/sightings', groupId, undefined, queryOf(query));
    },
    splitFaceGroup(groupId, request) {
      return call('POST faces/unknown-groups/{id}/split', groupId, request);
    },
    addFaceGroupToPerson(groupId, request) {
      return call('POST faces/unknown-groups/{id}/samples', groupId, request);
    },
    checkFacePhoto(photo) {
      const form = new FormData();
      form.append('width', String(photo.width));
      form.append('height', String(photo.height));
      form.append(
        'pixels',
        new Blob([photo.bgr], { type: 'application/octet-stream' }),
        'pixels.bgr',
      );
      return call('POST faces/photos/check', null, form);
    },
    enrolFacePhoto(request) {
      return call('POST faces/photos/enrol', null, request);
    },
    addFaceToList(sightingId, request) {
      return call('POST faces/sightings/{id}/lists', sightingId, request);
    },
    notFaceSighting(sightingId, request) {
      return call('POST faces/sightings/{id}/not-person', sightingId, request);
    },
    moveFaceSighting(sightingId, request) {
      return call('POST faces/sightings/{id}/move', sightingId, request);
    },
    setFaceVerdict(sightingId, verdict) {
      return call('POST faces/sightings/{id}/verdict', sightingId, { verdict });
    },
    getFaceCalibration() {
      return call('GET faces/calibration', null, undefined);
    },
    getPrivacyPresets() {
      return call('GET privacy/presets', null, undefined);
    },
    acceptFaceCalibration(threshold) {
      return call('POST faces/calibration/accept', null, { threshold });
    },
    smartSearch(request) {
      return call('POST smart-search/search', null, request);
    },
    getSmartSearchObject(objectId) {
      return call('GET smart-search/objects/{id}', objectId, undefined);
    },
    getSmartSearchScene(sceneId) {
      return call('GET smart-search/scenes/{id}', sceneId, undefined);
    },
    getSmartSearchVocabulary() {
      return call('GET smart-search/vocabulary', null, undefined);
    },
    listFilters() {
      return call('GET filters', null, undefined);
    },
    createFilter(draft) {
      return call('POST filters', null, draft);
    },
    getFilter(filterId) {
      return call('GET filters/{id}', filterId, undefined);
    },
    updateFilter(filterId, draft) {
      return call('PUT filters/{id}', filterId, draft);
    },
    deleteFilter(filterId) {
      return call('DELETE filters/{id}', filterId, undefined);
    },
    previewFilterDraft(conditions, signal) {
      return call('POST filters/preview', null, { conditions }, undefined, undefined, signal);
    },
    previewFilter(filterId, signal) {
      return call('GET filters/{id}/preview', filterId, undefined, undefined, undefined, signal);
    },
    listMySubscriptions() {
      return call('GET subscriptions/mine', null, undefined);
    },
    getFilterSummary() {
      return call('GET filters/summary', null, undefined);
    },
    listCameraFilters(cameraId) {
      return call('GET filters/notifying', null, undefined, { camera: cameraId });
    },
    getFilterPlaces() {
      return call('GET filters/places', null, undefined);
    },
    putFilterPlaces(places) {
      return call('PUT filters/places', null, places);
    },
    async getMyFilterSubscription(filterId) {
      return (await call('GET filters/{id}/subscription', filterId, undefined)).subscription;
    },
    readMyFilterSubscription(filterId) {
      return call('GET filters/{id}/subscription', filterId, undefined);
    },
    putMyFilterSubscription(filterId, draft) {
      return call('PUT filters/{id}/subscription', filterId, draft);
    },
    leaveMyFilterSubscription(filterId) {
      return call('DELETE filters/{id}/subscription', filterId, undefined);
    },
    listSubscriptions(query = {}) {
      return call('GET subscriptions', null, undefined, queryOf(query));
    },
    putSubscription(draft) {
      return call('POST subscriptions', null, draft);
    },
    deleteSubscription(subscriptionId) {
      return call('DELETE subscriptions/{id}', subscriptionId, undefined);
    },
    getFilterAudience(filterId) {
      return call('GET filters/{id}/audience', filterId, undefined);
    },
    setFilterAudience(filterId, draft) {
      return call('PUT filters/{id}/audience', filterId, draft);
    },
    listFilterRules(filterId) {
      return call('GET filters/{id}/rules', filterId, undefined);
    },
    addFilterRule(filterId, draft) {
      return call('POST filters/{id}/rules', filterId, draft);
    },
    changeFilterRule(filterId, ruleId, change) {
      return call('PUT filters/{id}/rules/{ruleId}', filterId, change, undefined, ruleId);
    },
    removeFilterRule(filterId, ruleId) {
      return call('DELETE filters/{id}/rules/{ruleId}', filterId, undefined, undefined, ruleId);
    },
    getNoticeLog(query = {}) {
      return call('GET notice-log', null, undefined, queryOf(query));
    },
    getMySubscriptionActivity() {
      return call('GET subscriptions/mine/activity', null, undefined);
    },
    testSubscription(subscriptionId) {
      return call('POST subscriptions/{id}/test', subscriptionId, undefined);
    },
    explainEvent(eventId, filterId, signal) {
      return call(
        'GET events/{id}/explain',
        eventId,
        undefined,
        queryOf({ filter: filterId }),
        undefined,
        signal,
      );
    },
    startReplay(cameraId, request, signal) {
      return call('POST devices/{id}/replay', cameraId, request, undefined, undefined, signal);
    },
    cancelReplay(cameraId, replayId) {
      return call(
        'DELETE devices/{id}/replay/{replayId}',
        cameraId,
        undefined,
        undefined,
        replayId,
      );
    },
    replaySocketUrl(replayId) {
      return socketUrl(`${baseUrl}/events/stream?replay=${encodeURIComponent(replayId)}`);
    },
  };
}
