/*
 * The mock's face coverage measurement (its POST and GET), admin only, as the server answers
 * them. Mock-only, as mock.ts is: the screens' code never imports it. The numbers are made up per
 * camera, so the System page's table has each column to draw.
 */
import {
  PROBLEM_FORBIDDEN,
  PROBLEM_NOT_FOUND,
  PROBLEM_VALIDATION,
  type FACE_COVERAGE_ROUTES,
  type ApiRoutes,
  type FaceCoverageCamera,
  type FaceCoverageReport,
  type FaceRereadCamera,
  type ProblemDetails,
} from '../../api/types';
import type { Answer } from '../../api/mockPhase1f';

export interface MockFaceCoverageEnv {
  now(): number;
  cameraIds(): string[];
  isAdmin(): boolean;
}

export type FaceCoverageHandlers = {
  [Key in (typeof FACE_COVERAGE_ROUTES)[number]]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

const DAY_MS = 86_400_000;

const problem = (status: number, title: string, extra: Partial<ProblemDetails> = {}) =>
  ({ kind: 'problem', problem: { type: 'about:blank', title, status, ...extra } }) as const;

/** A camera's made-up analysis: its index sets its numbers. */
function cameraOf(cameraId: string, index: number): FaceCoverageCamera {
  const tracks = 40 + index * 25;
  return {
    cameraId,
    tracks,
    withFace: Math.round(tracks * 0.6),
    height: { median: 52 + index * 8, buckets: [8, 12 + index, 3, 1] },
    quality: { median: 0.34, buckets: [9, 11, 4] },
    face80: Math.round(tracks * 0.1),
    cutNearest: Math.round(tracks * 0.45),
    secondSkipped: Math.round(tracks * 0.2),
    headMedian: 88 + index * 6,
    lostNotRead: Math.round(tracks * 0.3),
  };
}

function rereadOf(cameraId: string, tracks: number): FaceRereadCamera {
  return {
    cameraId,
    tracks,
    settled: tracks,
    bestHeightMedian: 104,
    bestQualityMedian: 0.58,
    best80: Math.round(tracks * 0.7),
    normalHeightMedian: 56,
    normal80: Math.round(tracks * 0.2),
    gained: Math.round(tracks * 0.5),
    whereMedian: 0.86,
    bestCut: Math.round(tracks * 0.6),
    native: tracks,
  };
}

export function createMockFaceCoverage(env: MockFaceCoverageEnv): {
  handlers: FaceCoverageHandlers;
} {
  let latest: FaceCoverageReport | null = null;

  return {
    handlers: {
      'POST faces/coverage': (request) => {
        if (!env.isAdmin()) return problem(403, 'You may not do this', { type: PROBLEM_FORBIDDEN });
        const days = request.days ?? 7;
        const sample = request.sample ?? 50;
        if (days < 1 || days > 30 || sample < 0 || sample > 200) {
          return problem(422, 'Some fields are not valid', {
            type: PROBLEM_VALIDATION,
            errors: [
              { path: days < 1 || days > 30 ? 'days' : 'sample', message: 'Out of bounds.' },
            ],
          });
        }
        const cameras = env.cameraIds().map(cameraOf);
        const each = cameras.length === 0 ? 0 : Math.floor(sample / cameras.length);
        const made = new Date(env.now()).toISOString();
        latest = {
          id: 'coverage-1',
          state: 'done',
          made,
          from: new Date(env.now() - days * DAY_MS).toISOString(),
          to: made,
          headRatio: 1 / 7,
          floorPx: 80,
          capped: false,
          cameras,
          sampled: each * cameras.length,
          jobs: each * cameras.length * 2,
          pending: 0,
          reread: each === 0 ? [] : cameras.map((camera) => rereadOf(camera.cameraId, each)),
        };
        return { kind: 'ok', status: 202, body: latest };
      },
      'GET faces/coverage': () => {
        if (!env.isAdmin()) return problem(403, 'You may not do this', { type: PROBLEM_FORBIDDEN });
        return latest === null
          ? problem(404, 'A face coverage measurement was not found', { type: PROBLEM_NOT_FOUND })
          : { kind: 'ok', status: 200, body: latest };
      },
    },
  };
}
