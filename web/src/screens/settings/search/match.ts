/*
 * Forgiving word matching for the settings search: plain code, no dependency, no server.
 *
 * A query and a text are split into words, lower-cased and stripped of accents; small words that
 * say nothing ("the", "is", "too", "when") are dropped; each word is cut to a simple stem
 * ("locked" → "lock"). A query word then matches a text word exactly, as the start of it (the
 * last word only, while it is being typed), or within a small number of typing slips: one for
 * words of 4 letters or more, two for 8 or more, counted on the longer of the two words, so that
 * "low" still finds "slow".
 */

/** Words that carry no meaning in a search for a setting. */
const STOP_WORDS = new Set([
  'a',
  'an',
  'and',
  'are',
  'as',
  'at',
  'be',
  'by',
  'can',
  'do',
  'does',
  'for',
  'from',
  'how',
  'i',
  'if',
  'in',
  'is',
  'it',
  'its',
  'me',
  'my',
  'of',
  'on',
  'or',
  'so',
  'than',
  'that',
  'the',
  'then',
  'this',
  'to',
  'too',
  'want',
  'what',
  'when',
  'where',
  'which',
  'while',
  'with',
]);

/** Lower case, accents removed: "Décor" → "decor". */
export function fold(text: string): string {
  return text.normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase();
}

/** The words of a text, folded, in order. Digits are words too ("24", "7"). */
export function words(text: string): string[] {
  return fold(text).match(/[a-z0-9]+/g) ?? [];
}

export const isStopWord = (word: string) => STOP_WORDS.has(word);

/** The words of a text that mean something: folded, without stop words. */
export function tokenize(text: string): string[] {
  return words(text).filter((word) => !isStopWord(word));
}

const VOWEL = /[aeiouy]/;

/** A doubled last consonant after a cut suffix goes too: "stopped" → "stopp" → "stop". */
function undouble(stem: string): string {
  const last = stem.at(-1) ?? '';
  return stem.length > 3 && last === stem.at(-2) && !VOWEL.test(last) && !'lsz'.includes(last)
    ? stem.slice(0, -1)
    : stem;
}

/**
 * A simple stem, enough for settings words: lock, locks, locked and locking are "lock"; days is
 * "day"; boxes is "box"; recordings is "record". Short words stay as they are.
 */
export function stem(word: string): string {
  if (word.length <= 3 || /^\d+$/.test(word)) return word;
  // The plural first, then a verb's ending: "recordings" → "recording" → "record".
  let base = word;
  if (base.endsWith('ies') && base.length > 4) base = `${base.slice(0, -3)}y`;
  else if (/(?:x|z|ch|sh|ss)es$/.test(base)) base = base.slice(0, -2);
  else if (base.endsWith('s') && !/(?:ss|us|is)$/.test(base)) base = base.slice(0, -1);
  if (base.endsWith('ing') && base.length > 5 && VOWEL.test(base.slice(0, -3))) {
    return undouble(base.slice(0, -3));
  }
  if (base.endsWith('ed') && base.length > 4 && VOWEL.test(base.slice(0, -2))) {
    return undouble(base.slice(0, -2));
  }
  return base;
}

/**
 * The number of single-letter edits (insert, delete, replace, swap two neighbours) between two
 * words, or `limit + 1` as soon as it is known to be more than `limit`.
 */
export function editDistance(a: string, b: string, limit = Infinity): number {
  if (a === b) return 0;
  if (Math.abs(a.length - b.length) > limit) return limit + 1;
  let before: number[] = [];
  let previous = Array.from({ length: b.length + 1 }, (_, index) => index);
  for (let i = 1; i <= a.length; i += 1) {
    const row = [i];
    let best = i;
    for (let j = 1; j <= b.length; j += 1) {
      const cost = a[i - 1] === b[j - 1] ? 0 : 1;
      let value = Math.min(
        (previous[j] ?? 0) + 1,
        (row[j - 1] ?? 0) + 1,
        (previous[j - 1] ?? 0) + cost,
      );
      if (i > 1 && j > 1 && a[i - 1] === b[j - 2] && a[i - 2] === b[j - 1]) {
        value = Math.min(value, (before[j - 2] ?? 0) + 1);
      }
      row.push(value);
      best = Math.min(best, value);
    }
    if (best > limit) return limit + 1;
    before = previous;
    previous = row;
  }
  return previous[b.length] ?? limit + 1;
}

/** How many slips two words may differ by: 1 from 4 letters, 2 from 8, on the longer one. */
export function allowedSlips(a: string, b: string): number {
  const longer = Math.max(a.length, b.length);
  return longer >= 8 ? 2 : longer >= 4 ? 1 : 0;
}

/** How well a query word matches a text word: 1 exact, less for a start or a slip, 0 not at all. */
export const QUALITY = { exact: 1, prefix: 0.8, oneSlip: 0.6, twoSlips: 0.4 } as const;

export interface QueryWord {
  /** As typed, folded. */
  word: string;
  stem: string;
  /** The last word of a query still being typed: it may be the start of a longer word. */
  prefix: boolean;
}

export interface Query {
  words: QueryWord[];
  /** The query had words, but only stop words. */
  onlyStopWords: boolean;
}

/** A query as typed: its meaningful words; the last may be unfinished unless a space follows it. */
export function parseQuery(text: string): Query {
  const all = words(text);
  const meaningful = all.filter((word) => !isStopWord(word));
  const typing = !/\s$/.test(text);
  return {
    words: meaningful.map((word, index) => ({
      word,
      stem: stem(word),
      prefix: typing && index === meaningful.length - 1 && all.at(-1) === word,
    })),
    onlyStopWords: all.length > 0 && meaningful.length === 0,
  };
}

/** How well one query word matches one text word (folded): see `QUALITY`. */
export function matchWord(query: QueryWord, word: string): number {
  const target = stem(word);
  if (query.stem === target || query.word === word) return QUALITY.exact;
  if (query.prefix && query.word.length >= 2 && word.startsWith(query.word)) return QUALITY.prefix;
  const limit = Math.max(allowedSlips(query.stem, target), allowedSlips(query.word, word));
  if (limit === 0) return 0;
  const slips = Math.min(
    editDistance(query.stem, target, limit),
    editDistance(query.word, word, limit),
  );
  if (slips === 1) return QUALITY.oneSlip;
  if (slips === 2 && limit >= 2) return QUALITY.twoSlips;
  return 0;
}

/** The best match of a query word among the words of a text. */
export function matchText(query: QueryWord, textWords: readonly string[]): number {
  let best = 0;
  for (const word of textWords) {
    if (isStopWord(word)) continue;
    best = Math.max(best, matchWord(query, word));
    if (best === QUALITY.exact) break;
  }
  return best;
}

export interface Segment {
  text: string;
  hit: boolean;
}

/** A text cut into runs, the words a query matches marked: for drawing them highlighted. */
export function markSegments(text: string, query: Query): Segment[] {
  const segments: Segment[] = [];
  for (const part of text.split(/([\p{L}\p{N}]+)/u)) {
    if (part === '') continue;
    const folded = words(part);
    const word = folded.length === 1 ? (folded[0] ?? '') : '';
    const hit =
      word !== '' &&
      !isStopWord(word) &&
      query.words.some((queryWord) => matchWord(queryWord, word) > 0);
    const last = segments.at(-1);
    if (last && last.hit === hit) last.text += part;
    else segments.push({ text: part, hit });
  }
  return segments;
}
