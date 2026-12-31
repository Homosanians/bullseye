/*
 * The mock's Phase 1f routes: the modules, the tier-2 backlog, licence plates (reads, lists and
 * vehicles) and re-index jobs. Kept apart from mock.ts as mockPhase1j.ts is, and served from
 * memory: what is saved here stays until the page reloads.
 *
 * A module is on where its switch setting is on: globally or for any camera, read from the
 * mock's own settings, so saving `analysis.plates` turns plates on here as on the box. While a
 * module is off, a write to its API answers 409 `PROBLEM_MODULE_OFF`; its reads always answer.
 * A test can add modules of its own (`extraModules`). Face recognition's routes are its module's
 * mock (`web/src/modules/faces/mock.ts`), served here because this mock knows whether it is on.
 *
 * The seed (all made up, in no real format: no real plate is ever in git): `MOCK_PLATE_READS`, on
 * `gate` and `dune`, "ZZ 1001" on the list "Staff" (the vehicle "Grey van") and one read below
 * the confidence setting; one list, "Staff". A list made here makes its filter, as on
 * the box: `env.listFilter` stands in for the filters' own routes.
 */
import detectionManifest from '../modules/detection/manifest.json';
import facesManifest from '../modules/faces/manifest.json';
import { createFacesMock, type FacesHandlers } from '../modules/faces/mock';
import { createMockFaceCoverage, type FaceCoverageHandlers } from '../modules/faces/mockCoverage';
import smartSearchManifest from '../modules/smart_search/manifest.json';
import { createSmartSearchMock, type SmartSearchHandlers } from '../modules/smart_search/mock';
import platesManifest from '../modules/plates/manifest.json';
import { latinOf } from '../modules/plates/formatRules';
import type { MockModuleModels } from './mockModels';
import type { MockModuleSearch } from './mockPhase1c';
import {
  PHASE_1F_ROUTES,
  PROBLEM_FORBIDDEN,
  PROBLEM_MODEL_LIBRARY,
  PROBLEM_MODULE_OFF,
  PROBLEM_MODULE_DATA_DEPENDENTS,
  PROBLEM_MODULE_ON,
  PROBLEM_NOT_FOUND,
  PROBLEM_VALIDATION,
  type ApiRoutes,
  type FieldError,
  type FilterCondition,
  type FilterListGroup,
  type ModuleDataDependent,
  type ModuleInfo,
  type PlateList,
  type PlateListMember,
  type PlateRead,
  type PlateReadMatch,
  type PlateReadPart,
  type ProblemDetails,
  type ReindexJob,
  type ReindexStale,
  type Tier2Backlog,
  type StaticPlace,
  type Vehicle,
} from './types';

export type Answer<Body> =
  | { kind: 'ok'; status: 200 | 201 | 202 | 204; body: Body }
  | { kind: 'problem'; problem: ProblemDetails };

export type Phase1fHandlers = {
  [Key in (typeof PHASE_1F_ROUTES)[number]]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

const ok = <Body>(status: 200 | 201 | 202, body: Body): Answer<Body> => ({
  kind: 'ok',
  status,
  body,
});
const noContent: Answer<undefined> = { kind: 'ok', status: 204, body: undefined };
const problem = (status: number, title: string, extra: Partial<ProblemDetails> = {}) =>
  ({
    kind: 'problem',
    problem: { type: 'about:blank', title, status, ...extra },
  }) satisfies Answer<never>;
const invalid = (errors: FieldError[]) =>
  problem(422, 'Some fields are not valid', { type: PROBLEM_VALIDATION, errors });
const notFound = (what = 'Not found') => problem(404, what, { type: PROBLEM_NOT_FOUND });
const forbidden = () => problem(403, 'You may not do this', { type: PROBLEM_FORBIDDEN });

export interface Phase1fEnv {
  /** The mock's clock, in Unix milliseconds. */
  now: number;
  /** The ids of the cameras of the box. */
  cameraIds(): string[];
  /** A camera's name, for the words a Smart search sentence names it by. Absent: its id. */
  cameraName?: (cameraId: string) => string | undefined;
  /** Whether the signed-in user may see the camera's recordings (a module's data is read with them). */
  mayPlayBack(cameraId: string): boolean;
  /** Whether the signed-in user is an administrator. */
  isAdmin(): boolean;
  /**
   * The signed-in user's level of a feature (permissions layer 1): the plates' reads, lists and
   * vehicles need view, their changes manage. Absent: an administrator manages, anyone else views.
   */
  featureLevel?: (feature: string) => 'none' | 'view' | 'manage';
  /** A setting's global value, and a camera's effective value. */
  globalValue(path: string): unknown;
  /** Writes a global value as a save would (an accepted calibration). Absent: nothing is written. */
  setGlobal?: (path: string, value: number) => void;
  cameraValue(cameraId: string, path: string): unknown;
  /** The signed-in user's name. */
  userName(): string;
  /**
   * Whether the model library has a model present for every task: a module that is on
   * without them is `needs_models`, as the box says. Absent: every model is present.
   */
  modelsPresent?: (tasks: readonly string[]) => boolean;
  /**
   * Whether the model catalogue has a model of every task, present or not: a module without one is
   * `unavailable` and its switch is refused, as the box says. Absent: every task is catalogued.
   */
  modelsCatalogued?: (tasks: readonly string[]) => boolean;
  /** The tasks no installed model does, with their families, named while a module needs models. Absent: none named. */
  modelsMissing?: (tasks: readonly string[]) => { task: string; family: string }[];
  /** The download of the models a module needs. Absent: none is offered. */
  moduleModels?: MockModuleModels;
  /** Modules a test adds, answered as they are given. */
  extraModules?: readonly ModuleInfo[];
  /** Licence plate re-analysis runs the demo starts with, one a day back, the newest running (`?reindexRuns=`). */
  reindexRuns?: number;
  /** Whether the worker that reads a Smart search sentence is away (1g). Absent: it is there. */
  smartSearchWorkerAway?: () => boolean;
  /** Whether no text model reads a Smart search sentence (a fresh install). Absent: one does. */
  smartSearchModelMissing?: () => boolean;
  /**
   * The filter a new list is born with: made public and named as the list, its id
   * returned, its maker following it; `kind` is what the list holds; `rename` and `drop` follow the list. Without it a list has no filter (`ruleId` null).
   */
  listFilter?: {
    make(module: string, name: string, kind: 'plate' | 'face'): string | null;
    rename(filterId: string, name: string): void;
    drop(filterId: string): void;
  };
}

export interface Phase1f {
  handlers: Phase1fHandlers & FacesHandlers & FaceCoverageHandlers & SmartSearchHandlers;
  /** Search's plate text and lists: the reads as read events, and their matching, and the module a search lacks. */
  moduleSearch(): MockModuleSearch;
  /** The refusal of a change that switches on a module that is not available yet, as the box words it; null otherwise. */
  unavailableSwitch(path: string, value: unknown): string | null;
  /** A module's refusals of one of its own filter conditions, at paths inside it; none for another kind. */
  conditionErrors(condition: FilterCondition): FieldError[];
  /** The filter groups of the modules that are on, as the server lists them. */
  filterGroups(): FilterListGroup[];
}

/** A module's manifest (`module.schema.json`), the fields `GET modules` lists. */
interface Manifest {
  id: string;
  version: string;
  name: string;
  signing: string;
  licence: { kind: string };
  switch: { setting: string; scopes: string[] };
  settings: string[];
  screens: { id: string; route: string; menu: string }[];
  searchFilters: string[];
  eventKinds: string[];
  api: { prefix: string };
  tables: { database: string; table: string; shared: boolean }[];
  models: string[];
  budget: { memoryMiB: number; cpuShare: number; gpuSecondsPerHour: number; measured: boolean };
  placement: { prefers: string[] };
  permissions: { name: string; level: string }[];
  contributes?: ModuleInfo['contributes'];
}

/** A module as `GET modules` lists it, read from its manifest as the box reads it (`ModulesApi`). */
export function moduleFromManifest(
  manifest: Manifest,
): Omit<ModuleInfo, 'on' | 'onCameras' | 'state'> {
  return {
    id: manifest.id,
    version: manifest.version,
    name: manifest.name,
    licensed: true,
    worker: null,
    budget: {
      memoryMiB: manifest.budget.memoryMiB,
      cpuShare: manifest.budget.cpuShare,
      gpuSecondsPerHour: manifest.budget.gpuSecondsPerHour,
    },
    measured: manifest.budget.measured,
    backlog: null,
    switch: manifest.switch.setting,
    settings: manifest.settings,
    screens: manifest.screens as ModuleInfo['screens'],
    searchFilters: manifest.searchFilters,
    eventKinds: manifest.eventKinds,
    apiPrefix: manifest.api.prefix,
    switchScopes: manifest.switch.scopes,
    contributes: manifest.contributes ?? { settings: [] },
    licenceKind: manifest.licence.kind as ModuleInfo['licenceKind'],
    signing: manifest.signing,
    models: manifest.models,
    prefers: manifest.placement.prefers,
    permissions: manifest.permissions as ModuleInfo['permissions'],
    tables: manifest.tables,
    problems: [],
    unmet: [],
  };
}

/**
 * The plates module as `GET modules` lists it: from its manifest's copy in its own folder, kept equal to
 * `src/Bullseye.Control.Host/Modules/manifests/plates.json` by a .NET test, so nothing here repeats it by hand.
 */
export const PLATES_MODULE = moduleFromManifest(platesManifest);

/** The face recognition module (1h) as `GET modules` lists it, from its manifest's copy in its folder. */
export const FACES_MODULE = moduleFromManifest(facesManifest);

/** The groups the modules add to the filter lists: each named by its module's id, as the server registers them. */
const MODULE_FILTER_GROUPS: readonly FilterListGroup[] = [facesManifest, platesManifest].map(
  (manifest) => ({ id: manifest.id, ...manifest.contributes.filterGroup }),
);

/** Smart search (1g) as `GET modules` lists it, from its manifest's copy in its folder. */
export const SMART_SEARCH_MODULE = moduleFromManifest(smartSearchManifest);

/**
 * Object detection (1d) as a module, from its manifest's copy in its folder. Its data is
 * our source's rows in the core's tables, which the box lists beside the manifest's own (none).
 */
export const DETECTION_MODULE = {
  ...moduleFromManifest(detectionManifest),
  tables: [
    { database: 'logs', table: 'events', shared: true },
    { database: 'logs', table: 'objects', shared: true },
    { database: 'logs', table: 'object_links', shared: true },
    { database: 'logs', table: 'wrong_detections', shared: false },
  ],
};

const NAME_MAX = 64;
const TEXT_MAX = 16;

/**
 * The mock's plate reads, made up: their minutes before the mock's clock, `low` for a read below
 * the confidence setting (kept, never alerts), and the plate format each was fitted to. ZZ1001 and
 * QA2002 are in no real format and were stored before formats (none); XQ5507 fits none (`unknown`).
 * The demo box's crop pictures (`search/mockStills.ts`) draw these texts.
 */
export const MOCK_PLATE_READS: readonly {
  id: string;
  camera: string;
  minutesAgo: number;
  text: string;
  confidence: number;
  low: boolean;
  format?: string;
  country?: string;
  script?: string;
}[] = [
  { id: 'read-1', camera: 'gate', minutesAgo: 5, text: 'ZZ1001', confidence: 0.96, low: false },
  {
    id: 'read-3',
    camera: 'dune',
    minutesAgo: 22,
    text: 'XQ5507',
    confidence: 0.42,
    low: true,
    format: 'unknown',
  },
  { id: 'read-2', camera: 'gate', minutesAgo: 40, text: 'QA2002', confidence: 0.71, low: false },
  {
    id: 'read-4',
    camera: 'dune',
    minutesAgo: 95,
    // Generated from ru-car's own sets (letter, three digits, two letters, region), not a real plate.
    text: 'X000XX00',
    confidence: 0.88,
    low: false,
    format: 'ru-car',
    country: 'RU',
    script: 'cyrillic',
  },
];

/** Upper case, letters and digits only (`?` and `*` kept in a pattern): how plate texts are written (simplified). */
const normal = (text: string) => latinOf(text).replace(/[^A-Z0-9?*]/g, '');
/** The characters an OCR confuses, folded to one: what alerts and the search match on. */
const folded = (text: string) =>
  normal(text)
    .replace(/[ODQ]/g, '0')
    .replace(/[IL]/g, '1')
    .replace(/Z/g, '2')
    .replace(/S/g, '5')
    .replace(/B/g, '8')
    .replace(/G/g, '6');
const globOf = (pattern: string) =>
  new RegExp(`^${pattern.replace(/\?/g, '.').replace(/\*/g, '.*')}$`);

export function createMockPhase1f(env: Phase1fEnv): Phase1f {
  const iso = (offsetMs: number) => new Date(env.now + offsetMs).toISOString();
  let nextId = 1;
  const newId = (prefix: string) => `${prefix}-${String(nextId++)}`;

  const lists = new Map<
    string,
    { id: string; name: string; members: string[]; ruleId?: string | null }
  >([['list-staff', { id: 'list-staff', name: 'Staff', members: ['vehicle-van'] }]]);
  const vehicles = new Map<string, { id: string; name: string; texts: string[] }>([
    ['vehicle-van', { id: 'vehicle-van', name: 'Grey van', texts: ['ZZ1001'] }],
  ]);
  /**
   * The plates' static places: Dune's clock at the top right and a
   * sign at the bottom left, both learned, and a spot on Gate a real plate blocked.
   */
  const place = (
    id: string,
    camera: string,
    state: StaticPlace['state'],
    box: StaticPlace['box'],
    hoursAgo: number,
  ): StaticPlace => ({
    id,
    camera,
    cameraName: env.cameraName?.(camera) ?? camera,
    state,
    box,
    firstSeenAt: iso(-(hoursAgo + 50) * 3_600_000),
    lastSeenAt: iso(-hoursAgo * 3_600_000),
    learnedAt: state === 'learned' ? iso(-(hoursAgo + 40) * 3_600_000) : null,
    blockedAt: state === 'blocked' ? iso(-hoursAgo * 3_600_000) : null,
    tracks: state === 'blocked' ? 2 : 7,
  });
  const staticPlaces: StaticPlace[] = [
    place('place-clock', 'dune', 'learned', { x: 0.76, y: 0.02, width: 0.2, height: 0.05 }, 1),
    place('place-sign', 'dune', 'learned', { x: 0.04, y: 0.86, width: 0.12, height: 0.06 }, 6),
    place('place-parked', 'gate', 'blocked', { x: 0.42, y: 0.6, width: 0.1, height: 0.05 }, 3),
  ];
  const reads: Omit<PlateRead, 'lists' | 'vehicle' | 'cropUrl' | 'contextUrl' | 'match'>[] =
    MOCK_PLATE_READS.map((read) => ({
      id: read.id,
      objectId: `object-plate-${read.id.slice('read-'.length)}`,
      camera: read.camera,
      at: iso(-read.minutesAgo * 60_000),
      text: read.text,
      confidence: read.confidence,
      low: read.low,
      ...(read.format === undefined
        ? {}
        : { format: read.format, country: read.country ?? null, script: read.script ?? null }),
    }));
  const jobs = new Map<string, ReindexJob>();
  // The demo's older runs, oldest first so the newest is listed first: every third one cancelled.
  for (let back = (env.reindexRuns ?? 0) - 1; back >= 0; back--) {
    const id = newId('reindex');
    const to = env.now - back * 86_400_000;
    const cancelled = back > 0 && back % 3 === 0;
    jobs.set(id, {
      id,
      camera: env.cameraIds()[back % Math.max(1, env.cameraIds().length)] ?? null,
      module: 'plates',
      from: new Date(to - 6 * 3_600_000).toISOString(),
      to: new Date(to).toISOString(),
      state: back === 0 ? 'running' : cancelled ? 'cancelled' : 'done',
      objectsDone: back === 0 ? 10 : cancelled ? 12 : 40,
      objectsTotal: 40,
      footageGone: 0,
      objectsFailed: 0,
      objectsUnchanged: 0,
      modelVersion: '',
      requestedBy: env.userName(),
      requestedAt: new Date(to).toISOString(),
    });
  }

  /** Upper case, letters and digits only: how plate texts are compared (simplified). */
  const fold = (text: string) => folded(text).replace(/[?*]/g, '');
  const vehicleOf = (text: string) =>
    [...vehicles.values()].find((vehicle) => vehicle.texts.some((one) => fold(one) === fold(text)));
  const listsOf = (vehicleId: string | undefined) =>
    vehicleId === undefined
      ? []
      : [...lists.values()]
          .filter((list) => list.members.includes(vehicleId))
          .map((list) => ({ id: list.id, name: list.name }));

  const isOn = (value: unknown) => value === true;
  function moduleOf(base: typeof PLATES_MODULE): ModuleInfo {
    const cameras = env.cameraIds();
    const onCameras = cameras.filter((camera) => isOn(env.cameraValue(camera, base.switch)));
    const on = isOn(env.globalValue(base.switch)) || onCameras.length > 0;
    const state: ModuleInfo['state'] = !catalogued(base)
      ? 'unavailable'
      : on && base.licensed
        ? (env.modelsPresent?.(base.models) ?? true)
          ? 'on'
          : 'needs_models'
        : 'off';
    return {
      ...base,
      on,
      onCameras: onCameras.filter((camera) => env.mayPlayBack(camera)),
      state,
      missingModels: state === 'needs_models' ? (env.modelsMissing?.(base.models) ?? []) : [],
      modelDownload:
        state === 'unavailable' || (env.modelsPresent?.(base.models) ?? true)
          ? null
          : (env.moduleModels?.progress(base.id) ?? null),
    };
  }
  const catalogued = (base: { models: readonly string[] }) =>
    env.modelsCatalogued?.(base.models) ?? true;
  /** Whether a module runs: on, and available. */
  const runs = (module: ModuleInfo) => module.on && module.state !== 'unavailable';
  const modules = () => [
    moduleOf(PLATES_MODULE),
    moduleOf(FACES_MODULE),
    moduleOf(SMART_SEARCH_MODULE),
    moduleOf(DETECTION_MODULE),
    ...(env.extraModules ?? []),
  ];
  const platesOn = () => moduleOf(PLATES_MODULE).on;
  /** The mock's plate reads are of detector objects: deleting detection's data takes them with it, as on the box. */
  const dependentsOf = (id: string): ModuleDataDependent[] =>
    id === DETECTION_MODULE.id && reads.length > 0
      ? [
          {
            module: PLATES_MODULE.id,
            moduleName: PLATES_MODULE.name,
            what: 'enrichments',
            count: reads.length,
          },
        ]
      : [];

  // The face coverage measurement: admin only, its numbers made up per camera.
  const faceCoverage = createMockFaceCoverage({
    now: () => env.now,
    cameraIds: () => env.cameraIds(),
    isAdmin: () => env.isAdmin(),
  });
  const faces = createFacesMock({
    now: env.now,
    ...(env.listFilter && {
      listFilter: {
        make: (name) => env.listFilter?.make(FACES_MODULE.id, name, 'face') ?? null,
        rename: (filterId, name) => env.listFilter?.rename(filterId, name),
        drop: (filterId) => env.listFilter?.drop(filterId),
      },
    }),
    mayPlayBack: (camera) => env.mayPlayBack(camera),
    level: () => env.featureLevel?.('faces') ?? (env.isAdmin() ? 'manage' : 'none'),
    isOn: () => runs(moduleOf(FACES_MODULE)),
    threshold: (camera) => {
      const value =
        camera === undefined
          ? env.globalValue('faces.match_threshold')
          : env.cameraValue(camera, 'faces.match_threshold');
      return typeof value === 'number' ? value : 0.28;
    },
    minSize: (camera) => {
      const value = env.cameraValue(camera, 'faces.min_size');
      return typeof value === 'number' ? value : 0;
    },
    highMargin: () => {
      const value = env.globalValue('faces.high_margin');
      return typeof value === 'number' ? value : 0.05;
    },
    ...(env.setGlobal
      ? {
          setThreshold: (value: number) => {
            env.setGlobal?.('faces.match_threshold', value);
          },
        }
      : {}),
    userName: () => env.userName(),
  });

  const smartSearch = createSmartSearchMock({
    now: env.now,
    cameraIds: () => env.cameraIds(),
    cameraName: (camera) => env.cameraName?.(camera) ?? camera,
    mayPlayBack: (camera) => env.mayPlayBack(camera),
    isOnFor: (camera) =>
      moduleOf(SMART_SEARCH_MODULE).state === 'on' &&
      isOn(env.cameraValue(camera, SMART_SEARCH_MODULE.switch)),
    workerAway: () => env.smartSearchWorkerAway?.() ?? false,
    modelMissing: () => env.smartSearchModelMissing?.() ?? false,
  });

  /** The signed-in user's level of the plates feature, as the box decides it. */
  const platesLevel = () => env.featureLevel?.('plates') ?? (env.isAdmin() ? 'manage' : 'view');

  /** The refusal of a read of the plates' API: the plates feature at view or above. */
  const refuseRead = (): Answer<never> | null => (platesLevel() === 'none' ? forbidden() : null);

  /** The refusal of a write to the plates' API: the plates feature at manage, and only while plates are on. */
  function refuseWrite(): Answer<never> | null {
    if (platesLevel() !== 'manage') return forbidden();
    if (!platesOn()) {
      return problem(409, 'Licence plates is off', {
        type: PROBLEM_MODULE_OFF,
        detail: 'Switch Licence plates on for a camera to change its data.',
      });
    }
    return null;
  }

  const nameErrors = (name: unknown): FieldError[] =>
    typeof name !== 'string' || name.trim() === '' || name.length > NAME_MAX
      ? [{ path: 'name', message: `Give it a name of at most ${String(NAME_MAX)} characters.` }]
      : [];
  const textErrors = (texts: unknown): FieldError[] =>
    !Array.isArray(texts) ||
    texts.some((text) => typeof text !== 'string' || fold(text) === '' || text.length > TEXT_MAX)
      ? [{ path: 'texts', message: 'Each plate needs letters or digits, at most 16 characters.' }]
      : [];

  const asList = (list: {
    id: string;
    name: string;
    members: string[];
    ruleId?: string | null;
  }): PlateList => ({
    id: list.id,
    name: list.name,
    memberCount: list.members.length,
    ruleId: list.ruleId ?? null,
  });
  const asVehicle = (vehicle: { id: string; name: string; texts: string[] }): Vehicle => ({
    ...vehicle,
    texts: [...vehicle.texts],
    lists: listsOf(vehicle.id),
  });
  const asMember = (vehicle: { id: string; name: string; texts: string[] }): PlateListMember => ({
    identityId: vehicle.id,
    name: vehicle.name,
    texts: [...vehicle.texts],
  });
  const rankOf = (match: PlateReadMatch | null | undefined) =>
    match === 'part' ? 1 : match === 'near' ? 2 : 0;
  const asRead = (
    read: (typeof reads)[number],
    match: PlateReadMatch | null,
    part: PlateReadPart | null = null,
  ): PlateRead => {
    const vehicle = vehicleOf(read.text);
    return {
      ...read,
      match,
      part,
      lists: listsOf(vehicle?.id),
      vehicle: vehicle ? { id: vehicle.id, name: vehicle.name } : null,
      cropUrl: `api/v1/plates/reads/${read.id}/crop`,
      contextUrl: `api/v1/plates/reads/${read.id}/context`,
      cropKept: true,
      contextKept: true,
    };
  };
  /**
   * How a read matches a text: `?` is one character and `*` any run; `exact` as
   * written, `similar` only once folded, `part` holding it from three characters without a
   * wildcard, `near` one character changed or missing in a part from four (2026-11-17; the box
   * also takes one extra and ranks look-alikes first). Null when it does not.
   */
  const matchOf = (pattern: string, text: string): PlateReadMatch | null =>
    globOf(normal(pattern)).test(normal(text))
      ? 'exact'
      : globOf(folded(pattern)).test(folded(text))
        ? 'similar'
        : partOf(pattern, text) !== null
          ? 'part'
          : nearOf(pattern, text) !== null
            ? 'near'
            : null;
  /** Where a text without a wildcard, of three characters or more, sits in a read, folded. */
  const partOf = (pattern: string, text: string): PlateReadPart | null => {
    const query = folded(pattern);
    if (/[?*]/.test(query) || query.length < 3) return null;
    const start = folded(text).indexOf(query);
    return start < 0 ? null : { start, length: query.length };
  };
  /** Where a text of four characters or more sits in a read with one character changed or missing. */
  const nearOf = (pattern: string, text: string): PlateReadPart | null => {
    const query = folded(pattern);
    const read = folded(text);
    if (/[?*]/.test(query) || query.length < 4) return null;
    for (let start = 0; start + query.length <= read.length; start++) {
      let missed = 0;
      for (let i = 0; i < query.length; i++) if (query[i] !== read[start + i]) missed++;
      if (missed === 1) return { start, length: query.length };
    }
    for (let i = 0; i < query.length; i++) {
      const shorter = query.slice(0, i) + query.slice(i + 1);
      const start = read.indexOf(shorter);
      if (start >= 0) return { start, length: shorter.length };
    }
    return null;
  };

  /**
   * The backlog of the demo box: two detection jobs waiting per camera with plates on, the oldest
   * 25 minutes old, and 54 s of the hour used by each; one face job per camera face recognition runs
   * on, 10 minutes old, 30 s used.
   */
  const backlog = (): Tier2Backlog => {
    const cameras = env
      .cameraIds()
      .filter((camera) => isOn(env.cameraValue(camera, PLATES_MODULE.switch)));
    const faceCameras = runs(moduleOf(FACES_MODULE))
      ? env.cameraIds().filter((camera) => isOn(env.cameraValue(camera, FACES_MODULE.switch)))
      : [];
    const faceRows = faceCameras.map((camera) => ({
      camera,
      module: 'faces',
      queued: { alert: 0, detection: 1, catchup: 0, reindex: 0 },
      oldestAt: iso(-10 * 60_000),
      skippedFootageGone: 0,
      usedSeconds: 30,
    }));
    return {
      rows: [
        ...cameras.map((camera) => ({
          camera,
          module: 'plates',
          queued: { alert: 0, detection: 2, catchup: 0, reindex: 0 },
          oldestAt: iso(-25 * 60_000),
          skippedFootageGone: 1,
          usedSeconds: 54,
        })),
        ...faceRows,
      ],
    };
  };

  /**
   * A run moves on each time it is read, so a screen polling it sees progress: queued, then running
   * over 40 tracks ten at a time, then done (the box's runs go at the queue's pace).
   */
  const advance = (job: ReindexJob) => {
    if (job.state === 'queued') {
      job.state = 'running';
      job.objectsTotal = 40;
    } else if (job.state === 'running') {
      job.objectsDone = Math.min(job.objectsTotal, job.objectsDone + 10);
      if (job.objectsDone === job.objectsTotal) job.state = 'done';
    }
  };

  const handlers: Phase1fHandlers & FacesHandlers & FaceCoverageHandlers & SmartSearchHandlers = {
    ...faces.handlers,
    ...faceCoverage.handlers,
    ...smartSearch.handlers,
    'GET modules': () => {
      env.moduleModels?.step();
      return ok(200, modules());
    },

    'POST modules/{id}/models': (_request, id, query) => {
      if (!env.isAdmin()) return forbidden();
      if (!modules().some((module) => module.id === id))
        return notFound('The module was not found');
      return (
        env.moduleModels?.start(id, Number(query.get('size'))) ??
        problem(409, 'The model library did not do that', {
          type: PROBLEM_MODEL_LIBRARY,
          reason: 'Present',
        })
      );
    },

    'DELETE modules/{id}/models': (_request, id) => {
      if (!env.isAdmin()) return forbidden();
      return env.moduleModels?.stop(id) === true ? noContent : notFound('No download runs');
    },

    'GET modules/{id}/data': (_request, id) => {
      if (!env.isAdmin()) return forbidden();
      if (!modules().some((module) => module.id === id))
        return notFound('The module was not found');
      return ok(200, { dependents: dependentsOf(id) });
    },

    'DELETE modules/{id}/data': (_request, id, query) => {
      if (!env.isAdmin()) return forbidden();
      if (!modules().some((module) => module.id === id))
        return notFound('The module was not found');
      if (query.get('confirm') !== id) {
        return invalid([{ path: 'confirm', message: "Confirm with the module's id." }]);
      }
      // Only while the module is off, as on the box.
      const deleting = modules().find((module) => module.id === id);
      if (deleting?.on) {
        return problem(409, `${deleting.name} is on`, {
          type: PROBLEM_MODULE_ON,
          detail: `Switch ${deleting.name} off on every camera first.`,
        });
      }
      const hanging = dependentsOf(id);
      const total = hanging.reduce((sum, one) => sum + one.count, 0);
      if (total > 0 && query.get('dependents') !== String(total)) {
        return problem(409, "Other modules' data goes with it", {
          type: PROBLEM_MODULE_DATA_DEPENDENTS,
          dependents: hanging,
        });
      }
      if (id === DETECTION_MODULE.id) reads.length = 0;
      if (id === 'plates') {
        reads.length = 0;
        vehicles.clear();
        for (const list of lists.values()) list.members = [];
      }
      if (id === FACES_MODULE.id) faces.deleteAll();
      if (id === SMART_SEARCH_MODULE.id) smartSearch.deleteAll();
      return noContent;
    },

    'GET tier2/backlog': () => (env.isAdmin() ? ok(200, backlog()) : forbidden()),

    'GET plates/reads': (_request, _id, query) => {
      const refused = refuseRead();
      if (refused) return refused;
      const objects = query.getAll('object');
      const camera = query.get('camera');
      const text = query.get('text');
      const list = query.get('list');
      const from = query.get('from');
      const to = query.get('to');
      const items = reads
        .filter((read) => env.mayPlayBack(read.camera))
        .filter((read) => camera === null || read.camera === camera)
        .filter((read) => objects.length === 0 || objects.includes(read.objectId))
        .filter((read) => from === null || read.at >= from)
        .filter((read) => to === null || read.at < to)
        .flatMap((read) => {
          if (text === null || normal(text).replace(/[?*]/g, '') === '')
            return [asRead(read, null)];
          const match = matchOf(text, read.text);
          return match === null
            ? []
            : [
                asRead(
                  read,
                  match,
                  match === 'part'
                    ? partOf(text, read.text)
                    : match === 'near'
                      ? nearOf(text, read.text)
                      : null,
                ),
              ];
        })
        .filter((read) => list === null || read.lists.some((one) => one.id === list))
        // The box's order: the read itself first, then a part of it, then one edit off; newest
        // first within each.
        .toSorted((a, b) => rankOf(a.match) - rankOf(b.match) || b.at.localeCompare(a.at));
      return ok(200, { items, next: null });
    },

    // The modules here answer at their own routes; this is the route of one the mock does not have.
    'GET {module}/{things}': () => notFound('The module was not found'),

    'GET plates/lists': () => refuseRead() ?? ok(200, { items: [...lists.values()].map(asList) }),

    'POST plates/lists': (request) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const errors = nameErrors(request.name);
      if (errors.length > 0) return invalid(errors);
      const name = request.name.trim();
      const list = {
        id: newId('list'),
        name,
        members: [],
        ruleId: env.listFilter?.make(PLATES_MODULE.id, name, 'plate') ?? null,
      };
      lists.set(list.id, list);
      return ok(201, asList(list));
    },

    'PUT plates/lists/{id}': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const list = lists.get(id);
      if (!list) return notFound('The list was not found');
      const errors = nameErrors(request.name);
      if (errors.length > 0) return invalid(errors);
      list.name = request.name.trim();
      if (list.ruleId) env.listFilter?.rename(list.ruleId, list.name);
      return ok(200, asList(list));
    },

    'DELETE plates/lists/{id}': (_request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const list = lists.get(id);
      if (!list) return notFound('The list was not found');
      lists.delete(id);
      if (list.ruleId) env.listFilter?.drop(list.ruleId);
      return noContent;
    },

    'GET plates/lists/{id}/members': (_request, id) => {
      const refused = refuseRead();
      if (refused) return refused;
      const list = lists.get(id);
      if (!list) return notFound('The list was not found');
      const items = list.members.flatMap((member) => {
        const vehicle = vehicles.get(member);
        return vehicle ? [asMember(vehicle)] : [];
      });
      return ok(200, { items });
    },

    'POST plates/lists/{id}/members': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const list = lists.get(id);
      if (!list) return notFound('The list was not found');
      let text: string;
      let vehicleName: string | undefined;
      if ('readId' in request) {
        const read = reads.find((one) => one.id === request.readId);
        if (!read) return invalid([{ path: 'readId', message: 'The read was not found.' }]);
        text = read.text;
      } else {
        const errors = textErrors([request.text]);
        if (errors.length > 0)
          return invalid([{ path: 'text', message: errors[0]?.message ?? '' }]);
        text = request.text;
        vehicleName = request.vehicleName;
      }
      // The vehicle whose plate folds to the same text, or a new one.
      let vehicle = vehicleOf(text);
      if (!vehicle) {
        vehicle = {
          id: newId('vehicle'),
          name: vehicleName?.trim() || normal(text),
          texts: [text],
        };
        vehicles.set(vehicle.id, vehicle);
      }
      if (!list.members.includes(vehicle.id)) list.members.push(vehicle.id);
      return ok(201, asMember(vehicle));
    },

    'DELETE plates/lists/{id}/members/{identityId}': (_request, id, query) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const list = lists.get(id);
      // The router hands a route's second parameter over in the query, under its name.
      const member = query.get('identityId') ?? '';
      if (!list?.members.includes(member)) return notFound('The member was not found');
      list.members = list.members.filter((one) => one !== member);
      return noContent;
    },

    'GET plates/vehicles': () =>
      refuseRead() ?? ok(200, { items: [...vehicles.values()].map(asVehicle) }),

    'POST plates/vehicles': (request) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const errors = [...nameErrors(request.name), ...textErrors(request.texts)];
      if (errors.length > 0) return invalid(errors);
      const vehicle = {
        id: newId('vehicle'),
        name: request.name.trim(),
        texts: [...request.texts],
      };
      vehicles.set(vehicle.id, vehicle);
      return ok(201, asVehicle(vehicle));
    },

    'PUT plates/vehicles/{id}': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const vehicle = vehicles.get(id);
      if (!vehicle) return notFound('The vehicle was not found');
      const errors = [...nameErrors(request.name), ...textErrors(request.texts)];
      if (errors.length > 0) return invalid(errors);
      vehicle.name = request.name.trim();
      vehicle.texts = [...request.texts];
      return ok(200, asVehicle(vehicle));
    },

    'DELETE plates/vehicles/{id}': (_request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      if (!vehicles.delete(id)) return notFound('The vehicle was not found');
      for (const list of lists.values()) list.members = list.members.filter((one) => one !== id);
      return noContent;
    },

    'GET plates/static-places': (_request, _id, query) => {
      if (!env.isAdmin()) return forbidden();
      const camera = query.get('camera');
      return ok(200, {
        items: staticPlaces.filter((one) => camera === null || one.camera === camera),
      });
    },

    'DELETE plates/static-places/{id}': (_request, id) => {
      if (!env.isAdmin()) return forbidden();
      if (!platesOn()) {
        return problem(409, 'Licence plates is off', {
          type: PROBLEM_MODULE_OFF,
          detail: 'Switch Licence plates on for a camera to change its data.',
        });
      }
      // Gone or never there: 204 all the same.
      const at = staticPlaces.findIndex((one) => one.id === id);
      if (at >= 0) staticPlaces.splice(at, 1);
      return noContent;
    },

    'POST reindex': (request) => {
      if (!env.isAdmin()) return forbidden();
      if (!modules().some((module) => module.id === request.module)) {
        return notFound('The module was not found');
      }
      if (!(Date.parse(request.from) < Date.parse(request.to))) {
        return invalid([{ path: 'to', message: 'The range ends after it starts.' }]);
      }
      if ((request.allCameras === true) === (request.camera !== undefined)) {
        return invalid([
          { path: 'camera', message: 'Name one camera, or set allCameras and no camera.' },
        ]);
      }
      if (request.camera !== undefined && !env.cameraIds().includes(request.camera)) {
        return notFound('The camera was not found');
      }
      const module = modules().find((one) => one.id === request.module);
      if (
        request.camera !== undefined &&
        module !== undefined &&
        module.switch !== '' &&
        !isOn(env.cameraValue(request.camera, module.switch))
      ) {
        return problem(409, 'The module is off for this camera', {
          type: PROBLEM_MODULE_OFF,
          detail: `Switch ${module.name} on for this camera first.`,
        });
      }
      const job: ReindexJob = {
        id: newId('reindex'),
        camera: request.camera ?? null,
        module: request.module,
        from: request.from,
        to: request.to,
        state: 'queued',
        objectsDone: 0,
        objectsTotal: 0,
        footageGone: 0,
        objectsFailed: 0,
        objectsUnchanged: 0,
        modelVersion: '',
        requestedBy: env.userName(),
        requestedAt: new Date(env.now).toISOString(),
      };
      jobs.set(job.id, job);
      return ok(202, job);
    },

    'POST reindex/stale': (request) => {
      if (!env.isAdmin()) return forbidden();
      if (!modules().some((module) => module.id === request.module)) {
        return notFound('The module was not found');
      }
      // Each camera over its own stale hours: the mock's are its last three.
      const to = new Date(env.now).toISOString();
      const from = new Date(env.now - 3 * 3_600_000).toISOString();
      const items = env.cameraIds().map((camera) => {
        const job: ReindexJob = {
          id: newId('reindex'),
          camera,
          module: request.module,
          from,
          to,
          state: 'queued',
          objectsDone: 0,
          objectsTotal: 0,
          footageGone: 0,
          objectsFailed: 0,
          objectsUnchanged: 0,
          modelVersion: '',
          requestedBy: env.userName(),
          requestedAt: to,
        };
        jobs.set(job.id, job);
        return job;
      });
      return ok(202, { items });
    },

    'GET reindex/{id}': (_request, id) => {
      if (!env.isAdmin()) return forbidden();
      const job = jobs.get(id);
      if (job) advance(job);
      return job ? ok(200, job) : notFound('The job was not found');
    },

    'GET reindex': (_request, _id, query) => {
      if (!env.isAdmin()) return forbidden();
      // Newest first: every mock run is asked at the same instant, so the order is the order made,
      // and `next` is the id of a page's last finished run.
      const all = [...jobs.values()].reverse();
      all.forEach(advance);
      const limit = Number(query.get('limit') ?? 50);
      const going = all.filter((job) => job.state === 'queued' || job.state === 'running');
      const finished = all.filter((job) => job.state === 'done' || job.state === 'cancelled');
      const before = query.get('before');
      const from = before === null ? 0 : finished.findIndex((job) => job.id === before) + 1;
      const page = finished.slice(from, from + limit);
      const more = from + limit < finished.length;
      const last = page.at(-1);
      return ok(200, {
        items: [...going, ...page],
        ...(more && last ? { next: last.id } : {}),
      });
    },

    'POST reindex/{id}/cancel': (_request, id) => {
      if (!env.isAdmin()) return forbidden();
      const job = jobs.get(id);
      if (!job) return notFound('The job was not found');
      if (job.state === 'queued' || job.state === 'running') job.state = 'cancelled';
      return ok(200, job);
    },

    'GET reindex/stale': () => {
      if (!env.isAdmin()) return forbidden();
      // The cameras with plates on hold three hours read by an older model each.
      const items: ReindexStale[] = modules()
        .filter((module) => module.id === platesManifest.id)
        .map((module) => {
          const cameras = env
            .cameraIds()
            .filter((camera) => isOn(env.cameraValue(camera, module.switch)))
            .map((camera) => ({ camera, hours: 3, objects: 12 }));
          return {
            module: module.id,
            model: 'fpo-cct-xs-v2',
            modelVersion: '2026-11-10',
            hours: cameras.reduce((sum, one) => sum + one.hours, 0),
            cameras,
          };
        });
      return ok(200, { items });
    },
  };

  const unavailableSwitch = (path: string, value: unknown) => {
    if (value !== true) return null;
    const module = [PLATES_MODULE, FACES_MODULE, DETECTION_MODULE].find(
      (one) => one.switch === path && !catalogued(one),
    );
    return module
      ? `${module.name} is not available yet: there are no models for it to run.`
      : null;
  };

  /**
   * Search's plate text and lists: each read as its track's read event, as the box's
   * ingest writes it, and whether one passes the asked text (as written or with similar characters;
   * the one-character-off match is the box's) and lists. A module that is off has no events, and is
   * named as missing when a search asks for it.
   */
  const moduleSearch = (): MockModuleSearch => {
    const platesOn = moduleOf(PLATES_MODULE).on;
    // The faces module's face events, with Person and Unknown faces, while it runs.
    const facesOn = runs(moduleOf(FACES_MODULE));
    const [source = '', kind = ''] = (PLATES_MODULE.eventKinds[0] ?? '').split('.');
    const faceEvents = facesOn ? faces.searchEvents() : [];
    const faceObjects = new Set(faceEvents.map((one) => one.details.objectId));
    return {
      // Text needs plates; a list plates or faces; a person or unknown faces needs faces.
      missing: ({ text, lists: wanted, people, unknownFaces }) => {
        const needs = (path: string, module: Pick<ModuleInfo, 'id' | 'name'>) => ({
          path,
          module: module.id,
          name: module.name,
        });
        if (text !== null && !platesOn) return needs('text', PLATES_MODULE);
        if (wanted.length > 0 && !platesOn && !facesOn) return needs('list', PLATES_MODULE);
        if (facesOn) return null;
        if (people.length > 0) return needs('person', FACES_MODULE);
        return unknownFaces ? needs('unknownFaces', FACES_MODULE) : null;
      },
      events: [
        ...faceEvents,
        ...(platesOn ? reads : []).map((read) => ({
          event: {
            id: `event-${read.id}`,
            source,
            kind,
            cameraId: read.camera,
            severity: 'info' as const,
            start: read.at,
            end: new Date(Date.parse(read.at) + 5_000).toISOString(),
            message: 'Licence plates: read',
          },
          details: {
            rule: null,
            objectClass: null,
            confidence: read.confidence,
            timeSource: null,
            objectId: read.objectId,
          },
        })),
      ],
      passes: (details, { text, lists: wanted, people, unknownFaces }) => {
        const asksFaces = people.length > 0 || unknownFaces;
        if (faceObjects.has(details.objectId)) {
          return (
            text === null &&
            wanted.length === 0 &&
            asksFaces &&
            faces.searchPasses(details.objectId ?? '', people, unknownFaces)
          );
        }
        const read = reads.find((one) => one.objectId === details.objectId);
        if (read === undefined || asksFaces) return false;
        return (
          (text === null || matchOf(text, read.text) !== null) &&
          (wanted.length === 0 || asRead(read, null).lists.some((list) => wanted.includes(list.id)))
        );
      },
    };
  };

  /** The modules' refusals of their own filter conditions (Smart search's sentence). */
  const conditionErrors = (condition: FilterCondition): FieldError[] =>
    smartSearch.conditionErrors(condition);

  const filterGroups = () =>
    MODULE_FILTER_GROUPS.filter((group) =>
      modules().some((module) => module.id === group.id && runs(module)),
    );

  return { handlers, unavailableSwitch, moduleSearch, conditionErrors, filterGroups };
}
