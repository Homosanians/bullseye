/*
 * The mock's Smart search routes (1g Task 2): the ranked answer, an object's attributes, a scene
 * and the vocabulary. Kept in the module's folder (the open/closed rule) and served
 * through the Phase 1f mock, which owns `GET modules` and so knows where Smart search is on.
 *
 * The seed is made up: a person in a red jacket walks past Gate and then Yard, a white car parks
 * on the Dune (one scene of two and a half hours, the way D8 extends a still scene), and a busy
 * moment at the Gate. Its "worker" is the one the box asks to read a sentence: when a test makes
 * it away, a sentence it never read before comes back with `textNotRead`, and one it read before
 * is still answered from the kept vectors (D11).
 *
 * The scores are not a model's: a sentence scores by the words it shares with an item's made-up
 * description, inside the bands a CLIP-class model gives (D13).
 */
import type { Answer } from '../../api/mockPhase1f';
import {
  PROBLEM_NOT_FOUND,
  PROBLEM_VALIDATION,
  SMART_SEARCH_LIMIT_MAX,
  SMART_SEARCH_TEXT_MAX,
  type ApiRoutes,
  type FilterCondition,
  type FieldError,
  type PHASE_1G_ROUTES,
  type ProblemDetails,
  type SmartSearchAttribute,
  type SmartSearchItem,
  type SmartSearchNotSearched,
  type SmartSearchReason,
  type SmartSearchSceneTrigger,
  type SmartSearchTextNotRead,
  type SmartSearchVocabularyEntry,
  type SmartSearchWord,
} from '../../api/types';

export type SmartSearchHandlers = {
  [Key in (typeof PHASE_1G_ROUTES)[number]]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

export interface SmartSearchMockEnv {
  /** The mock's clock, in Unix milliseconds. */
  now: number;
  cameraIds(): string[];
  /** Whether the signed-in user may see the camera's recordings (everything here is read with them). */
  mayPlayBack(cameraId: string): boolean;
  /** Whether Smart search runs on the camera: the module on and available, and its switch on there. */
  isOnFor(cameraId: string): boolean;
  /** Whether the worker that reads a sentence is away. */
  workerAway(): boolean;
}

export interface SmartSearchMock {
  handlers: SmartSearchHandlers;
  /** `DELETE modules/smart_search/data`: everything the module made goes. */
  deleteAll(): void;
  /** Its refusals of a saved filter's `attribute` or `describes` condition, as `FilterConditions.Check`'s. */
  conditionErrors(condition: FilterCondition): FieldError[];
}

/** The longest sentence the mock's encoder reads; a longer one is refused. */
const TEXT_MAX = 200;
const DEFAULT_LIMIT = 50;
/** The most objects the other conditions admit to one search; older ones are named \	oo_many\. */
const ADMITTED_MAX = 10_000;
/** The made-up model's score bands (D13): a sentence's cosine at `good` or above matches. */
const BANDS = { good: 0.24, strong: 0.3 };
/** An attribute's word from its probability (D13); `good` from the placeholder minimum confidence. */
const STRONG_CONFIDENCE = 0.8;
const MIN_CONFIDENCE = 0.5;
const MODEL = { image: 'image_embed-demo', version: '1' };

const ok = <Body>(body: Body): Answer<Body> => ({ kind: 'ok', status: 200, body });
const problem = (status: number, title: string, extra: Partial<ProblemDetails> = {}) =>
  ({
    kind: 'problem',
    problem: { type: 'about:blank', title, status, ...extra },
  }) satisfies Answer<never>;
const invalid = (errors: FieldError[]) =>
  problem(422, 'Some fields are not valid', { type: PROBLEM_VALIDATION, errors });
const notFound = (what: string) => problem(404, what, { type: PROBLEM_NOT_FOUND });

interface StoredObject {
  id: string;
  eventId: string;
  label: 'person' | 'vehicle';
  camera: string;
  fromMs: number;
  toMs: number;
  attributes: { attribute: string; value: string; confidence: number }[];
  /** The made-up words a sentence is scored against. */
  words: string[];
}

interface StoredScene {
  id: string;
  camera: string;
  fromMs: number;
  toMs: number;
  trigger: SmartSearchSceneTrigger;
  words: string[];
}

/** The D5 vocabulary as the mock ships it, with English words. */
const COLOURS = [
  'black',
  'white',
  'grey',
  'red',
  'orange',
  'yellow',
  'green',
  'blue',
  'purple',
  'pink',
  'brown',
  'beige',
];
const wordOf = (value: string) => value.replace(/_/g, ' ');
const entry = (
  attribute: string,
  word: string,
  labels: string[],
  values: string[],
): SmartSearchVocabularyEntry => ({
  attribute,
  word,
  labels,
  values: values.map((value) => ({ value, word: wordOf(value) })),
});
const VOCABULARY: SmartSearchVocabularyEntry[] = [
  entry('upper_color', 'Top colour', ['person'], COLOURS),
  entry('lower_color', 'Bottom colour', ['person'], COLOURS),
  entry('upper_type', 'Top', ['person'], ['short_sleeve', 'long_sleeve', 'jacket_coat', 'dress']),
  entry('lower_type', 'Bottom', ['person'], ['trousers', 'shorts', 'skirt']),
  entry('bag', 'Bag', ['person'], ['backpack', 'handbag', 'shoulder_bag', 'none']),
  entry('hat', 'Hat', ['person'], ['yes', 'no']),
  entry('color', 'Colour', ['vehicle'], COLOURS),
  entry(
    'type',
    'Type',
    ['vehicle'],
    ['car', 'suv', 'van', 'pickup', 'truck', 'bus', 'motorcycle', 'bicycle'],
  ),
  entry(
    'direction',
    'Direction',
    ['person', 'vehicle'],
    ['towards', 'away', 'left', 'right', 'still'],
  ),
];

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;

export function createSmartSearchMock(env: SmartSearchMockEnv): SmartSearchMock {
  const iso = (ms: number) => new Date(ms).toISOString();
  const seedObjects = (): StoredObject[] => [
    {
      id: 'ss-object-1',
      eventId: 'ss-event-1',
      label: 'person',
      camera: 'gate',
      fromMs: env.now - 2 * HOUR,
      toMs: env.now - 2 * HOUR + 40_000,
      attributes: [
        { attribute: 'upper_color', value: 'red', confidence: 0.91 },
        { attribute: 'upper_type', value: 'jacket_coat', confidence: 0.86 },
        { attribute: 'lower_color', value: 'black', confidence: 0.64 },
        { attribute: 'direction', value: 'left', confidence: 1 },
      ],
      words: ['person', 'man', 'woman', 'red', 'jacket', 'coat', 'black', 'walking', 'gate'],
    },
    {
      id: 'ss-object-2',
      eventId: 'ss-event-2',
      label: 'person',
      camera: 'yard',
      fromMs: env.now - 2 * HOUR + 90_000,
      toMs: env.now - 2 * HOUR + 150_000,
      attributes: [
        { attribute: 'upper_color', value: 'red', confidence: 0.84 },
        { attribute: 'upper_type', value: 'jacket_coat', confidence: 0.78 },
        { attribute: 'direction', value: 'away', confidence: 1 },
      ],
      words: ['person', 'man', 'woman', 'red', 'jacket', 'coat', 'walking', 'yard'],
    },
    {
      id: 'ss-object-3',
      eventId: 'ss-event-3',
      label: 'vehicle',
      camera: 'dune',
      fromMs: env.now - 5 * HOUR,
      toMs: env.now - 5 * HOUR + 30_000,
      attributes: [
        { attribute: 'color', value: 'white', confidence: 0.88 },
        { attribute: 'type', value: 'car', confidence: 0.92 },
        { attribute: 'direction', value: 'towards', confidence: 1 },
      ],
      words: ['car', 'vehicle', 'white', 'arriving', 'dune'],
    },
  ];
  const seedScenes = (): StoredScene[] => [
    {
      id: 'ss-scene-1',
      camera: 'dune',
      fromMs: env.now - 5 * HOUR + MINUTE,
      toMs: env.now - 2.5 * HOUR,
      trigger: 'interval',
      words: ['car', 'white', 'parked', 'dune', 'empty'],
    },
    {
      id: 'ss-scene-2',
      camera: 'gate',
      fromMs: env.now - HOUR,
      toMs: env.now - HOUR,
      trigger: 'change',
      words: ['gate', 'open', 'delivery', 'van', 'boxes'],
    },
  ];
  let objects = seedObjects();
  let scenes = seedScenes();
  /** The sentences the worker has read: answered from these while it is away (D11). */
  const kept = new Set<string>();

  const sentenceKey = (text: string) => text.trim().toLowerCase().replace(/\s+/g, ' ');
  const tokens = (text: string) =>
    sentenceKey(text)
      .split(/[^a-z0-9]+/)
      .filter(Boolean);
  const wordFor = (score: number, strong: number): SmartSearchWord =>
    score >= strong ? 'strong' : 'good';
  const attributeWord = (confidence: number): SmartSearchWord | null =>
    confidence >= STRONG_CONFIDENCE ? 'strong' : confidence >= MIN_CONFIDENCE ? 'good' : null;
  /** A made-up cosine: the words a sentence shares with the description. */
  const cosine = (asked: string[], words: string[]) => {
    const shared = asked.filter((word) => words.includes(word)).length;
    return shared === 0 ? 0.18 : Math.min(0.36, 0.2 + 0.05 * shared);
  };

  const search: SmartSearchHandlers['POST smart-search/search'] = (request) => {
    const errors: FieldError[] = [];
    const text = typeof request.text === 'string' ? request.text.trim() : '';
    const limit = request.limit ?? DEFAULT_LIMIT;
    if (!Number.isInteger(limit) || limit < 1 || limit > SMART_SEARCH_LIMIT_MAX) {
      errors.push({
        path: 'limit',
        message: `Ask for 1 to ${String(SMART_SEARCH_LIMIT_MAX)} results.`,
      });
    }
    const words =
      text !== '' ||
      (request.filter ?? '') !== '' ||
      (request.cameras?.length ?? 0) > 0 ||
      (request.types?.length ?? 0) > 0;
    if (!words) errors.push({ path: 'text', message: 'Describe what to find, or pick a filter.' });
    const fromMs = request.from === undefined ? -Infinity : Date.parse(request.from);
    const toMs = request.to === undefined ? Infinity : Date.parse(request.to);
    if (Number.isNaN(fromMs)) errors.push({ path: 'from', message: 'Not a time.' });
    if (Number.isNaN(toMs)) errors.push({ path: 'to', message: 'Not a time.' });
    if (errors.length > 0) return invalid(errors);

    const asked = (request.cameras ?? []).length > 0 ? new Set(request.cameras) : null;
    const scope = env
      .cameraIds()
      .filter((camera) => env.mayPlayBack(camera) && (asked === null || asked.has(camera)));
    const on = scope.filter((camera) => env.isOnFor(camera));
    const span = {
      from: iso(Number.isFinite(fromMs) ? fromMs : env.now - 30 * 24 * HOUR),
      to: iso(Number.isFinite(toMs) ? toMs : env.now),
    };
    const notSearched: SmartSearchNotSearched[] = scope
      .filter((camera) => !on.includes(camera))
      .map((camera) => ({ cameraId: camera, ...span, why: 'module_off' }));

    let textNotRead: SmartSearchTextNotRead | null = null;
    if (text !== '') {
      if (text.length > TEXT_MAX) textNotRead = 'refused';
      else if (!kept.has(sentenceKey(text)) && env.workerAway()) textNotRead = 'worker_away';
      else kept.add(sentenceKey(text));
    }
    const read = text !== '' && textNotRead === null;
    const inSpan = (start: number) => start >= fromMs && start <= toMs;
    const types = request.types ?? [];
    const typeOk = (label: string) =>
      types.length === 0 || types.some((type) => type.endsWith(`.${label}`) || type === label);
    const askedWords = read ? tokens(text) : [];

    const objectItems: SmartSearchItem[] = objects
      .filter((one) => on.includes(one.camera) && inSpan(one.fromMs) && typeOk(one.label))
      .map((one): SmartSearchItem => {
        const reasons: SmartSearchReason[] = [];
        let score = 0;
        if (read) {
          score = cosine(askedWords, one.words);
          reasons.push({
            kind: 'describes',
            label: text,
            score,
            word: wordFor(score, BANDS.strong),
          });
          for (const attribute of one.attributes) {
            const word = attributeWord(attribute.confidence);
            if (word !== null && askedWords.includes(attribute.value)) {
              reasons.push({
                kind: 'attribute',
                label: `${attribute.attribute}:${attribute.value}`,
                score: attribute.confidence,
                word,
              });
            }
          }
        }
        return {
          kind: 'event',
          id: one.eventId,
          cameraId: one.camera,
          from: iso(one.fromMs),
          to: iso(one.toMs),
          score,
          reasons,
        };
      })
      .filter((item) => !read || (item.score ?? 0) >= BANDS.good);
    // Past the cap only the newest are ranked; each camera's older hours are named, not dropped.
    if (objectItems.length > ADMITTED_MAX) {
      const kept = [...objectItems]
        .sort((a, b) => b.from.localeCompare(a.from))
        .slice(0, ADMITTED_MAX);
      const before = kept[kept.length - 1]?.from ?? span.to;
      for (const camera of new Set(objectItems.map((item) => item.cameraId))) {
        notSearched.push({ cameraId: camera, from: span.from, to: before, why: 'too_many' });
      }
    }
    // Scenes join only for a sentence: they have no attributes (D15).
    const sceneItems: SmartSearchItem[] = read
      ? scenes
          .filter((one) => on.includes(one.camera) && inSpan(one.fromMs))
          .map((one) => {
            const score = cosine(askedWords, one.words);
            return {
              kind: 'scene' as const,
              id: one.id,
              cameraId: one.camera,
              from: iso(one.fromMs),
              to: iso(one.toMs),
              score,
              reasons: [
                {
                  kind: 'describes' as const,
                  label: text,
                  score,
                  word: wordFor(score, BANDS.strong),
                },
              ],
            };
          })
          .filter((item) => item.score >= BANDS.good)
      : [];
    // A sentence nobody read leaves only the other words; with none of them there is nothing to rank.
    const others = (request.filter ?? '') !== '' || asked !== null || types.length > 0;
    const items =
      text !== '' && !read && !others
        ? []
        : [...objectItems, ...sceneItems]
            .sort((a, b) => (b.score ?? 0) - (a.score ?? 0) || b.from.localeCompare(a.from))
            .slice(0, limit);
    return ok({ items, notSearched, textNotRead });
  };

  const handlers: SmartSearchHandlers = {
    'POST smart-search/search': search,

    'GET smart-search/objects/{id}': (_request, id) => {
      const one = objects.find((object) => object.id === id);
      if (!one || !env.mayPlayBack(one.camera)) return notFound('The object was not found');
      const attributes: SmartSearchAttribute[] = one.attributes.map((attribute) => ({
        ...attribute,
        word: attributeWord(attribute.confidence),
        model: attribute.attribute === 'direction' ? 'box_path' : MODEL.image,
        modelVersion: attribute.attribute === 'direction' ? '1' : MODEL.version,
      }));
      return ok({ attributes, vector: { model: MODEL.image, modelVersion: MODEL.version } });
    },

    'GET smart-search/scenes/{id}': (_request, id) => {
      const one = scenes.find((scene) => scene.id === id);
      if (!one || !env.mayPlayBack(one.camera)) return notFound('The scene was not found');
      return ok({
        cameraId: one.camera,
        from: iso(one.fromMs),
        to: iso(one.toMs),
        trigger: one.trigger,
        stillUrl: '',
      });
    },

    'GET smart-search/vocabulary': () => ok({ version: 1, items: VOCABULARY }),
  };

  return {
    handlers,
    conditionErrors: (condition) => {
      if (condition.kind === 'attribute') {
        const entry = VOCABULARY.find((one) => one.attribute === condition.attribute);
        if (entry === undefined)
          return [{ path: 'attribute', message: 'Give an attribute the box can tell apart.' }];
        if (condition.values.length === 0)
          return [{ path: 'values', message: 'Give 1 to 64 values.' }];
        if (condition.values.some((value) => !entry.values.some((one) => one.value === value)))
          return [{ path: 'values', message: 'Pick only values the box can tell apart for this.' }];
        return [];
      }
      if (condition.kind !== 'describes') return [];
      const text = condition.text;
      if (text.trim() === '' || text.length > SMART_SEARCH_TEXT_MAX)
        return [
          {
            path: 'text',
            message: `Describe what to find in 1 to ${String(SMART_SEARCH_TEXT_MAX)} characters.`,
          },
        ];
      // A saved sentence is read once (D11); with the worker away and no vector kept, it is refused.
      if (!kept.has(sentenceKey(text)) && env.workerAway())
        return [
          {
            path: 'text',
            message:
              'This sentence has not been read: the AI worker is away. Try again once it is back.',
          },
        ];
      kept.add(sentenceKey(text));
      return [];
    },
    deleteAll: () => {
      objects = [];
      scenes = [];
      kept.clear();
    },
  };
}
