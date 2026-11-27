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
  type SmartSearchChip,
  type SmartSearchItem,
  type SmartSearchNotSearched,
  type SmartSearchReason,
  type SmartSearchReasonWord,
  type SmartSearchRequest,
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
  /** A camera's name, the words a sentence names it by (D16). */
  cameraName(cameraId: string): string;
  /** Whether the signed-in user may see the camera's recordings (everything here is read with them). */
  mayPlayBack(cameraId: string): boolean;
  /** Whether Smart search runs on the camera: the module on and available, and its switch on there. */
  isOnFor(cameraId: string): boolean;
  /** Whether the worker that reads a sentence is away. */
  workerAway(): boolean;
  /** Whether no text model reads a sentence (a fresh install): answered `model_missing`. Absent: one does. */
  modelMissing?(): boolean;
}

/** The family the model library lists the text models under, as the box names it beside `model_missing`. */
const TEXT_FAMILY = 'embed-text';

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
/** The most phrases a search keeps in its sentence, as the box takes. */
const KEEP_MAX = 16;
/** The most objects the other conditions admit to one search; older ones are named \	oo_many\. */
const ADMITTED_MAX = 10_000;
/** The made-up model's score bands (D13): a sentence's cosine at `good` or above matches. */
const BANDS = { good: 0.24, strong: 0.3 };
/** An attribute's word from its probability (D13); `good` from the placeholder minimum confidence. */
const STRONG_CONFIDENCE = 0.8;
const MIN_CONFIDENCE = 0.5;
const MODEL = { image: 'image_embed-demo', version: '1' };
/** The made-up model's image bands: least, how far under the best, and the words' scores. */
const IMAGE_BANDS = { least: 0.875, margin: 0.05, good: 0.9, strong: 0.94 };
/** The longest object id the box takes. */
const OBJECT_ID_MAX = 64;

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
  /** The made-up words a sentence is scored against, and an example compared by. */
  words: string[];
  /** It has no image vector: nothing can be compared with it. */
  noVectors?: boolean;
  /** Found only by an example, so the sentences' seed stays as it was. */
  exampleOnly?: boolean;
}

interface StoredScene {
  id: string;
  camera: string;
  fromMs: number;
  toMs: number;
  trigger: SmartSearchSceneTrigger;
  words: string[];
}

/** The vocabulary as the box ships it (`attributes.json`, D5 trimmed by Task 1), with English words. */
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
  entry('color', 'Colour', ['vehicle'], COLOURS),
  entry(
    'direction',
    'Direction',
    ['person', 'vehicle'],
    ['towards', 'away', 'left', 'right', 'still'],
  ),
];

/** The probability from which an attribute reads strong (`StrengthWords.AttributeStrong`, D13). */
const ATTRIBUTE_STRONG = 0.8;

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;
/** The day words the mock lifts out of a sentence (D16), English and Russian: how many days back. */
const DAY_WORDS: Readonly<Record<string, number>> = {
  today: 0,
  yesterday: 1,
  сегодня: 0,
  вчера: 1,
};
const escape = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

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
        { attribute: 'direction', value: 'towards', confidence: 1 },
      ],
      words: ['car', 'vehicle', 'white', 'arriving', 'dune'],
    },
    {
      id: 'ss-object-4',
      eventId: 'ss-event-4',
      label: 'person',
      camera: 'gate',
      fromMs: env.now - 3 * HOUR,
      toMs: env.now - 3 * HOUR + 20_000,
      attributes: [],
      words: [],
      noVectors: true,
      exampleOnly: true,
    },
    {
      id: 'ss-object-5',
      eventId: 'ss-event-5',
      label: 'person',
      camera: 'gate',
      fromMs: env.now - 26 * HOUR,
      toMs: env.now - 26 * HOUR + 30_000,
      attributes: [],
      words: ['person', 'man', 'woman', 'red', 'jacket', 'coat', 'black', 'gate'],
      exampleOnly: true,
    },
    {
      id: 'ss-object-6',
      eventId: 'ss-event-6',
      label: 'person',
      camera: 'yard',
      fromMs: env.now - 30 * HOUR,
      toMs: env.now - 30 * HOUR + 25_000,
      attributes: [],
      words: ['person', 'man', 'red', 'coat', 'yard', 'bag'],
      exampleOnly: true,
    },
    {
      id: 'ss-object-7',
      eventId: 'ss-event-7',
      label: 'vehicle',
      camera: 'dune',
      fromMs: env.now - 8 * HOUR,
      toMs: env.now - 8 * HOUR + 20_000,
      attributes: [],
      words: ['person', 'man', 'woman', 'red', 'jacket', 'coat', 'walking'],
      exampleOnly: true,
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

  /**
   * The sentence's camera names and day words as chips, in its order, less the phrases kept (D16);
   * the rest is what is read. The mock's days are UTC days.
   */
  const split = (text: string, cameras: string[], keep: readonly string[]) => {
    const kept = new Set(keep.map((phrase) => phrase.toLowerCase()));
    const found: { at: number; length: number; chip: SmartSearchChip }[] = [];
    const look = (phrase: string, chip: (written: string) => SmartSearchChip) => {
      if (kept.has(phrase.toLowerCase())) return;
      const match = new RegExp(
        `(^|[^\\p{L}\\p{N}])(${escape(phrase)})(?=$|[^\\p{L}\\p{N}])`,
        'iu',
      ).exec(text);
      if (match?.[2] === undefined) return;
      const at = match.index + (match[1]?.length ?? 0);
      if (found.some((one) => at < one.at + one.length && one.at < at + phrase.length)) return;
      found.push({ at, length: phrase.length, chip: chip(match[2]) });
    };
    for (const camera of cameras) {
      look(env.cameraName(camera), (phrase) => ({
        kind: 'camera',
        phrase,
        id: camera,
        from: null,
        to: null,
      }));
    }
    const today = Math.floor(env.now / DAY) * DAY;
    for (const [word, back] of Object.entries(DAY_WORDS)) {
      look(word, (phrase) => ({
        kind: 'day',
        phrase,
        id: null,
        from: iso(today - back * DAY),
        to: iso(today - back * DAY + DAY),
      }));
    }
    found.sort((a, b) => a.at - b.at);
    let rest = text;
    for (const one of [...found].reverse()) {
      rest = rest.slice(0, one.at) + rest.slice(one.at + one.length);
    }
    return { rest: rest.replace(/\s+/g, ' ').trim(), chips: found.map((one) => one.chip) };
  };

  /** A made-up cosine of two objects' pictures: how many of their words they share. */
  const likeness = (a: StoredObject, b: StoredObject) => {
    const shared = a.words.filter((word) => b.words.includes(word)).length;
    const all = new Set([...a.words, ...b.words]).size;
    return all === 0 ? 0 : Math.round((0.78 + 0.22 * (shared / all)) * 1000) / 1000;
  };
  const imageWord = (score: number): SmartSearchReasonWord =>
    score >= IMAGE_BANDS.strong ? 'strong' : score >= IMAGE_BANDS.good ? 'good' : 'possible';

  /** `similarTo`: the others most like the object, under the same scope as a sentence. */
  const searchSimilar = (request: SmartSearchRequest, similarTo: string) => {
    const source = objects.find((one) => one.id === similarTo);
    if (!source || !env.mayPlayBack(source.camera)) return notFound('The object was not found');
    const similar = {
      objectId: source.id,
      eventId: source.eventId,
      cameraId: source.camera,
      from: iso(source.fromMs),
      to: iso(source.toMs),
      label: source.label,
      type: `server_analytics.${source.label}`,
      notComparable: source.noVectors === true ? ('no_vectors' as const) : null,
    };
    const asked = new Set(request.cameras ?? []);
    const scope = env
      .cameraIds()
      .filter((camera) => env.mayPlayBack(camera) && (asked.size === 0 || asked.has(camera)));
    const on = scope.filter((camera) => env.isOnFor(camera));
    const fromMs = request.from === undefined ? -Infinity : Date.parse(request.from);
    const toMs = request.to === undefined ? Infinity : Date.parse(request.to);
    const types = request.types ?? [];
    const notSearched: SmartSearchNotSearched[] = scope
      .filter((camera) => !on.includes(camera))
      .map((camera) => ({
        cameraId: camera,
        from: iso(Number.isFinite(fromMs) ? fromMs : env.now - 30 * 24 * HOUR),
        to: iso(Number.isFinite(toMs) ? toMs : env.now),
        why: 'module_off' as const,
      }));
    if (source.noVectors === true) {
      return ok({ items: [], notSearched, textNotRead: null, chips: [], similar });
    }
    // Other labels neither answer nor set the best, unless asked for; the floor is read before the
    // type filter, so a filter only narrows.
    const scored = objects
      .filter(
        (one) =>
          one.id !== source.id &&
          one.noVectors !== true &&
          (request.anyLabel === true || one.label === source.label) &&
          on.includes(one.camera) &&
          one.fromMs >= fromMs &&
          one.fromMs <= toMs,
      )
      .map((one) => ({ one, score: likeness(source, one) }))
      .sort((a, b) => b.score - a.score);
    const floor = Math.max(IMAGE_BANDS.least, (scored[0]?.score ?? 0) - IMAGE_BANDS.margin);
    const items: SmartSearchItem[] = scored
      .filter(
        ({ one, score }) =>
          score >= floor &&
          (types.length === 0 || types.some((type) => type.endsWith(`.${one.label}`))),
      )
      .slice(0, request.limit ?? DEFAULT_LIMIT)
      .map(({ one, score }) => ({
        kind: 'event',
        id: one.eventId,
        cameraId: one.camera,
        from: iso(one.fromMs),
        to: iso(one.toMs),
        score,
        reasons: [{ kind: 'similar', label: source.id, score, word: imageWord(score) }],
        label: one.label,
        type: `server_analytics.${one.label}`,
        objectId: one.id,
      }));
    return ok({ items, notSearched, textNotRead: null, chips: [], similar });
  };

  const search: SmartSearchHandlers['POST smart-search/search'] = (request) => {
    if (request.similarTo !== undefined) {
      if (request.similarTo === '' || request.similarTo.length > OBJECT_ID_MAX) {
        return invalid([{ path: 'similarTo', message: 'Give the id of an object.' }]);
      }
      if ((request.text ?? '') !== '' || (request.keep ?? []).length > 0) {
        return invalid([{ path: 'similarTo', message: 'Ask for a description or an example.' }]);
      }
      return searchSimilar(request, request.similarTo);
    }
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
    const keep = request.keep ?? [];
    if (keep.length > KEEP_MAX || keep.some((phrase) => phrase.length > TEXT_MAX)) {
      errors.push({
        path: 'keep',
        message: `Give at most ${String(KEEP_MAX)} phrases, each of at most ${String(TEXT_MAX)} characters.`,
      });
    }
    if (text.length > TEXT_MAX) {
      errors.push({ path: 'text', message: `At most ${String(TEXT_MAX)} characters.` });
    }
    let fromMs = request.from === undefined ? -Infinity : Date.parse(request.from);
    let toMs = request.to === undefined ? Infinity : Date.parse(request.to);
    if (Number.isNaN(fromMs)) errors.push({ path: 'from', message: 'Not a time.' });
    if (Number.isNaN(toMs)) errors.push({ path: 'to', message: 'Not a time.' });
    if (errors.length > 0) return invalid(errors);

    const visible = env.cameraIds().filter((camera) => env.mayPlayBack(camera));
    const { rest, chips } = split(text, visible, request.keep ?? []);
    const chipCameras = chips.flatMap((chip) =>
      chip.kind === 'camera' && chip.id !== null ? [chip.id] : [],
    );
    const days = chips.filter((chip) => chip.kind === 'day');
    if (days.length > 0) {
      fromMs = Math.max(fromMs, Math.min(...days.map((day) => Date.parse(day.from ?? ''))));
      toMs = Math.min(toMs, Math.max(...days.map((day) => Date.parse(day.to ?? ''))));
    }
    const asked = (request.cameras ?? []).length > 0 ? new Set(request.cameras) : null;
    const scope = visible.filter(
      (camera) =>
        (asked === null || asked.has(camera)) &&
        (chipCameras.length === 0 || chipCameras.includes(camera)),
    );
    const on = scope.filter((camera) => env.isOnFor(camera));
    const span = {
      from: iso(Number.isFinite(fromMs) ? fromMs : env.now - 30 * 24 * HOUR),
      to: iso(Number.isFinite(toMs) ? toMs : env.now),
    };
    const notSearched: SmartSearchNotSearched[] = scope
      .filter((camera) => !on.includes(camera))
      .map((camera) => ({ cameraId: camera, ...span, why: 'module_off' }));

    let textNotRead: SmartSearchTextNotRead | null = null;
    if (rest !== '') {
      // An unreachable worker is away; one that answers without a text model names the model.
      if (!kept.has(sentenceKey(rest)) && env.workerAway()) textNotRead = 'worker_away';
      else if (!kept.has(sentenceKey(rest)) && env.modelMissing?.() === true)
        textNotRead = 'model_missing';
      else kept.add(sentenceKey(rest));
    }
    const read = rest !== '' && textNotRead === null;
    const inSpan = (start: number) => start >= fromMs && start <= toMs;
    const types = request.types ?? [];
    const typeOk = (label: string) =>
      types.length === 0 || types.some((type) => type.endsWith(`.${label}`) || type === label);
    const askedWords = read ? tokens(rest) : [];

    const objectItems: SmartSearchItem[] = objects
      .filter(
        (one) =>
          one.exampleOnly !== true &&
          on.includes(one.camera) &&
          inSpan(one.fromMs) &&
          typeOk(one.label),
      )
      .map((one): SmartSearchItem => {
        const reasons: SmartSearchReason[] = [];
        let score: number | undefined;
        if (read) {
          score = cosine(askedWords, one.words);
          reasons.push({
            kind: 'describes',
            label: rest,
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
        // An unranked item (no sentence read) carries no score, not a 0.
        return {
          kind: 'event',
          id: one.eventId,
          cameraId: one.camera,
          from: iso(one.fromMs),
          to: iso(one.toMs),
          ...(score === undefined ? {} : { score }),
          reasons,
          label: one.label,
          type: `server_analytics.${one.label}`,
          objectId: one.id,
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
                  label: rest,
                  score,
                  word: wordFor(score, BANDS.strong),
                },
              ],
              label: null,
              type: null,
            };
          })
          .filter((item) => item.score >= BANDS.good)
      : [];
    // A sentence nobody read leaves only the other words; with none of them there is nothing to rank.
    const others =
      (request.filter ?? '') !== '' || asked !== null || types.length > 0 || chips.length > 0;
    const items =
      rest !== '' && !read && !others
        ? []
        : [...objectItems, ...sceneItems]
            .sort((a, b) => (b.score ?? 0) - (a.score ?? 0) || b.from.localeCompare(a.from))
            .slice(0, limit);
    return ok({
      items,
      notSearched,
      textNotRead,
      chips,
      missingFamily: textNotRead === 'model_missing' ? TEXT_FAMILY : null,
    });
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
      const comparable = one.noVectors !== true;
      return ok({
        attributes,
        vector: comparable ? { model: MODEL.image, modelVersion: MODEL.version } : null,
        canFindSimilar: comparable,
      });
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

    'GET smart-search/vocabulary': () =>
      ok({ version: 1, items: VOCABULARY, attributeStrong: ATTRIBUTE_STRONG }),
  };

  return {
    handlers,
    conditionErrors: (condition) => {
      if (condition.kind === 'attribute') {
        const entry = VOCABULARY.find((one) => one.attribute === condition.attribute);
        if (entry === undefined)
          return [{ path: 'attribute', message: 'Give an attribute Bullseye can tell apart.' }];
        if (condition.values.length === 0)
          return [{ path: 'values', message: 'Give 1 to 64 values.' }];
        if (condition.values.some((value) => !entry.values.some((one) => one.value === value)))
          return [
            { path: 'values', message: 'Pick only values Bullseye can tell apart for this.' },
          ];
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
      if (!kept.has(sentenceKey(text)) && env.modelMissing?.() === true)
        return [
          {
            path: 'text',
            message:
              'This sentence has not been read: its text model is not installed. Install it in the model library, then save again.',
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
