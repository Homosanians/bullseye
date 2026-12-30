/*
 * The mock's face recognition routes: sightings, face lists, people and their samples,
 * unknown face groups and calibration. Served from memory: what is saved here stays until the page
 * reloads. Kept in the module's folder (so that the core names no module) and served through the
 * `mockPhase1f`, which owns `GET modules` and so knows whether face recognition is on.
 *
 * While the module is off, every write answers 409 `PROBLEM_MODULE_OFF`; its reads always answer.
 * Every write is an admin's.
 *
 * The seed is made up: no real face, name or picture is ever in git. Two
 * people, "Person A" (on the list "Staff") and "Person B"; three sightings on `gate`: Person A named
 * by one face, an unknown face the middle tier suggests is Person A, and an unknown face; four groups
 * of unknown faces on several cameras. The threshold is not calibrated, so no match is called "high".
 */
import type { Answer } from '../../api/mockPhase1f';
import {
  FACE_CALIBRATION_REVIEWED_MIN,
  FACE_CALIBRATION_WRONG_MIN,
  FACE_GROUP_RESOLVES,
  FACE_SAMPLES_MAX,
  FACE_VERDICTS,
  PROBLEM_CALIBRATION_NOT_PROPOSED,
  PROBLEM_CALIBRATION_CHANGED,
  PROBLEM_FACE_GROUP_LINKED,
  PROBLEM_FACE_NOT_PERSON,
  PROBLEM_FACE_SPLIT_FROM,
  PROBLEM_FORBIDDEN,
  PROBLEM_MODULE_OFF,
  PROBLEM_NOT_FOUND,
  PROBLEM_VALIDATION,
  type ApiRoutes,
  type BoxEventModel,
  type EventDetails,
  type FaceCalibration,
  type FaceConfidenceWord,
  type FaceGroupEnrolled,
  type FaceIdentity,
  type FaceIdentityRef,
  type FaceIdentitySummary,
  type FaceList,
  type FaceListMember,
  type FaceMethod,
  type FaceSample,
  type FaceSampleBlock,
  type FaceSampleCheck,
  type FaceSighting,
  type FaceVerdict,
  type FieldError,
  type PHASE_1H_ROUTES,
  type PRIVACY_ROUTES,
  type ProblemDetails,
  type UnknownFaceGroup,
} from '../../api/types';
import manifest from './manifest.json';
import { MOCK_PRIVACY_PRESETS } from './mockPrivacy';

/** The demo's face crop of a photo: a plain grey square, as a JPEG address. No real face anywhere. */
const MOCK_PHOTO_CROP =
  'data:image/jpeg;base64,/9j/4AAQSkZJRgABAQEASABIAAD/2wBDAP//////////////////////////////////////////////////////////////////////////////////////wgALCAABAAEBAREA/8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABPxA=';

export type FacesHandlers = {
  [Key in (typeof PHASE_1H_ROUTES)[number] | (typeof PRIVACY_ROUTES)[number]]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

export interface FacesMockEnv {
  /** The mock's clock, in Unix milliseconds. */
  now: number;
  /** Whether the signed-in user may see the camera's recordings (a sighting is read with them). */
  mayPlayBack(cameraId: string): boolean;
  /**
   * The signed-in user's level of the faces feature: view reads the people,
   * the lists and the faces, manage changes them. Admins manage; anyone else has none until given.
   */
  level(): 'none' | 'view' | 'manage';
  /** Whether face recognition is on, globally or for any camera. */
  isOn(): boolean;
  /** `faces.match_threshold`: the global value, or a camera's with its override. */
  threshold(cameraId?: string): number;
  /** `faces.high_margin`: how far above the threshold a calibrated name is high. */
  highMargin(): number;
  /**
   * Writes the global `faces.match_threshold`, as an accepted calibration does on the box (its
   * revision moves on). Absent: the mock keeps the accepted value to itself.
   */
  setThreshold?: (value: number) => void;
  /** `faces.min_size` of a camera: a sample needs at least this and 80 px. Absent: 80. */
  minSize?: (cameraId: string) => number;
  /** The filter a new list is born with, as the plate lists'. Absent: a list has none. */
  listFilter?: {
    make(name: string): string | null;
    rename(filterId: string, name: string): void;
    drop(filterId: string): void;
  };
  /** The signed-in user's name, for a sample's `addedBy`. */
  userName(): string;
}

export interface FacesMock {
  handlers: FacesHandlers;
  /** Each sighting as its track's face event, as the box's ingest writes it (Search). */
  searchEvents(): { event: BoxEventModel; details: EventDetails }[];
  /**
   * Whether a face event passes Search's Person (a face that named one of `people` with its word)
   * or Unknown faces (one that named no one, a suggestion too); only on cameras the user may watch.
   */
  searchPasses(objectId: string, people: readonly string[], unknownFaces: boolean): boolean;
  /** `DELETE modules/faces/data`: everything the module made goes. */
  deleteAll(): void;
}

const NAME_MAX = 64;
/** The face event of a track, as the manifest names it (`server_analytics.face`). */
const [FACE_EVENT_SOURCE = '', FACE_EVENT_KIND = ''] = (manifest.eventKinds[0] ?? '').split('.');
/** The most sightings a page holds, and the most tracks one `object=` ask names. */
const SIGHTINGS_PAGE = 50;

const ok = <Body>(status: 200 | 201, body: Body): Answer<Body> => ({ kind: 'ok', status, body });
const noContent: Answer<undefined> = { kind: 'ok', status: 204, body: undefined };
const problem = (status: number, title: string, extra: Partial<ProblemDetails> = {}) =>
  ({
    kind: 'problem',
    problem: { type: 'about:blank', title, status, ...extra },
  }) satisfies Answer<never>;
const invalid = (errors: FieldError[]) =>
  problem(422, 'Some fields are not valid', { type: PROBLEM_VALIDATION, errors });
const notFound = (what: string) => problem(404, what, { type: PROBLEM_NOT_FOUND });
const forbidden = () => problem(403, 'You may not do this', { type: PROBLEM_FORBIDDEN });

/** The owner's sample floor (`FaceEnrolment.LeastSizePx`): recognition may go lower, a sample never does. */
const SAMPLE_LEAST_PX = 80;
/** The least quality of a sample (`FaceEnrolment.LeastQuality`). */
const SAMPLE_LEAST_QUALITY = 0.3;
/** The least quality a face is recognised at (`FaceClarity.LeastQuality`): lower than a sample's. */
const RECOGNITION_LEAST_QUALITY = 0.1;

interface StoredSighting {
  id: string;
  objectId: string;
  camera: string;
  at: string;
  identityId: string | null;
  method: FaceMethod;
  confidence: number | null;
  suggestion: { identityId: string; confidence: number } | null;
  quality: number;
  /** The face's height on the main stream's picture. */
  sizePx: number;
  /** The AI host marked the face small. */
  small?: boolean;
  /** The sample its name matched, kept with the decision; none for a row decided before. */
  matchedSampleId?: string | null;
}

/** Whether a sighting's face may be a sample, and why not: the server's `FaceEnrolment.Verdict`. */
function sampleCheck(
  sighting: Pick<StoredSighting, 'quality' | 'sizePx' | 'small'>,
  minSize: number,
): FaceSampleCheck {
  const neededPx = Math.max(SAMPLE_LEAST_PX, minSize);
  const high = sighting.sizePx >= neededPx;
  const small = sighting.small === true;
  const reason: FaceSampleBlock | null = !high
    ? 'too_small'
    : small
      ? 'marked_small'
      : sighting.quality < SAMPLE_LEAST_QUALITY
        ? 'low_quality'
        : null;
  return { eligible: reason === null, reason, sizePx: sighting.sizePx, neededPx };
}

/** Why a sighting may not be a sample, in the server's plain words (`FaceSampleCheckModel.Refusal`). */
function sampleRefusal(check: FaceSampleCheck): string {
  switch (check.reason) {
    case 'too_small':
      return `This face is ${String(check.sizePx)} pixels high; a sample needs at least ${String(check.neededPx)}. Smaller faces can still be recognised.`;
    case 'marked_small':
      return 'This face was marked too small to be a sample.';
    case 'low_quality':
      return 'This face is not sharp or frontal enough to be a sample.';
    default:
      return 'No face of this sighting is kept that can be a sample.';
  }
}

interface StoredIdentity {
  id: string;
  name: string;
  createdAt: string;
  samples: FaceSample[];
}

interface StoredGroup {
  id: string;
  /**
   * Its sightings, one per track (`id`), the face's picture under the track's id: the best face's quality, its height (120 px when
   * left out) and whether the AI host marked it small.
   */
  sightings: {
    id: string;
    camera: string;
    at: string;
    quality: number;
    sizePx?: number;
    small?: boolean;
  }[];
  /** The person enrolled already whom the group looks like, if any: naming it asks first. */
  linkedTo?: string;
}

/** A face list: its people and its own break between pushes (null follows the setting). */
interface StoredList {
  id: string;
  name: string;
  members: string[];
  cooldownSeconds: number | null;
  ruleId?: string | null;
}

export function createFacesMock(env: FacesMockEnv): FacesMock {
  const iso = (offsetMs: number) => new Date(env.now + offsetMs).toISOString();
  let nextId = 1;
  const newId = (prefix: string) => `${prefix}-${String(nextId++)}`;

  const sampleOf = (id: string, sightingId: string | null, quality: number): FaceSample => ({
    id,
    source: sightingId === null ? 'upload' : 'sighting',
    sightingId,
    quality,
    addedBy: 'admin',
    addedAt: iso(-7 * 86_400_000),
    cropUrl: '',
  });
  const identities = new Map<string, StoredIdentity>([
    [
      'person-a',
      {
        id: 'person-a',
        name: 'Person A',
        createdAt: iso(-7 * 86_400_000),
        samples: [sampleOf('sample-a1', null, 0.9)],
      },
    ],
    [
      'person-b',
      {
        id: 'person-b',
        name: 'Person B',
        createdAt: iso(-3 * 86_400_000),
        samples: [sampleOf('sample-b1', null, 0.8)],
      },
    ],
  ]);
  const lists = new Map<string, StoredList>([
    [
      'face-list-staff',
      { id: 'face-list-staff', name: 'Staff', members: ['person-a'], cooldownSeconds: null },
    ],
  ]);
  const sightings: StoredSighting[] = [
    {
      id: 'face-1',
      objectId: 'object-face-1',
      camera: 'gate',
      at: iso(-4 * 60_000),
      identityId: 'person-a',
      method: 'face',
      confidence: 0.82,
      suggestion: null,
      quality: 0.85,
      sizePx: 120,
      matchedSampleId: 'sample-a1',
    },
    {
      id: 'face-2',
      objectId: 'object-face-2',
      camera: 'gate',
      at: iso(-25 * 60_000),
      identityId: null,
      method: 'face_crops_body',
      confidence: null,
      suggestion: { identityId: 'person-a', confidence: 0.47 },
      quality: 0.4,
      sizePx: 96,
    },
    {
      id: 'face-3',
      objectId: 'object-face-3',
      camera: 'gate',
      at: iso(-70 * 60_000),
      identityId: null,
      method: 'face',
      confidence: null,
      suggestion: null,
      quality: 0.7,
      sizePx: 110,
    },
    // Recognised on a camera whose faces.min_size is lowered to 64 px, but under the 80 px sample floor.
    {
      id: 'face-4',
      objectId: 'object-face-4',
      camera: 'gate',
      at: iso(-30 * 3_600_000),
      identityId: 'person-a',
      method: 'face',
      confidence: 0.8,
      suggestion: null,
      quality: 0.6,
      sizePx: 70,
    },
  ];
  const groups = new Map<string, StoredGroup>([
    [
      'group-1',
      {
        id: 'group-1',
        sightings: [
          { id: 'track-1a', camera: 'gate', at: iso(-70 * 60_000), quality: 0.7 },
          { id: 'track-1b', camera: 'gate', at: iso(-72 * 60_000), quality: 0.55 },
          { id: 'track-1c', camera: 'dune', at: iso(-26 * 3_600_000), quality: 0.6 },
          { id: 'track-1d', camera: 'gate', at: iso(-26.5 * 3_600_000), quality: 0.4 },
          { id: 'track-1e', camera: 'dune', at: iso(-50 * 3_600_000), quality: 0.45 },
          { id: 'track-1f', camera: 'gate', at: iso(-50.2 * 3_600_000), quality: 0.5 },
        ],
      },
    ],
    [
      'group-2',
      {
        id: 'group-2',
        sightings: [
          { id: 'track-2a', camera: 'porch', at: iso(-3 * 3_600_000), quality: 0.6 },
          { id: 'track-2b', camera: 'porch', at: iso(-27 * 3_600_000), quality: 0.5 },
          { id: 'track-2c', camera: 'porch', at: iso(-75 * 3_600_000), quality: 0.4 },
        ],
      },
    ],
    [
      'group-3',
      {
        id: 'group-3',
        sightings: [
          { id: 'track-3a', camera: 'yard', at: iso(-240 * 3_600_000), quality: 0.6 },
          { id: 'track-3b', camera: 'yard', at: iso(-241 * 3_600_000), quality: 0.5 },
        ],
      },
    ],
    [
      'group-4',
      {
        id: 'group-4',
        sightings: [{ id: 'track-4a', camera: 'gate', at: iso(-5 * 60_000), quality: 0.6 }],
      },
    ],
    [
      // No face fit to be a sample: too blurry, or under the 80 px floor. Its faces stay in Recent sightings, never in Unknown faces.
      'group-5',
      {
        id: 'group-5',
        sightings: [
          { id: 'track-5a', camera: 'porch', at: iso(-8 * 3_600_000), quality: 0.2 },
          { id: 'track-5b', camera: 'porch', at: iso(-9 * 3_600_000), quality: 0.7, sizePx: 64 },
        ],
      },
    ],
  ]);
  /** The photos checked, by token, and the save each came to. */
  const photos = new Map<
    string,
    { quality: number; saved: { identityId: string; created: boolean } | null }
  >();
  /** What each naming request did: the same request again answers the same. */
  const named = new Map<string, { identityId: string; created: boolean; enrolled?: number }>();
  /** Each reviewed sighting's verdict, at the score it was named with. */
  const verdicts = new Map<string, { verdict: FaceVerdict; score: number }>();

  const refOf = (identityId: string | null): FaceIdentityRef | null => {
    const identity = identityId === null ? undefined : identities.get(identityId);
    return identity ? { id: identity.id, name: identity.name } : null;
  };
  const listsOf = (identityId: string | null) =>
    identityId === null
      ? []
      : [...lists.values()]
          .filter((list) => list.members.includes(identityId))
          .map((list) => ({ id: list.id, name: list.name }));
  let calibrated = false;
  /** When the latest calibration was accepted. */
  let calibratedAt: string | null = null;
  let calibratedThreshold: number | null = null;
  /** The threshold accepted from calibration, for a mock that cannot write settings (`setThreshold`). */
  let accepted: number | null = null;
  /**
   * "high" at the threshold plus `faces.high_margin` once calibrated, "likely" at it; before
   * calibration "likely" at most.
   */
  const wordOf = (confidence: number | null, camera: string): FaceConfidenceWord | null => {
    const threshold = env.threshold(camera);
    if (confidence === null || confidence < threshold) return null;
    return calibrated && confidence + 1e-9 >= threshold + env.highMargin() ? 'high' : 'likely';
  };

  const checkOf = (sighting: StoredSighting) =>
    sampleCheck(sighting, env.minSize?.(sighting.camera) ?? SAMPLE_LEAST_PX);
  /** As the server's `HasFaceFitToEnrol`: a group shown has a face fit to be a sample, by the rule naming refuses by. */
  const hasFaceFitToEnrol = (group: StoredGroup) =>
    group.sightings.some(
      (one) =>
        sampleCheck(
          { quality: one.quality, sizePx: one.sizePx ?? 120, small: one.small },
          env.minSize?.(one.camera) ?? SAMPLE_LEAST_PX,
        ).eligible,
    );
  /** The refusal of a sighting whose face may not be a sample, as the server answers it; null when it may. */
  const unusable = (sighting: StoredSighting, path: string) => {
    const check = checkOf(sighting);
    return check.eligible ? null : invalid([{ path, message: sampleRefusal(check) }]);
  };
  const asSighting = (sighting: StoredSighting): FaceSighting => {
    const suggested = sighting.suggestion && refOf(sighting.suggestion.identityId);
    return {
      id: sighting.id,
      objectId: sighting.objectId,
      camera: sighting.camera,
      at: sighting.at,
      identity: refOf(sighting.identityId),
      lists: listsOf(sighting.identityId),
      method: sighting.method,
      confidence: sighting.confidence,
      word: wordOf(sighting.confidence, sighting.camera),
      suggestion:
        sighting.suggestion && suggested
          ? { identity: suggested, confidence: sighting.suggestion.confidence }
          : null,
      cropUrl: `api/v1/faces/sightings/${sighting.id}/crop`,
      sample: checkOf(sighting),
      quality: sighting.quality,
      // The server's recognition floor (FaceClarity.LeastQuality): an unclear face names no one.
      unclear: sighting.quality < RECOGNITION_LEAST_QUALITY ? 'low_quality' : null,
      matchedSample: matchedOf(sighting),
      heldAsSample:
        sighting.identityId !== null &&
        (identities
          .get(sighting.identityId)
          ?.samples.some((sample) => sample.sightingId === sighting.id) ??
          false),
    };
  };
  /** The sample a sighting's name matched, while it is still that person's. */
  function matchedOf(sighting: StoredSighting): FaceSighting['matchedSample'] {
    const person = sighting.identityId === null ? undefined : identities.get(sighting.identityId);
    const sample = person?.samples.find((one) => one.id === sighting.matchedSampleId);
    return person && sample
      ? {
          id: sample.id,
          cropUrl: `api/v1/faces/identities/${person.id}/samples/${sample.id}/crop`,
        }
      : null;
  }
  /** The people each sighting was said not to be (Not <name>): never named as them again. */
  const notPeople = new Map<string, Set<string>>();
  /**
   * The splits (Split off): the sightings kept in a group and those taken apart. One is there from
   * the start, so the split warning can be seen: track-2a was split off from face-1 (Person A).
   */
  const splits: { kept: string[]; apart: string[] }[] = [{ kept: ['face-1'], apart: ['track-2a'] }];
  /** Whether the sighting was split off from the person earlier, by the server's rule (PR 548). */
  function splitFrom(sightingId: string, identity: StoredIdentity): boolean {
    const across = splits.flatMap((split) =>
      split.kept.includes(sightingId)
        ? split.apart
        : split.apart.includes(sightingId)
          ? split.kept
          : [],
    );
    return across.some(
      (other) =>
        identity.samples.some((sample) => sample.sightingId === other) ||
        sightings.some((one) => one.id === other && one.identityId === identity.id),
    );
  }
  /** An add of a face split off from the person earlier asks first (409), as the server does. */
  function askSplit(sighting: StoredSighting, identity: StoredIdentity, confirmed?: boolean) {
    if (confirmed === true || !splitFrom(sighting.id, identity)) return undefined;
    return problem(409, 'This face was split off from this person earlier', {
      type: PROBLEM_FACE_SPLIT_FROM,
      detail: `It was split off from ${identity.name}'s faces. Add it to them anyway?`,
      splitFrom: { id: identity.id, name: identity.name },
    });
  }
  /** A sighting decided again after a sample was added: it names the person, matching that sample. */
  function decideAs(sighting: StoredSighting, identityId: string, sampleId: string) {
    if (notPeople.get(sighting.id)?.has(identityId) === true) return;
    sighting.identityId = identityId;
    sighting.method = 'face';
    sighting.confidence = Math.max(sighting.confidence ?? 0, 0.9);
    sighting.suggestion = null;
    sighting.matchedSampleId = sampleId;
  }
  /** Not <name>: kept, and the sighting names that person no more. */
  function notPerson(sighting: StoredSighting, identityId: string) {
    notPeople.set(sighting.id, new Set([...(notPeople.get(sighting.id) ?? []), identityId]));
    if (sighting.identityId === identityId) {
      sighting.identityId = null;
      sighting.confidence = null;
      sighting.matchedSampleId = null;
    }
  }
  /**
   * An add to a person the sighting was said not to be asks first (409), as the server does; once
   * confirmed, the Not is taken back.
   */
  function askNotPerson(
    sighting: StoredSighting,
    identity: StoredIdentity,
    confirmed: boolean | undefined,
  ) {
    const said = notPeople.get(sighting.id);
    if (said?.has(identity.id) !== true) return undefined;
    if (confirmed !== true) {
      return problem(409, 'This face was said not to be this person', {
        type: PROBLEM_FACE_NOT_PERSON,
        detail: `You said this is not ${identity.name}. Add anyway?`,
        notPerson: { id: identity.id, name: identity.name },
      });
    }
    said.delete(identity.id);
    return undefined;
  }
  /** A group's sighting, made a sighting of its own once it is named (it leaves its group). */
  function groupSighting(id: string): StoredSighting | undefined {
    for (const group of groups.values()) {
      const found = group.sightings.find((one) => one.id === id);
      if (found) {
        group.sightings = group.sightings.filter((one) => one !== found);
        const sighting: StoredSighting = {
          id: found.id,
          objectId: found.id,
          camera: found.camera,
          at: found.at,
          identityId: null,
          method: 'face',
          confidence: null,
          suggestion: null,
          quality: found.quality,
          sizePx: 110,
        };
        sightings.push(sighting);
        return sighting;
      }
    }
    return undefined;
  }
  const sampleUrl = (identityId: string, sample: FaceSample): FaceSample => ({
    ...sample,
    cropUrl: `api/v1/faces/identities/${identityId}/samples/${sample.id}/crop`,
  });
  const bestSample = (identity: StoredIdentity) =>
    identity.samples.toSorted((a, b) => b.quality - a.quality)[0];
  const asIdentity = (identity: StoredIdentity): FaceIdentity => ({
    id: identity.id,
    name: identity.name,
    lists: listsOf(identity.id),
    samples: identity.samples.map((sample) => sampleUrl(identity.id, sample)),
    createdAt: identity.createdAt,
  });
  /** A group named or added to someone: the person, how many faces were enrolled, none left out. */
  const enrolledAs = (identity: StoredIdentity, enrolled = 0): FaceGroupEnrolled => ({
    ...asIdentity(identity),
    enrolled,
    leftOut: 0,
  });
  const asSummary = (identity: StoredIdentity): FaceIdentitySummary => {
    const best = bestSample(identity);
    return {
      id: identity.id,
      name: identity.name,
      sampleCount: identity.samples.length,
      lists: listsOf(identity.id),
      cropUrl: best ? sampleUrl(identity.id, best).cropUrl : null,
    };
  };
  const asMember = (identity: StoredIdentity): FaceListMember => {
    const summary = asSummary(identity);
    return {
      identityId: identity.id,
      name: identity.name,
      sampleCount: summary.sampleCount,
      cropUrl: summary.cropUrl,
    };
  };
  const asList = (list: StoredList): FaceList => ({
    id: list.id,
    name: list.name,
    memberCount: list.members.length,
    ruleId: list.ruleId ?? null,
    cooldownSeconds: list.cooldownSeconds,
  });
  const asGroup = (group: StoredGroup): UnknownFaceGroup => {
    const times = group.sightings.map((one) => one.at).toSorted();
    const linked = group.linkedTo === undefined ? undefined : identities.get(group.linkedTo);
    return {
      linkedPerson: linked === undefined ? null : { id: linked.id, name: linked.name },
      id: group.id,
      count: group.sightings.length,
      firstAt: times[0] ?? iso(0),
      lastAt: times.at(-1) ?? iso(0),
      cameras: [...new Set(group.sightings.map((one) => one.camera))],
      // As the server's: a group is drawn by its best face, the same picture as that sighting's.
      cropUrl: `api/v1/faces/unknown-groups/${group.sightings.toSorted((a, b) => b.quality - a.quality)[0]?.id ?? group.id}/crop`,
    };
  };

  /** The one-sided 95% Clopper-Pearson upper bound on the wrong share, as the server's. */
  function wrongUpperBound(wrong: number, kept: number): number {
    if (kept === 0 || wrong === kept) return 1;
    if (wrong === 0) return 1 - 0.05 ** (1 / kept);
    const atMost = (p: number) => {
      let term = kept * Math.log1p(-p);
      let sum = Math.exp(term);
      for (let k = 0; k < wrong; k++) {
        term += Math.log(kept - k) - Math.log(k + 1) + Math.log(p) - Math.log1p(-p);
        sum += Math.exp(term);
      }
      return sum;
    };
    let low = 0;
    let high = 1;
    for (let step = 0; step < 100; step++) {
      const middle = (low + high) / 2;
      if (atMost(middle) > 0.05) low = middle;
      else high = middle;
    }
    return high;
  }

  /**
   * The server's rule (`Calibration.Propose`, PR 461 review): a lowering only where the 95% upper
   * bound on the wrong share is under 1 in 100; a raise only when today's threshold keeps too many
   * wrong, to the lowest whole percent whose point estimate is under 1 in 100.
   */
  function propose(current: number): Pick<FaceCalibration, 'proposed' | 'rule' | 'lowerNeeds'> {
    const none = { proposed: null, rule: null, lowerNeeds: null };
    const reviewed = [...verdicts.values()];
    const wrongCount = reviewed.filter((one) => one.verdict === 'wrong').length;
    if (
      reviewed.length < FACE_CALIBRATION_REVIEWED_MIN ||
      wrongCount < FACE_CALIBRATION_WRONG_MIN
    ) {
      return none;
    }
    const kept = (threshold: number) => {
      const at = reviewed.filter((one) => one.score + 1e-9 >= threshold);
      const right = at.filter((one) => one.verdict === 'right').length;
      return { right, wrong: at.length - right };
    };
    const floor = Math.max(
      20,
      Math.floor(Math.min(...reviewed.map((one) => one.score)) * 100 + 1e-9),
    );
    const today = Math.min(99, Math.ceil(current * 100 - 1e-9));
    for (let percent = floor; percent < today; percent++) {
      const { right, wrong } = kept(percent / 100);
      if (right > 0 && wrongUpperBound(wrong, right + wrong) < 0.01) {
        return { proposed: percent / 100, rule: 'lower', lowerNeeds: null };
      }
    }
    let lowerNeeds: number | null = null;
    if (today - 1 >= floor) {
      const { right, wrong } = kept((today - 1) / 100);
      let more = 0;
      while (more < 1_000_000 && wrongUpperBound(wrong, right + wrong + more) >= 0.01) more++;
      lowerNeeds = more < 1_000_000 ? more : null;
    }
    const held = { proposed: null, rule: null, lowerNeeds };
    const now = kept(current);
    if (now.right > 0 && now.wrong < 0.01 * (now.right + now.wrong)) return held;
    for (let percent = Math.max(today, floor); percent <= 99; percent++) {
      const { right, wrong } = kept(percent / 100);
      if (right === 0) return held;
      if (wrong < 0.01 * (right + wrong)) {
        return { proposed: percent / 100, rule: 'raise', lowerNeeds: null };
      }
    }
    return held;
  }

  function calibration(): FaceCalibration {
    const reviewed = [...verdicts.values()];
    const current = accepted ?? env.threshold();
    return {
      reviewed: reviewed.length,
      wrong: reviewed.filter((one) => one.verdict === 'wrong').length,
      current,
      calibrated,
      calibratedAt,
      calibratedThreshold,
      ...propose(current),
    };
  }

  /** The refusal of a read: the faces feature at view or above. */
  function refuseRead(): Answer<never> | null {
    return env.level() === 'none' ? forbidden() : null;
  }

  /** The refusal of a write: the faces feature at manage, and only while face recognition is on. */
  function refuseWrite(): Answer<never> | null {
    if (env.level() !== 'manage') return forbidden();
    if (!env.isOn()) {
      return problem(409, 'Face recognition is off', {
        type: PROBLEM_MODULE_OFF,
        detail: 'Switch Face recognition on for a camera to change its data.',
      });
    }
    return null;
  }

  const nameErrors = (name: unknown): FieldError[] =>
    typeof name !== 'string' || name.trim() === '' || name.length > NAME_MAX
      ? [{ path: 'name', message: `Give it a name of at most ${String(NAME_MAX)} characters.` }]
      : [];

  /** Adds a sighting's face as a sample; at most FACE_SAMPLES_MAX, the lowest quality replaced. */
  function addSample(identity: StoredIdentity, sighting: StoredSighting): FaceSample {
    const sample: FaceSample = {
      id: newId('sample'),
      source: 'sighting',
      sightingId: sighting.id,
      quality: sighting.quality,
      addedBy: env.userName(),
      addedAt: iso(0),
      cropUrl: '',
    };
    if (identity.samples.length >= FACE_SAMPLES_MAX) {
      const lowest = identity.samples.toSorted((a, b) => a.quality - b.quality)[0];
      identity.samples = identity.samples.filter((one) => one !== lowest);
    }
    identity.samples.push(sample);
    decideAs(sighting, identity.id, sample.id);
    return sampleUrl(identity.id, sample);
  }

  const handlers: FacesHandlers = {
    // The jurisdiction presets suggest this module's retention values: a read that always answers.
    'GET privacy/presets': () => ok(200, MOCK_PRIVACY_PRESETS),

    'GET faces/sightings': (_request, _id, query) => {
      const refused = refuseRead();
      if (refused) return refused;
      const camera = query.get('camera');
      const from = query.get('from');
      const to = query.get('to');
      const identity = query.get('identity');
      const list = query.get('list');
      const unknown = query.get('unknown') === 'true';
      // The faces of a page of results' tracks, at most a page of them.
      const objects = new Set(query.getAll('object'));
      if (objects.size > SIGHTINGS_PAGE) {
        return invalid([{ path: 'object', message: `At most ${String(SIGHTINGS_PAGE)} tracks.` }]);
      }
      const items = sightings
        .filter((one) => objects.size === 0 || objects.has(one.objectId))
        .filter((one) => env.mayPlayBack(one.camera))
        .filter((one) => camera === null || one.camera === camera)
        .filter((one) => from === null || one.at >= from)
        .filter((one) => to === null || one.at < to)
        .filter((one) => identity === null || one.identityId === identity)
        .filter((one) => !unknown || one.identityId === null)
        .map(asSighting)
        .filter((one) => list === null || one.lists.some((ref) => ref.id === list))
        .toSorted((a, b) => b.at.localeCompare(a.at));
      return ok(200, { items, next: null });
    },

    'GET faces/lists': () => refuseRead() ?? ok(200, { items: [...lists.values()].map(asList) }),

    'POST faces/lists': (request) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const errors = nameErrors(request.name);
      if (errors.length > 0) return invalid(errors);
      const list: StoredList = {
        id: newId('face-list'),
        name: request.name.trim(),
        members: [],
        cooldownSeconds: null,
        ruleId: env.listFilter?.make(request.name.trim()) ?? null,
      };
      lists.set(list.id, list);
      return ok(201, asList(list));
    },

    'PUT faces/lists/{id}': (request, id) => {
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

    'PUT faces/lists/{id}/cooldown': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const list = lists.get(id);
      if (!list) return notFound('The list was not found');
      const asked = request.seconds;
      if (asked !== null && (!Number.isInteger(asked) || asked < 0 || asked > 86_400)) {
        return invalid([
          {
            path: 'seconds',
            message: "Give a break of 0 to 86400 seconds, or none to follow Bullseye's setting.",
          },
        ]);
      }
      list.cooldownSeconds = asked;
      return ok(200, asList(list));
    },

    'DELETE faces/lists/{id}': (_request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const list = lists.get(id);
      if (!list) return notFound('The list was not found');
      lists.delete(id);
      if (list.ruleId) env.listFilter?.drop(list.ruleId);
      return noContent;
    },

    'GET faces/lists/{id}/members': (_request, id) => {
      const refused = refuseRead();
      if (refused) return refused;
      const list = lists.get(id);
      if (!list) return notFound('The list was not found');
      const items = list.members.flatMap((member) => {
        const identity = identities.get(member);
        return identity ? [asMember(identity)] : [];
      });
      return ok(200, { items });
    },

    'POST faces/lists/{id}/members': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const list = lists.get(id);
      if (!list) return notFound('The list was not found');
      const identity = identities.get(request.identityId);
      if (!identity) return invalid([{ path: 'identityId', message: 'The person was not found.' }]);
      if (!list.members.includes(identity.id)) list.members.push(identity.id);
      return ok(201, asMember(identity));
    },

    'DELETE faces/lists/{id}/members/{identityId}': (_request, id, query) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const list = lists.get(id);
      // The router hands a route's second parameter over in the query, under its name.
      const member = query.get('identityId') ?? '';
      if (!list?.members.includes(member)) return notFound('The member was not found');
      list.members = list.members.filter((one) => one !== member);
      return noContent;
    },

    'GET faces/identities': () =>
      refuseRead() ?? ok(200, { items: [...identities.values()].map(asSummary) }),

    // How often each person was seen: the faces that named them, on cameras the user may watch.
    'GET faces/seen': () => {
      const refused = refuseRead();
      if (refused) return refused;
      const seen = new Map<string, { count: number; lastAt: string }>();
      for (const sighting of sightings) {
        if (sighting.identityId === null || !identities.has(sighting.identityId)) continue;
        if (!env.mayPlayBack(sighting.camera)) continue;
        const was = seen.get(sighting.identityId);
        seen.set(sighting.identityId, {
          count: (was?.count ?? 0) + 1,
          lastAt: was === undefined || was.lastAt < sighting.at ? sighting.at : was.lastAt,
        });
      }
      return ok(200, {
        items: [...seen]
          .map(([identityId, one]) => ({ identityId, ...one }))
          .toSorted((a, b) => b.lastAt.localeCompare(a.lastAt)),
      });
    },

    'POST faces/identities': (request) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const errors = nameErrors(request.name);
      const sighting =
        request.sightingId === undefined
          ? undefined
          : sightings.find((one) => one.id === request.sightingId);
      if (request.sightingId !== undefined && !sighting) {
        errors.push({ path: 'sightingId', message: 'The sighting was not found.' });
      }
      if (errors.length > 0) return invalid(errors);
      const refusedFace = sighting && unusable(sighting, 'sightingId');
      if (refusedFace) return refusedFace;
      const identity: StoredIdentity = {
        id: newId('person'),
        name: request.name.trim(),
        createdAt: iso(0),
        samples: [],
      };
      identities.set(identity.id, identity);
      if (sighting) addSample(identity, sighting);
      return ok(201, asIdentity(identity));
    },

    'GET faces/identities/{id}': (_request, id) => {
      const refused = refuseRead();
      if (refused) return refused;
      const identity = identities.get(id);
      return identity ? ok(200, asIdentity(identity)) : notFound('The person was not found');
    },

    'PUT faces/identities/{id}': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const identity = identities.get(id);
      if (!identity) return notFound('The person was not found');
      const errors = nameErrors(request.name);
      if (errors.length > 0) return invalid(errors);
      identity.name = request.name.trim();
      return ok(200, asIdentity(identity));
    },

    'DELETE faces/identities/{id}': (_request, id, query) => {
      if (env.level() !== 'manage') return forbidden();
      if (!identities.has(id)) return notFound('The person was not found');
      if (query.get('confirm') !== id) {
        return invalid([{ path: 'confirm', message: "Confirm with the person's id." }]);
      }
      // Everything for one person: their samples, list rows, and every sighting that named
      // or suggested them (its face and its vector). The events stay, as "deleted identity".
      identities.delete(id);
      for (const list of lists.values()) list.members = list.members.filter((one) => one !== id);
      for (let index = sightings.length - 1; index >= 0; index--) {
        const sighting = sightings[index];
        if (sighting?.identityId === id || sighting?.suggestion?.identityId === id) {
          sightings.splice(index, 1);
          verdicts.delete(sighting.id);
        }
      }
      return noContent;
    },

    'POST faces/identities/{id}/merge': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const into = identities.get(id);
      const from = identities.get(request.from);
      if (!into || !from) return notFound('The person was not found');
      if (into.id === from.id) {
        return invalid([{ path: 'from', message: 'A person cannot be merged into themselves.' }]);
      }
      if (request.confirm !== (from.name || from.id)) {
        return invalid([
          { path: 'confirm', message: 'Confirm with the name of the person merged in.' },
        ]);
      }
      // The best 20 samples of both, the lists of both, and every sighting that named or
      // suggested the one merged in names or suggests the one kept.
      into.samples = [...into.samples, ...from.samples]
        .sort((one, other) => other.quality - one.quality)
        .slice(0, 20);
      for (const list of lists.values()) {
        list.members = [...new Set(list.members.map((one) => (one === from.id ? into.id : one)))];
      }
      for (const sighting of sightings) {
        if (sighting.identityId === from.id) sighting.identityId = into.id;
        if (sighting.suggestion?.identityId === from.id) sighting.suggestion.identityId = into.id;
      }
      identities.delete(from.id);
      return ok(200, asIdentity(into));
    },

    'POST faces/identities/{id}/samples': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const identity = identities.get(id);
      if (!identity) return notFound('The person was not found');
      const sighting =
        sightings.find((one) => one.id === request.sightingId) ?? groupSighting(request.sightingId);
      if (!sighting || !env.mayPlayBack(sighting.camera)) {
        return invalid([{ path: 'sightingId', message: 'The sighting was not found.' }]);
      }
      // Already theirs: the sample it is, nothing added again.
      const held = identity.samples.find((sample) => sample.sightingId === sighting.id);
      if (held) return ok(200, sampleUrl(identity.id, held));
      // A face that names someone else, or is one of their samples, is asked about first.
      const linked =
        (sighting.identityId === null ? undefined : identities.get(sighting.identityId)) ??
        [...identities.values()].find((one) =>
          one.samples.some((sample) => sample.sightingId === sighting.id),
        );
      if (linked && linked.id !== id && request.resolve === undefined) {
        return problem(409, 'This face looks like someone already enrolled', {
          type: PROBLEM_FACE_GROUP_LINKED,
          detail: `Add it to ${linked.name} or to the person chosen anyway.`,
          linkedPerson: { id: linked.id, name: linked.name },
        });
      }
      const asked =
        askSplit(sighting, identity, request.confirmSplit) ??
        askNotPerson(sighting, identity, request.confirmNotPerson);
      if (asked) return asked;
      return unusable(sighting, 'sightingId') ?? ok(201, addSample(identity, sighting));
    },

    'DELETE faces/identities/{id}/samples/{sampleId}': (_request, id, query) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const identity = identities.get(id);
      const sampleId = query.get('sampleId') ?? '';
      if (!identity?.samples.some((sample) => sample.id === sampleId)) {
        return notFound('The sample was not found');
      }
      identity.samples = identity.samples.filter((sample) => sample.id !== sampleId);
      return noContent;
    },

    // A group shows only the faces seen on cameras whose recordings the user may watch; one with none is not shown, nor one with
    // no face fit to be a sample (whole: its other faces still count).
    'GET faces/unknown-groups': () =>
      refuseRead() ??
      ok(200, {
        items: [...groups.values()]
          .map((group) => ({
            ...group,
            sightings: group.sightings.filter((one) => env.mayPlayBack(one.camera)),
          }))
          .filter((group) => group.sightings.length > 0 && hasFaceFitToEnrol(group))
          .map(asGroup),
        truncated: false,
      }),

    // A group's sightings, newest first, a page at a time; only those the user may watch.
    'GET faces/unknown-groups/{id}/sightings': (_request, id, query) => {
      const refused = refuseRead();
      if (refused) return refused;
      const group = groups.get(id);
      const shown = (group?.sightings ?? [])
        .filter((one) => env.mayPlayBack(one.camera))
        .toSorted((a, b) => b.at.localeCompare(a.at) || b.id.localeCompare(a.id));
      if (shown.length === 0) return notFound('The group was not found');
      const limit = Number(query.get('limit') ?? SIGHTINGS_PAGE);
      if (!Number.isInteger(limit) || limit < 1 || limit > SIGHTINGS_PAGE) {
        return invalid([{ path: 'limit', message: `Ask for 1 to ${String(SIGHTINGS_PAGE)}.` }]);
      }
      const cursor = query.get('cursor');
      const from = cursor === null ? 0 : shown.findIndex((one) => one.id === cursor) + 1;
      const page = shown.slice(from, from + limit);
      return ok(200, {
        items: page.map((one) => ({
          id: one.id,
          camera: one.camera,
          at: one.at,
          cropUrl: `api/v1/faces/unknown-groups/${one.id}/crop`,
        })),
        next: from + limit < shown.length ? (page.at(-1)?.id ?? null) : null,
      });
    },

    // Split off: the sightings given go into a group of their own; the same split again changes nothing.
    'POST faces/unknown-groups/{id}/split': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const asked = [...new Set(request.sightingIds)];
      const apart = [...groups.values()].find(
        (one) =>
          one.id !== id &&
          one.sightings.length === asked.length &&
          one.sightings.every((sighting) => asked.includes(sighting.id)),
      );
      const group = groups.get(id);
      if (apart && asked.length > 0)
        return ok(200, { groupId: group?.id ?? null, splitGroupId: apart.id });
      if (!group) return notFound('The group was not found');
      const moving = group.sightings.filter((one) => asked.includes(one.id));
      if (asked.length === 0 || moving.length !== asked.length) {
        return invalid([
          { path: 'sightingIds', message: 'Only sightings of this group can be split off.' },
        ]);
      }
      if (moving.length === group.sightings.length) {
        return invalid([
          { path: 'sightingIds', message: 'Leave at least one sighting in the group.' },
        ]);
      }
      group.sightings = group.sightings.filter((one) => !asked.includes(one.id));
      const made: StoredGroup = { id: newId('split-group'), sightings: moving };
      groups.set(made.id, made);
      splits.push({
        kept: group.sightings.map((one) => one.id),
        apart: moving.map((one) => one.id),
      });
      return ok(200, { groupId: group.id, splitGroupId: made.id });
    },

    'POST faces/unknown-groups/{id}/name': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      // The same request a moment ago: the same answer, as the server answers a double submit.
      const key = JSON.stringify([
        id,
        request.name,
        request.listIds.toSorted(),
        request.resolve ?? null,
      ]);
      const before = named.get(key);
      const made = before === undefined ? undefined : identities.get(before.identityId);
      if (made && before) return ok(before.created ? 201 : 200, enrolledAs(made, before.enrolled));
      const group = groups.get(id);
      if (!group) return notFound('The group was not found');
      const errors = nameErrors(request.name);
      if (!Array.isArray(request.listIds) || request.listIds.some((one) => !lists.has(one))) {
        errors.push({ path: 'listIds', message: 'A list was not found.' });
      }
      if (request.resolve !== undefined && !FACE_GROUP_RESOLVES.includes(request.resolve)) {
        errors.push({ path: 'resolve', message: 'Give addToExisting, newPerson or nothing.' });
      }
      if (request.resolve === 'addToExisting' && !request.identityId) {
        errors.push({
          path: 'identityId',
          message: 'Say whom to add to: the person this looks like.',
        });
      }
      if (errors.length > 0) return invalid(errors);
      // A group that looks like someone enrolled is asked about first, never named silently as them.
      const linked = group.linkedTo === undefined ? undefined : identities.get(group.linkedTo);
      if (linked && request.resolve === undefined) {
        return problem(409, 'This group looks like someone already enrolled', {
          type: PROBLEM_FACE_GROUP_LINKED,
          detail: `Add its faces to ${linked.name} or make a new person.`,
          linkedPerson: { id: linked.id, name: linked.name },
        });
      }
      if (request.resolve === 'addToExisting' && !linked) {
        return invalid([
          { path: 'resolve', message: 'This group is linked to no one you may add it to.' },
        ]);
      }
      // The group's best 5 faces become the person's samples, once.
      const faces = group.sightings
        .toSorted((a, b) => b.quality - a.quality)
        .slice(0, 5)
        .map((one) => ({
          id: newId('sample'),
          source: 'sighting' as const,
          sightingId: null,
          quality: one.quality,
          addedBy: env.userName(),
          addedAt: iso(0),
          cropUrl: '',
        }));
      const adding = request.resolve === 'addToExisting' && linked !== undefined;
      const identity: StoredIdentity = adding
        ? linked
        : { id: newId('person'), name: request.name.trim(), createdAt: iso(0), samples: [] };
      identity.samples.push(...faces);
      identities.set(identity.id, identity);
      for (const listId of request.listIds) {
        const list = lists.get(listId);
        if (list && !list.members.includes(identity.id)) list.members.push(identity.id);
      }
      groups.delete(id);
      named.set(key, { identityId: identity.id, created: !adding, enrolled: faces.length });
      return ok(adding ? 200 : 201, enrolledAs(identity, faces.length));
    },

    'POST faces/unknown-groups/{id}/samples': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const identity = identities.get(request.identityId);
      if (!identity) return invalid([{ path: 'identityId', message: 'The person was not found.' }]);
      const key = JSON.stringify([
        'group-to-person',
        id,
        request.identityId,
        request.resolve ?? null,
      ]);
      const held = named.get(key);
      if (held) return ok(200, enrolledAs(identity, held.enrolled));
      const group = groups.get(id);
      if (!group) return notFound('The group was not found');
      const linked = group.linkedTo === undefined ? undefined : identities.get(group.linkedTo);
      if (linked && linked.id !== identity.id && request.resolve === undefined) {
        return problem(409, 'This group looks like someone already enrolled', {
          type: PROBLEM_FACE_GROUP_LINKED,
          detail: `Add its faces to ${linked.name} or to the person chosen anyway.`,
          linkedPerson: { id: linked.id, name: linked.name },
        });
      }
      // The group's best 5 faces become the person's samples, once (as naming it would). The demo's
      // faces always agree, so none is left out.
      const best = group.sightings.toSorted((a, b) => b.quality - a.quality).slice(0, 5);
      for (const one of best) {
        identity.samples.push({
          id: newId('sample'),
          source: 'sighting',
          sightingId: null,
          quality: one.quality,
          addedBy: env.userName(),
          addedAt: iso(0),
          cropUrl: '',
        });
      }
      groups.delete(id);
      named.set(key, { identityId: identity.id, created: false, enrolled: best.length });
      return ok(200, enrolledAs(identity, best.length));
    },

    // A photo's pixels in, the face found out, held for its save. The demo finds one face in any photo.
    'POST faces/photos/check': () => {
      const refused = refuseWrite();
      if (refused) return refused;
      const token = newId('photo');
      photos.set(token, { quality: 0.8, saved: null });
      return ok(200, { token, crop: MOCK_PHOTO_CROP, sizePx: 160, quality: 0.8 });
    },

    'POST faces/photos/enrol': (request) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const photo = photos.get(request.token);
      if (!photo) return notFound('The photo was not found');
      const before = photo.saved === null ? undefined : identities.get(photo.saved.identityId);
      if (before && photo.saved) return ok(photo.saved.created ? 201 : 200, asIdentity(before));
      const creating = request.name !== undefined;
      if (creating) {
        const errors = nameErrors(request.name);
        if (errors.length > 0) return invalid(errors);
      }
      const identity: StoredIdentity | undefined =
        request.name !== undefined
          ? { id: newId('person'), name: request.name.trim(), createdAt: iso(0), samples: [] }
          : identities.get(request.identityId);
      if (!identity) return invalid([{ path: 'identityId', message: 'The person was not found.' }]);
      if (identity.samples.length >= FACE_SAMPLES_MAX) {
        const lowest = identity.samples.toSorted((a, b) => a.quality - b.quality)[0];
        if (lowest && lowest.quality >= photo.quality) {
          return invalid([
            {
              path: 'photo',
              message: `This person has ${String(FACE_SAMPLES_MAX)} samples, all at least as good as this face.`,
            },
          ]);
        }
        identity.samples = identity.samples.filter((one) => one !== lowest);
      }
      identity.samples.push({
        id: newId('sample'),
        source: 'upload',
        sightingId: null,
        quality: photo.quality,
        addedBy: env.userName(),
        addedAt: iso(0),
        cropUrl: '',
      });
      identities.set(identity.id, identity);
      photo.saved = { identityId: identity.id, created: creating };
      return ok(creating ? 201 : 200, asIdentity(identity));
    },

    'POST faces/sightings/{id}/lists': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const sighting = sightings.find((one) => one.id === id);
      if (!sighting || !env.mayPlayBack(sighting.camera)) return notFound('The face was not found');
      const adding = request.resolve === 'addToExisting';
      // The same request a moment ago: the same answer, as the server answers a double submit.
      const key = JSON.stringify([
        'sighting',
        id,
        adding ? '' : request.name,
        request.listIds.toSorted(),
        request.resolve ?? null,
      ]);
      const before = named.get(key);
      const made = before === undefined ? undefined : identities.get(before.identityId);
      if (made && before) return ok(before.created ? 201 : 200, asIdentity(made));
      const errors = adding ? [] : nameErrors(request.name);
      if (!Array.isArray(request.listIds) || request.listIds.some((one) => !lists.has(one))) {
        errors.push({ path: 'listIds', message: 'A list was not found.' });
      }
      if (request.resolve !== undefined && !FACE_GROUP_RESOLVES.includes(request.resolve)) {
        errors.push({ path: 'resolve', message: 'Give addToExisting, newPerson or nothing.' });
      }
      if (request.resolve === 'addToExisting' && !request.identityId) {
        errors.push({
          path: 'identityId',
          message: 'Say whom to add to: the person this looks like.',
        });
      }
      if (errors.length > 0) return invalid(errors);
      // A face that names someone, or is already one of their samples, is asked about first; a
      // suggestion is no link.
      const linked =
        (sighting.identityId === null ? undefined : identities.get(sighting.identityId)) ??
        [...identities.values()].find((one) =>
          one.samples.some((sample) => sample.sightingId === sighting.id),
        );
      if (linked && request.resolve === undefined) {
        return problem(409, 'This face looks like someone already enrolled', {
          type: PROBLEM_FACE_GROUP_LINKED,
          detail: `Add it to ${linked.name} or make a new person.`,
          linkedPerson: { id: linked.id, name: linked.name },
        });
      }
      if (adding && !linked) {
        return invalid([
          { path: 'resolve', message: 'This face is linked to no one you may add it to.' },
        ]);
      }
      // A new person needs a face fit to be a sample, checked before anyone is made.
      const refusedFace = adding ? null : unusable(sighting, 'id');
      if (refusedFace) return refusedFace;
      const identity: StoredIdentity =
        adding && linked
          ? linked
          : {
              id: newId('person'),
              name: (request.name ?? '').trim(),
              createdAt: iso(0),
              samples: [],
            };
      if (!identity.samples.some((sample) => sample.sightingId === sighting.id)) {
        addSample(identity, sighting);
      }
      identities.set(identity.id, identity);
      for (const listId of request.listIds) {
        const list = lists.get(listId);
        if (list && !list.members.includes(identity.id)) list.members.push(identity.id);
      }
      named.set(key, { identityId: identity.id, created: !adding });
      return ok(adding ? 200 : 201, asIdentity(identity));
    },

    'POST faces/sightings/{id}/not-person': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const sighting = sightings.find((one) => one.id === id) ?? groupSighting(id);
      if (!sighting || !env.mayPlayBack(sighting.camera)) return notFound('The face was not found');
      if (!identities.has(request.identityId)) return notFound('The person was not found');
      notPerson(sighting, request.identityId);
      return ok(200, { sighting: asSighting(sighting) });
    },

    'POST faces/sightings/{id}/move': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const sighting = sightings.find((one) => one.id === id);
      if (!sighting || !env.mayPlayBack(sighting.camera)) return notFound('The face was not found');
      const from = identities.get(request.from);
      const toNew = request.name !== undefined && request.resolve !== 'addToExisting';
      const to = toNew ? undefined : identities.get(request.identityId ?? '');
      if (!from || (!toNew && !to)) return notFound('The person was not found');
      if (toNew) {
        const errors = nameErrors(request.name);
        if (errors.length > 0) return invalid(errors);
      }
      const refusedFace = unusable(sighting, toNew ? 'id' : 'sightingId');
      if (refusedFace) return refusedFace;
      const asked =
        to &&
        (askSplit(sighting, to, request.confirmSplit) ??
          askNotPerson(sighting, to, request.confirmNotPerson));
      if (asked) return asked;
      const identity: StoredIdentity = to ?? {
        id: newId('person'),
        name: (request.name ?? '').trim(),
        createdAt: iso(0),
        samples: [],
      };
      identities.set(identity.id, identity);
      notPerson(sighting, from.id);
      // The face leaves the person it is moved off: their samples cut from it go too.
      from.samples = from.samples.filter((sample) => sample.sightingId !== sighting.id);
      if (!identity.samples.some((sample) => sample.sightingId === sighting.id)) {
        addSample(identity, sighting);
      }
      return ok(200, { sighting: asSighting(sighting) });
    },

    'POST faces/sightings/{id}/verdict': (request, id) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const sighting = sightings.find((one) => one.id === id);
      if (!sighting) return notFound('The sighting was not found');
      // A suggestion is reviewed too, at its own score.
      const score =
        sighting.identityId !== null ? sighting.confidence : sighting.suggestion?.confidence;
      if (score === undefined || score === null) {
        return invalid([
          { path: 'verdict', message: 'Only a face that names or suggests someone is reviewed.' },
        ]);
      }
      if (!FACE_VERDICTS.includes(request.verdict)) {
        return invalid([{ path: 'verdict', message: 'Right or wrong.' }]);
      }
      verdicts.set(id, { verdict: request.verdict, score });
      return noContent;
    },

    'GET faces/calibration': () =>
      env.level() === 'manage' ? ok(200, calibration()) : forbidden(),

    'POST faces/calibration/accept': (request) => {
      const refused = refuseWrite();
      if (refused) return refused;
      const proposed = calibration().proposed;
      if (proposed === null) {
        return problem(409, 'No threshold is proposed yet', {
          type: PROBLEM_CALIBRATION_NOT_PROPOSED,
          detail: `Review at least ${String(FACE_CALIBRATION_REVIEWED_MIN)} matches, ${String(FACE_CALIBRATION_WRONG_MIN)} of them wrong. A raise needs wrong matches above today's threshold; a lowering needs enough confirmed matches above the lower one.`,
        });
      }
      if (Math.abs(request.threshold - proposed) > 1e-9) {
        return problem(409, 'The proposed threshold changed', {
          type: PROBLEM_CALIBRATION_CHANGED,
          detail: `Bullseye now proposes ${String(Math.round(proposed * 100))}%, not ${String(Math.round(request.threshold * 100))}%. Nothing was changed; read the calibration again.`,
        });
      }
      if (env.setThreshold) env.setThreshold(proposed);
      else accepted = proposed;
      calibrated = true;
      calibratedThreshold = proposed;
      calibratedAt = iso(0);
      return ok(200, calibration());
    },
  };

  return {
    handlers,
    searchEvents: () =>
      sightings.map((sighting) => ({
        event: {
          id: `event-${sighting.id}`,
          source: FACE_EVENT_SOURCE,
          kind: FACE_EVENT_KIND,
          cameraId: sighting.camera,
          severity: 'info' as const,
          start: sighting.at,
          end: new Date(Date.parse(sighting.at) + 5_000).toISOString(),
          message: 'Face recognition: face',
        },
        details: {
          rule: null,
          objectClass: null,
          confidence: sighting.confidence,
          timeSource: null,
          objectId: sighting.objectId,
        },
      })),
    searchPasses: (objectId, people, unknownFaces) => {
      const sighting = sightings.find((one) => one.objectId === objectId);
      if (sighting === undefined || !env.mayPlayBack(sighting.camera)) return false;
      const named =
        sighting.identityId !== null &&
        identities.has(sighting.identityId) &&
        wordOf(sighting.confidence, sighting.camera) !== null;
      return (
        (named && people.includes(sighting.identityId ?? '')) ||
        (unknownFaces && sighting.identityId === null)
      );
    },
    deleteAll() {
      sightings.length = 0;
      identities.clear();
      groups.clear();
      named.clear();
      verdicts.clear();
      calibrated = false;
      accepted = null;
      for (const list of lists.values()) list.members = [];
    },
  };
}
