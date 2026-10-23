import {
  isAdoption,
  isCoverage,
  isDevice,
  isDiscoveredCamera,
  isEncoderApplied,
  isStreamEncoder,
  isScan,
  isScanNetworks,
  isFootageExtent,
  isHealth,
  isListOf,
  isPtzAction,
  isPtzCapabilities,
  isPtzDeleted,
  isPtzPresets,
  isPtzSelfTest,
  isRecordedSegment,
  isSession,
  isSettings,
  isStreamTest,
  isTimeRange,
  knownKind,
  toProblem,
  type Guard,
} from './shapes';
import type {
  Adoption,
  ConfirmAdoptionRequest,
  ApiRoutes,
  AssignRolesRequest,
  Coverage,
  Credentials,
  Device,
  DiscoveredCamera,
  EncoderApplied,
  EncoderOwner,
  EncoderValues,
  FootageExtent,
  Health,
  ManualAdoptionRequest,
  ProbeCameraRequest,
  PtzAction,
  PtzCapabilities,
  PtzCenterRequest,
  PtzDeleted,
  PtzMoveRequest,
  PtzPresets,
  PtzSelfTest,
  PtzZoomRequest,
  Scan,
  ScanNetworks,
  StartScanRequest,
  TrustCertificateRequest,
  ProblemDetails,
  RecordedSegment,
  RenameDeviceRequest,
  ReplaceLoginRequest,
  RouteKey,
  Session,
  Settings,
  StartAdoptionRequest,
  StreamEncoder,
  StreamRole,
  StreamTest,
  TimeRange,
  UpdateSettingsRequest,
} from './types';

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

  constructor(problem: ProblemDetails, retryAfterSeconds?: number) {
    super(problem.title);
    this.name = 'ApiError';
    this.status = problem.status;
    this.problem = problem;
    this.retryAfterSeconds = retryAfterSeconds;
  }
}

/** The request got no answer: the box is off, unreachable, or the connection dropped. */
export class NetworkError extends Error {
  constructor(cause: unknown) {
    super('The server could not be reached', { cause });
    this.name = 'NetworkError';
  }
}

/** A 2xx answer that is not JSON or not the promised shape, such as a proxy's HTML page. */
export class MalformedResponseError extends Error {
  constructor(route: string, cause?: unknown) {
    super(`The answer to ${route} is not what the API promises`, { cause });
    this.name = 'MalformedResponseError';
  }
}

export interface ApiClient {
  /** Tells whether to show the first-run screen, the sign-in screen or the app. */
  getSession(): Promise<Session>;
  /** Makes the first admin account and signs in. Only works while no account exists. */
  setUp(request: Credentials): Promise<Session>;
  signIn(request: Credentials): Promise<Session>;
  signOut(): Promise<void>;
  listDevices(): Promise<Device[]>;
  /** Stops and forgets the camera. Its footage stays until retention removes it. */
  deleteDevice(deviceId: string): Promise<void>;
  /** Gives the camera another name; its id stays. */
  renameDevice(deviceId: string, request: RenameDeviceRequest): Promise<Device>;
  /** Gives the camera its login and stream addresses again. */
  replaceDeviceLogin(deviceId: string, request: ReplaceLoginRequest): Promise<void>;
  /** Trusts the certificate the camera presented instead of its trusted one, as the box saw it. */
  trustDeviceCertificate(deviceId: string, request: TrustCertificateRequest): Promise<Device>;
  getCoverage(deviceId: string, range: { from: string; to: string }): Promise<Coverage>;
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
  /** Every segment that overlaps the range, oldest first. */
  listSegments(
    deviceId: string,
    query: { stream: StreamRole; from: string; to: string },
  ): Promise<RecordedSegment[]>;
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
  /** What a camera stream's video encoder holds and offers, over ONVIF (admin). */
  getStreamEncoder(owner: EncoderOwner, role: StreamRole): Promise<StreamEncoder>;
  /** Sets the encoder and reads it back; the answer lists what the camera did not take as asked. */
  setStreamEncoder(
    owner: EncoderOwner,
    role: StreamRole,
    change: EncoderValues,
  ): Promise<EncoderApplied>;
  /** What the PTZ panel may offer for a camera; `hasPtz` false is "No PTZ". */
  getPtzCapabilities(deviceId: string): Promise<PtzCapabilities>;
  /** A continuous move (resend while the control is held); all zeros is a stop. */
  movePtz(deviceId: string, move: PtzMoveRequest, signal?: AbortSignal): Promise<PtzAction>;
  stopPtz(deviceId: string): Promise<PtzAction>;
  /** Brings the point clicked, `x` and `y` in 0..1 from the top left, to the middle of the picture. */
  centerPtz(deviceId: string, request: PtzCenterRequest): Promise<PtzAction>;
  zoomPtz(deviceId: string, request: PtzZoomRequest): Promise<PtzAction>;
  /** Reads the camera's presets now: ask when the panel opens. */
  listPtzPresets(deviceId: string): Promise<PtzPresets>;
  /** Saves a preset where the camera's capabilities say (`offer.saveStorage`). */
  savePtzPreset(deviceId: string, name: string): Promise<PtzAction>;
  /** Renames in Bullseye; nothing is written to the camera. */
  renamePtzPreset(deviceId: string, key: string, name: string): Promise<PtzPresets>;
  /** Deletes; without `force`, a preset that something uses is a 409 `PROBLEM_PTZ_PRESET_IN_USE` that lists the uses. */
  deletePtzPreset(deviceId: string, key: string, force?: boolean): Promise<PtzDeleted>;
  goToPtzPreset(deviceId: string, key: string): Promise<PtzAction>;
  goPtzHome(deviceId: string): Promise<PtzAction>;
  /** Sets home where the camera points; replacing a home that something uses (the move home after idle time) is a 409 `PROBLEM_PTZ_PRESET_IN_USE` unless `force`. */
  setPtzHome(deviceId: string, force?: boolean): Promise<PtzAction>;
  /** The PTZ self-test (admin): moves the camera and saves a test preset on it. Needs `consent: true`. */
  testPtz(deviceId: string, consent: boolean): Promise<PtzSelfTest>;
  /** The WebSocket address of a device's live stream, on this page's origin. */
  liveUrl(deviceId: string, stream: StreamRole): string;
  /** The WebSocket address of an adoption's preview while its test is open. */
  previewUrl(adoptionId: string, stream: StreamRole): string;
  /** The address of one segment file, relative like every API path. `start` is the segment's start. */
  segmentUrl(deviceId: string, stream: StreamRole, start: string): string;
}

export type Fetch = (input: string, init?: RequestInit) => Promise<Response>;

export interface ApiClientOptions {
  /** The transport. The development and test builds pass the mock here. */
  fetch?: Fetch;
  /** Relative by default, so the app works under any base path. */
  baseUrl?: string;
  /** Called when the server answers 401: the session ended. The call still fails with its ApiError. */
  onSessionLost?: () => void;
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
  'GET devices/{id}/streams/{role}/encoder': isStreamEncoder,
  'PUT devices/{id}/streams/{role}/encoder': isEncoderApplied,
  'GET adoptions/{id}/streams/{role}/encoder': isStreamEncoder,
  'PUT adoptions/{id}/streams/{role}/encoder': isEncoderApplied,
  'POST devices/{id}/certificate': isDevice,
  'GET devices/{id}/coverage': isCoverage,
  'GET devices/{id}/segments': isListOf(isRecordedSegment),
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
  'GET devices/{id}/ptz/capabilities': isPtzCapabilities,
  'POST devices/{id}/ptz/move': isPtzAction,
  'POST devices/{id}/ptz/stop': isPtzAction,
  'POST devices/{id}/ptz/center': isPtzAction,
  'POST devices/{id}/ptz/zoom': isPtzAction,
  'GET devices/{id}/ptz/presets': isPtzPresets,
  'POST devices/{id}/ptz/presets': isPtzAction,
  'PATCH devices/{id}/ptz/presets/{key}': isPtzPresets,
  'DELETE devices/{id}/ptz/presets/{key}': isPtzDeleted,
  'POST devices/{id}/ptz/presets/{key}/go': isPtzAction,
  'POST devices/{id}/ptz/home/go': isPtzAction,
  'POST devices/{id}/ptz/home/set': isPtzAction,
  'POST devices/{id}/ptz/self-test': isPtzSelfTest,
};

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

export function createApiClient(options: ApiClientOptions = {}): ApiClient {
  const send: Fetch = options.fetch ?? ((input, init) => fetch(input, init));
  const baseUrl = options.baseUrl ?? 'api/v1';

  async function call<Key extends RouteKey>(
    route: Key,
    id: string | null,
    body: ApiRoutes[Key]['request'],
    query?: Record<string, string>,
    role?: string,
    signal?: AbortSignal,
  ): Promise<ApiRoutes[Key]['response']> {
    const [method = 'GET', template = ''] = route.split(' ');
    // A route has at most one second parameter: a stream's `{role}` or a preset's `{key}`.
    const path = template
      .replace(/\{(?:id|cameraId)\}/, encodeURIComponent(id ?? ''))
      .replace('{role}', encodeURIComponent(role ?? ''))
      .replace('{key}', encodeURIComponent(role ?? ''));
    const search = query ? `?${new URLSearchParams(query).toString()}` : '';

    let response: Response;
    try {
      response = await send(`${baseUrl}/${path}${search}`, {
        method,
        headers: {
          Accept: 'application/json',
          ...(body === undefined ? {} : { 'Content-Type': 'application/json' }),
        },
        body: body === undefined ? undefined : JSON.stringify(body),
        signal,
      });
    } catch (cause) {
      throw new NetworkError(cause);
    }

    if (!response.ok) {
      const parsed: unknown = await response.json().catch(() => null);
      if (response.status === 401) options.onSessionLost?.();
      throw new ApiError(
        toProblem(parsed, response.status),
        retryAfterOf(response.headers.get('Retry-After')),
      );
    }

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
  }

  return {
    getSession() {
      return call('GET session', null, undefined);
    },
    setUp(body) {
      return call('POST setup', null, body);
    },
    signIn(body) {
      return call('POST session', null, body);
    },
    signOut() {
      return call('DELETE session', null, undefined);
    },
    async listDevices() {
      return (await call('GET devices', null, undefined)).items.map(knownKind);
    },
    deleteDevice(deviceId) {
      return call('DELETE devices/{id}', deviceId, undefined);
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
    getCoverage(deviceId, range) {
      return call('GET devices/{id}/coverage', deviceId, undefined, range);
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
      return (await call('GET devices/{id}/segments', deviceId, undefined, query)).items;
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
    getHealth() {
      return call('GET health', null, undefined);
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
    getPtzCapabilities(deviceId) {
      return call('GET devices/{id}/ptz/capabilities', deviceId, undefined);
    },
    movePtz(deviceId, move, signal) {
      return call('POST devices/{id}/ptz/move', deviceId, move, undefined, undefined, signal);
    },
    stopPtz(deviceId) {
      return call('POST devices/{id}/ptz/stop', deviceId, undefined);
    },
    centerPtz(deviceId, request) {
      return call('POST devices/{id}/ptz/center', deviceId, request);
    },
    zoomPtz(deviceId, request) {
      return call('POST devices/{id}/ptz/zoom', deviceId, request);
    },
    listPtzPresets(deviceId) {
      return call('GET devices/{id}/ptz/presets', deviceId, undefined);
    },
    savePtzPreset(deviceId, name) {
      return call('POST devices/{id}/ptz/presets', deviceId, { name });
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
    liveUrl(deviceId, stream) {
      return socketUrl(`${baseUrl}/devices/${encodeURIComponent(deviceId)}/live/${stream}`);
    },
    previewUrl(adoptionId, stream) {
      return socketUrl(`${baseUrl}/adoptions/${encodeURIComponent(adoptionId)}/preview/${stream}`);
    },
    segmentUrl(deviceId, stream, start) {
      const at = Date.parse(start);
      if (Number.isNaN(at)) throw new RangeError('A segment start must be an ISO 8601 time');
      return `${baseUrl}/devices/${encodeURIComponent(deviceId)}/recordings/${stream}/${at}.mp4`;
    },
  };
}
