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
  'their',
  'them',
  'there',
  'these',
  'they',
  'those',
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

/**
 * The slips between a typed word and a text word, at most `limit + 1`. A short typed word (4
 * letters or fewer) slips only by a letter left out or two letters swapped: "low" finds "slow"
 * and "dsik" finds "disk", but "zone" does not find "one", nor "user" "use".
 */
function slipsBetween(typed: string, text: string, limit: number): number {
  const slips = editDistance(typed, text, limit);
  if (typed.length > 4 || slips === 0) return slips;
  if (slips > 1) return limit + 1;
  if (text.length === typed.length + 1) return 1;
  const sorted = (letters: string) => letters.split('').sort().join('');
  if (text.length === typed.length && sorted(text) === sorted(typed)) return 1;
  return limit + 1;
}

/** How well a query word matches a text word: 1 exact, less for a start or a slip, 0 not at all. */
export const QUALITY = { exact: 1, prefix: 0.8, oneSlip: 0.6, twoSlips: 0.4 } as const;

export interface QueryWord {
  /** As typed, folded. */
  word: string;
  stem: string;
  /** The last word of a query still being typed: it may be the start of a longer word. */
  prefix: boolean;
  /**
   * A small word being typed ("the" on the way to "theme"): it counts only as the start of a
   * longer word, never as itself.
   */
  startOnly?: boolean;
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
  const last = all.at(-1);
  const queryWords: QueryWord[] = meaningful.map((word, index) => ({
    word,
    stem: stem(word),
    prefix: typing && index === meaningful.length - 1 && last === word,
  }));
  // A small word still being typed may be the start of a real one: "the" of "theme".
  if (typing && last !== undefined && isStopWord(last) && last.length >= 2) {
    queryWords.push({ word: last, stem: last, prefix: true, startOnly: true });
  }
  return { words: queryWords, onlyStopWords: all.length > 0 && meaningful.length === 0 };
}

/** How well one query word matches one text word (folded): see `QUALITY`. */
export function matchWord(query: QueryWord, word: string): number {
  if (query.startOnly) {
    return word.length > query.word.length && word.startsWith(query.word) && !isStopWord(word)
      ? QUALITY.prefix
      : 0;
  }
  const target = stem(word);
  if (query.stem === target || query.word === word) return QUALITY.exact;
  if (query.prefix && query.word.length >= 2 && word.startsWith(query.word)) return QUALITY.prefix;
  const limit = Math.max(allowedSlips(query.stem, target), allowedSlips(query.word, word));
  if (limit === 0) return 0;
  const slips = Math.min(
    slipsBetween(query.stem, target, limit),
    slipsBetween(query.word, word, limit),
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

/** The Russian (ЙЦУКЕН) keys, and the Latin (QWERTY) letters on the same keys. */
const RUSSIAN_KEYS = 'йцукенгшщзхъфывапролджэячсмитьбюё';
const LATIN_KEYS = "qwertyuiop[]asdfghjkl;'zxcvbnm,.`";

/**
 * A query typed with the Russian layout on, as the Latin keys it was meant to be ("вшыл" is
 * "disk"); null when it has no Cyrillic letters.
 */
export function fromRussianLayout(text: string): string | null {
  if (!/[а-яё]/i.test(text)) return null;
  return Array.from(text, (letter) => {
    const at = RUSSIAN_KEYS.indexOf(letter.toLowerCase());
    return at < 0 ? letter : (LATIN_KEYS[at] ?? letter);
  }).join('');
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
