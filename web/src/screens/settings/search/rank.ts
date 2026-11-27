import { isStopWord, matchText, matchWord, QUALITY, type Query } from './match';

/** The kinds of text a setting is found by. */
export type Field = 'label' | 'option' | 'value' | 'title' | 'help' | 'keyword' | 'place';

/**
 * What a match in each kind of text is worth: the label beats an option, an option beats the
 * help, the help beats a hand-written keyword. The current value sits between option and help,
 * as does the heading of the row's card ("How long footage is kept"); the page's name ("Storage &
 * Retention") counts least.
 */
export const FIELD_WEIGHT: Readonly<Record<Field, number>> = {
  label: 10,
  option: 7,
  value: 6,
  title: 5,
  help: 4,
  keyword: 3,
  place: 2,
};

const FIELDS = Object.keys(FIELD_WEIGHT) as Field[];

/** Each matched query word counts more than any weighting of one word can. */
const PER_WORD = 100;

/** Two query words found side by side in one text ("storage full") add this much. */
const PHRASE = 5;

/** A further matched row in the same card adds a little, never more than one strong row. */
const PER_EXTRA_ROW = 2;

/** One searchable setting row, with its texts as folded words. */
export interface IndexedRow<Card extends string = string> {
  /** The row's setting path, or `label:<label>` for a row without one. */
  key: string;
  card: Card;
  fields: Readonly<Record<Field, readonly string[]>>;
}

export interface RowHit {
  key: string;
  score: number;
  /** How many query words it matched. */
  matched: number;
  /** The query is the row's whole label: its card goes before cards that only have the words. */
  wholeLabel: boolean;
}

/** Whether two neighbouring query words are, exactly, neighbouring words of one of the texts. */
function hasPhrase(row: IndexedRow, query: Query): boolean {
  if (query.words.length < 2) return false;
  return FIELDS.some((field) => {
    const text = row.fields[field].filter((word) => !isStopWord(word));
    return query.words.some((word, index) => {
      const next = query.words[index + 1];
      if (!next) return false;
      return text.some(
        (textWord, at) =>
          matchWord(word, textWord) === QUALITY.exact &&
          matchWord(next, text[at + 1] ?? '') >= QUALITY.prefix,
      );
    });
  });
}

/** A query that is a row's whole label ("Alert", "Motion sensitivity") adds this much. */
const WHOLE_LABEL = 5;

/**
 * Whether the query's words are, exactly and in order, all the words of the row's label. A small
 * word still being typed ("Keep events for", whose "for" may yet become "format") is the label's
 * own when it is the label's last word, and no whole label otherwise.
 */
function isWholeLabel(row: IndexedRow, query: Query): boolean {
  const label = row.fields.label.filter((word) => !isStopWord(word));
  const typing = query.words.at(-1)?.startOnly ? query.words.at(-1) : undefined;
  const words = typing ? query.words.slice(0, -1) : query.words;
  if (typing && row.fields.label.at(-1) !== typing.word) return false;
  return (
    words.length > 0 &&
    label.length === words.length &&
    words.every((word, at) => matchWord(word, label[at] ?? '') === QUALITY.exact)
  );
}

/** A start of a word counts this much of itself where the whole word is found elsewhere. */
const PREFIX_BESIDE_EXACT = 0.3;

/**
 * How well a row matches: per query word its best field, weighted; 0 when it matches none.
 * `found` is, per query word, its best match anywhere in the index: a weaker kind of match then
 * counts less or not at all. A slip ("mark" for "dark") is no match where the word itself, or a
 * word it starts, is found; a start ("disc" in "discards") counts little where the word itself is.
 */
export function scoreRow(row: IndexedRow, query: Query, found?: readonly number[]): RowHit {
  let score = 0;
  let matched = 0;
  query.words.forEach((word, index) => {
    let best = 0;
    const floor = found?.[index] ?? 0;
    for (const field of FIELDS) {
      let quality = matchText(word, row.fields[field]);
      if (quality < floor) {
        quality = quality >= QUALITY.prefix ? quality * PREFIX_BESIDE_EXACT : 0;
      }
      best = Math.max(best, quality * FIELD_WEIGHT[field]);
    }
    if (best > 0) {
      matched += 1;
      score += best;
    }
  });
  if (matched === 0) return { key: row.key, score: 0, matched, wholeLabel: false };
  const wholeLabel = isWholeLabel(row, query);
  return {
    key: row.key,
    score:
      matched * PER_WORD +
      score +
      (hasPhrase(row, query) ? PHRASE : 0) +
      (wholeLabel ? WHOLE_LABEL : 0),
    matched,
    wholeLabel,
  };
}

export interface CardHit<Card extends string = string> {
  card: Card;
  score: number;
  /** The rows to highlight: those that matched the most query words in the card. */
  rows: string[];
}

/**
 * The cards that hold matching rows, best first, at most `limit`.
 *
 * - A query word found exactly (or as a start) somewhere counts nowhere as a mere slip, and a
 *   word found exactly counts little as the start of another.
 * - Only the cards that match as many query words as the best one are kept: a two-word search
 *   does not bring every card that has one of the words.
 * - A card is as good as its best row, with a small bonus for each further row that matches as
 *   many words, so several weak hits in one card do not beat the one strong hit in another.
 * - A card with a row whose whole label is the query goes before the cards without one, however
 *   many of their rows have the words: an exact label outranks the same words in other rows' help.
 * - Equal cards keep the index's order.
 */
export function rankCards<Card extends string>(
  rows: readonly IndexedRow<Card>[],
  query: Query,
  limit = 8,
): CardHit<Card>[] {
  if (query.words.length === 0) return [];
  const found = query.words.map((word) => {
    const best = Math.max(
      0,
      ...rows.flatMap((row) => FIELDS.map((field) => matchText(word, row.fields[field]))),
    );
    // Only an exact word or a start sets the bar: among slips, the best one is not preferred.
    return best >= QUALITY.prefix ? best : 0;
  });
  const byCard = new Map<Card, { order: number; hits: RowHit[] }>();
  rows.forEach((row, order) => {
    const hit = scoreRow(row, query, found);
    if (hit.score === 0) return;
    const entry = byCard.get(row.card) ?? { order, hits: [] };
    entry.hits.push(hit);
    byCard.set(row.card, entry);
  });
  const cards = Array.from(byCard, ([card, { order, hits }]) => {
    const most = Math.max(...hits.map((hit) => hit.matched));
    const strongest = hits.filter((hit) => hit.matched === most).sort((a, b) => b.score - a.score);
    return {
      card,
      order,
      most,
      wholeLabel: strongest.some((hit) => hit.wholeLabel),
      score: (strongest[0]?.score ?? 0) + PER_EXTRA_ROW * (strongest.length - 1),
      rows: strongest.map((hit) => hit.key),
    };
  });
  const top = Math.max(0, ...cards.map((card) => card.most));
  return cards
    .filter((card) => card.most === top)
    .sort(
      (a, b) =>
        Number(b.wholeLabel) - Number(a.wholeLabel) || b.score - a.score || a.order - b.order,
    )
    .slice(0, limit)
    .map(({ card, score, rows: keys }) => ({ card, score, rows: keys }));
}
