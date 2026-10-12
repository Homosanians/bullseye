/*
 * API shapes used by the web UI.
 *
 * These are a PROPOSAL for the control plane's OpenAPI document, not a contract:
 * no server exists yet. They hold only what the shell, the Devices table and the
 * adoption flow need. Once the control plane generates its OpenAPI spec, this file
 * is replaced by types generated from it.
 *
 * Conventions assumed: JSON over REST under `api/v1`, camelCase names, ISO 8601
 * UTC timestamps, lists wrapped in `{ items }`, and errors as RFC 9457 problem
 * details (`application/problem+json`), which is what ASP.NET Core produces.
 *
 * `ApiRoutes` at the end is the one list of endpoints. The client and the mock are
 * both typed by it, so a mock answer that diverges from these shapes does not compile.
 */

export interface ListResponse<Item> {
  items: Item[];
}

/** Body of every non-2xx response. */
export interface ProblemDetails {
  /** A URI that identifies the kind of problem; the UI branches on it, never on the status. */
  type: string;
  title: string;
  status: number;
  detail?: string;
  /** Extension member: the usual causes of this failure, for the user to check. */
  hints?: string[];
}

/*
 * Problem types the UI knows. A camera that refuses its login is a 422 with its own
 * type, never a 401: 401 is reserved for the user's own session having expired.
 */
export const PROBLEM_CAMERA_LOGIN_REFUSED = 'urn:bullseye:problem:camera-login-refused';
export const PROBLEM_CAMERA_UNREACHABLE = 'urn:bullseye:problem:camera-unreachable';

// ---------- Devices ----------

export const DEVICE_KINDS = ['bullet', 'dome', 'turret', 'doorbell'] as const;
export const DEVICE_STATUSES = ['online', 'offline', 'connecting'] as const;
export const LINK_QUALITIES = ['excellent', 'good', 'poor'] as const;
export const RECORDING_MODES = ['always', 'events', 'never'] as const;

export type DeviceKind = (typeof DEVICE_KINDS)[number];
export type DeviceStatus = (typeof DEVICE_STATUSES)[number];
export type LinkQuality = (typeof LINK_QUALITIES)[number];
export type RecordingMode = (typeof RECORDING_MODES)[number];

/** One row of the Devices table. */
export interface Device {
  id: string;
  kind: DeviceKind;
  name: string;
  status: DeviceStatus;
  model: string;
  /** IP address or host name on the LAN. */
  address: string;
  /** Null while the device is not connected. */
  linkQuality: LinkQuality | null;
  /** Null when the device has not reported an event yet. */
  lastEventAt: string | null;
  recordingMode: RecordingMode;
}

// ---------- Adoption ----------

/** A camera that is not adopted yet: found by discovery, or by asking one address. */
export interface DiscoveredCamera {
  id: string;
  name: string;
  model: string;
  address: string;
}

/**
 * Asks one address for a camera: the way to reach a camera on another subnet, which
 * multicast discovery does not see. Fails with 422 and `PROBLEM_CAMERA_UNREACHABLE`.
 */
export interface ProbeCameraRequest {
  /** IP address or host name. */
  address: string;
}

/** Fails with 422 and `PROBLEM_CAMERA_LOGIN_REFUSED`, with `hints`, when the camera refuses the login. */
export interface StartAdoptionRequest {
  cameraId: string;
  username: string;
  password: string;
}

/** One media profile the camera offers, with its stream link kept on the server. */
export interface StreamProfile {
  token: string;
  name: string;
  codec: string;
  width: number;
  height: number;
  frameRate: number;
}

export interface StreamRoles {
  /** Recording and fullscreen. */
  mainProfileToken: string;
  /** Grid and detection. */
  subProfileToken: string;
}

/**
 * An adoption in progress: the camera answered the login and handed over its profiles.
 *
 * The server holds the camera's credential for as long as the adoption exists. The
 * client deletes an adoption it abandons, but a closed tab deletes nothing, so the
 * server must also expire adoptions that are neither confirmed nor deleted.
 */
export interface Adoption {
  id: string;
  camera: DiscoveredCamera;
  profiles: StreamProfile[];
  /** The server's default: the highest resolution as main, the lowest as sub. */
  roles: StreamRoles;
}

export type AssignRolesRequest = StreamRoles;

// ---------- Endpoints ----------

interface Route<Request, Response> {
  /** JSON body of the request; `undefined` when there is none. */
  request: Request;
  /** JSON body of the 2xx answer; `undefined` for 204 No Content. */
  response: Response;
}

/** Every endpoint, as "METHOD path" under `api/v1`. */
export interface ApiRoutes {
  'GET devices': Route<undefined, ListResponse<Device>>;
  'GET discovery/cameras': Route<undefined, ListResponse<DiscoveredCamera>>;
  'POST discovery/probe': Route<ProbeCameraRequest, DiscoveredCamera>;
  'POST adoptions': Route<StartAdoptionRequest, Adoption>;
  'PUT adoptions/{id}/roles': Route<AssignRolesRequest, Adoption>;
  /** Ends the adoption: the camera becomes a device and recording starts. */
  'POST adoptions/{id}/confirm': Route<undefined, Device>;
  /** Abandons the adoption and forgets the credential. */
  'DELETE adoptions/{id}': Route<undefined, undefined>;
}

export type RouteKey = keyof ApiRoutes;
