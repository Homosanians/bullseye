import type {
  Adoption,
  AssignRolesRequest,
  Device,
  DiscoveredCamera,
  ListResponse,
  ProblemDetails,
  StartAdoptionRequest,
} from './types';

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

export interface ApiClient {
  listDevices(): Promise<Device[]>;
  listDiscoveredCameras(): Promise<DiscoveredCamera[]>;
  startAdoption(request: StartAdoptionRequest): Promise<Adoption>;
  assignRoles(adoptionId: string, request: AssignRolesRequest): Promise<Adoption>;
  /** Ends the adoption: the camera becomes a device and recording starts. */
  confirmAdoption(adoptionId: string): Promise<Device>;
}

export type Fetch = (input: string, init?: RequestInit) => Promise<Response>;

export interface ApiClientOptions {
  /** The transport. The development and test builds pass the mock here. */
  fetch?: Fetch;
  /** Relative by default, so the app works under any base path. */
  baseUrl?: string;
}

function isProblem(value: unknown): value is ProblemDetails {
  return (
    typeof value === 'object' &&
    value !== null &&
    typeof (value as { title?: unknown }).title === 'string'
  );
}

export function createApiClient(options: ApiClientOptions = {}): ApiClient {
  const send: Fetch = options.fetch ?? ((input, init) => fetch(input, init));
  const baseUrl = options.baseUrl ?? 'api/v1';

  async function request<Result>(method: string, path: string, body?: unknown): Promise<Result> {
    const response = await send(`${baseUrl}/${path}`, {
      method,
      headers: {
        Accept: 'application/json',
        ...(body === undefined ? {} : { 'Content-Type': 'application/json' }),
      },
      body: body === undefined ? undefined : JSON.stringify(body),
    });

    if (!response.ok) {
      const parsed: unknown = await response.json().catch(() => null);
      throw new ApiError(
        isProblem(parsed)
          ? { ...parsed, status: response.status }
          : {
              type: 'about:blank',
              title: `The server answered ${response.status}`,
              status: response.status,
            },
      );
    }
    return (await response.json()) as Result;
  }

  return {
    async listDevices() {
      return (await request<ListResponse<Device>>('GET', 'devices')).items;
    },
    async listDiscoveredCameras() {
      return (await request<ListResponse<DiscoveredCamera>>('GET', 'discovery/cameras')).items;
    },
    startAdoption(body) {
      return request<Adoption>('POST', 'adoptions', body);
    },
    assignRoles(adoptionId, body) {
      return request<Adoption>('PUT', `adoptions/${encodeURIComponent(adoptionId)}/roles`, body);
    },
    confirmAdoption(adoptionId) {
      return request<Device>('POST', `adoptions/${encodeURIComponent(adoptionId)}/confirm`);
    },
  };
}
