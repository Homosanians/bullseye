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
 */

export interface ListResponse<Item> {
  items: Item[];
}

/** Body of every non-2xx response. */
export interface ProblemDetails {
  type: string;
  title: string;
  status: number;
  detail?: string;
  /** Extension member: the usual causes of this failure, for the user to check. */
  hints?: string[];
}

// ---------- Devices ----------

export type DeviceKind = 'bullet' | 'dome' | 'turret' | 'doorbell';
export type DeviceStatus = 'online' | 'offline' | 'connecting';
export type LinkQuality = 'excellent' | 'good' | 'poor';
export type RecordingMode = 'always' | 'events' | 'never';

/** One row of the Devices table. `GET api/v1/devices` */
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

/** A camera that discovery found and that is not adopted yet. `GET api/v1/discovery/cameras` */
export interface DiscoveredCamera {
  id: string;
  name: string;
  model: string;
  address: string;
}

/** `POST api/v1/adoptions`. Fails with 401 and `hints` when the camera refuses the login. */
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

/** An adoption in progress: the camera answered the login and handed over its profiles. */
export interface Adoption {
  id: string;
  camera: DiscoveredCamera;
  profiles: StreamProfile[];
  /** The server's default: the highest resolution as main, the lowest as sub. */
  roles: StreamRoles;
}

/** `PUT api/v1/adoptions/{id}/roles` */
export type AssignRolesRequest = StreamRoles;
