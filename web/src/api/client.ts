import {
  isAdoption,
  isDevice,
  isDiscoveredCamera,
  isListOf,
  toProblem,
  type Guard,
} from './shapes';
import type {
  Adoption,
  ApiRoutes,
  AssignRolesRequest,
  Device,
  DiscoveredCamera,
  ProbeCameraRequest,
  ProblemDetails,
  RouteKey,
  StartAdoptionRequest,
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

  constructor(problem: ProblemDetails) {
    super(problem.title);
    this.name = 'ApiError';
    this.status = problem.status;
    this.problem = problem;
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
  listDevices(): Promise<Device[]>;
  listDiscoveredCameras(): Promise<DiscoveredCamera[]>;
  /** Asks one address for a camera that discovery did not list. */
  probeCamera(request: ProbeCameraRequest): Promise<DiscoveredCamera>;
  startAdoption(request: StartAdoptionRequest): Promise<Adoption>;
  assignRoles(adoptionId: string, request: AssignRolesRequest): Promise<Adoption>;
  /** Ends the adoption: the camera becomes a device and recording starts. */
  confirmAdoption(adoptionId: string): Promise<Device>;
  /** Abandons the adoption, so the server forgets the camera's credential. */
  cancelAdoption(adoptionId: string): Promise<void>;
}

export type Fetch = (input: string, init?: RequestInit) => Promise<Response>;

export interface ApiClientOptions {
  /** The transport. The development and test builds pass the mock here. */
  fetch?: Fetch;
  /** Relative by default, so the app works under any base path. */
  baseUrl?: string;
}

/** How to check each route's 2xx body; null where the answer has none. */
const SHAPES: { [Key in RouteKey]: Guard<ApiRoutes[Key]['response']> | null } = {
  'GET devices': isListOf(isDevice),
  'GET discovery/cameras': isListOf(isDiscoveredCamera),
  'POST discovery/probe': isDiscoveredCamera,
  'POST adoptions': isAdoption,
  'PUT adoptions/{id}/roles': isAdoption,
  'POST adoptions/{id}/confirm': isDevice,
  'DELETE adoptions/{id}': null,
};

export function createApiClient(options: ApiClientOptions = {}): ApiClient {
  const send: Fetch = options.fetch ?? ((input, init) => fetch(input, init));
  const baseUrl = options.baseUrl ?? 'api/v1';

  async function call<Key extends RouteKey>(
    route: Key,
    id: string | null,
    body: ApiRoutes[Key]['request'],
  ): Promise<ApiRoutes[Key]['response']> {
    const [method = 'GET', template = ''] = route.split(' ');
    const path = template.replace('{id}', encodeURIComponent(id ?? ''));

    let response: Response;
    try {
      response = await send(`${baseUrl}/${path}`, {
        method,
        headers: {
          Accept: 'application/json',
          ...(body === undefined ? {} : { 'Content-Type': 'application/json' }),
        },
        body: body === undefined ? undefined : JSON.stringify(body),
      });
    } catch (cause) {
      throw new NetworkError(cause);
    }

    if (!response.ok) {
      const parsed: unknown = await response.json().catch(() => null);
      throw new ApiError(toProblem(parsed, response.status));
    }

    const isExpected: Guard<ApiRoutes[Key]['response']> | null = SHAPES[route];
    if (isExpected === null) return undefined as ApiRoutes[Key]['response'];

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
    async listDevices() {
      return (await call('GET devices', null, undefined)).items;
    },
    async listDiscoveredCameras() {
      return (await call('GET discovery/cameras', null, undefined)).items;
    },
    probeCamera(body) {
      return call('POST discovery/probe', null, body);
    },
    startAdoption(body) {
      return call('POST adoptions', null, body);
    },
    assignRoles(adoptionId, body) {
      return call('PUT adoptions/{id}/roles', adoptionId, body);
    },
    confirmAdoption(adoptionId) {
      return call('POST adoptions/{id}/confirm', adoptionId, undefined);
    },
    cancelAdoption(adoptionId) {
      return call('DELETE adoptions/{id}', adoptionId, undefined);
    },
  };
}
