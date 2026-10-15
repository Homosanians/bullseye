import { matchText, type Query } from './match';

/** The kinds of text a setting is found by, strongest first. */
export type Field = 'label' | 'option' | 'value' | 'place' | 'help' | 'keyword';

/**
 * What a match in each kind of text is worth: the label beats an option, an option beats the
 * help, the help beats a hand-written keyword. The current value sits between option and
 * help; the card's and page's names count least.
 */
export const FIELD_WEIGHT: Readonly<Record<Field, number>> = {
  label: 10,
  option: 7,
  value: 6,
  place: 2,
  help: 4,
  keyword: 3,
};

/** Each matched query word counts more than any weighting of one word can. */
const PER_WORD = 100;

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
}

/** How well a row matches: per query word its best field, weighted; 0 when it matches none. */
export function scoreRow(row: IndexedRow, query: Query): RowHit {
  let score = 0;
  let matched = 0;
  for (const word of query.words) {
    let best = 0;
    for (const field of Object.keys(FIELD_WEIGHT) as Field[]) {
      const quality = matchText(word, row.fields[field]);
      best = Math.max(best, quality * FIELD_WEIGHT[field]);
    }
    if (best > 0) {
      matched += 1;
      score += best;
    }
  }
  return { key: row.key, score: matched === 0 ? 0 : matched * PER_WORD + score, matched };
}

export interface CardHit<Card extends string = string> {
  card: Card;
  score: number;
  /** The rows to highlight: those that matched the most query words in the card. */
  rows: string[];
}

/**
 * The cards that hold matching rows, best first, at most `limit`. A card is as good as its best
 * row, with a small bonus for each further row that matches as many words, so several weak hits in
 * one card do not beat the one strong hit in another. Equal cards keep the index's order.
 */
export function rankCards<Card extends string>(
  rows: readonly IndexedRow<Card>[],
  query: Query,
  limit = 8,
): CardHit<Card>[] {
  if (query.words.length === 0) return [];
  const byCard = new Map<Card, { order: number; hits: RowHit[] }>();
  rows.forEach((row, order) => {
    const hit = scoreRow(row, query);
    if (hit.score === 0) return;
    const entry = byCard.get(row.card) ?? { order, hits: [] };
    entry.hits.push(hit);
    byCard.set(row.card, entry);
  });
  return Array.from(byCard, ([card, { order, hits }]) => {
    const best = Math.max(...hits.map((hit) => hit.score));
    const most = Math.max(...hits.map((hit) => hit.matched));
    const strongest = hits.filter((hit) => hit.matched === most).sort((a, b) => b.score - a.score);
    return {
      card,
      order,
      score: best + PER_EXTRA_ROW * (strongest.length - 1),
      rows: strongest.map((hit) => hit.key),
    };
  })
    .sort((a, b) => b.score - a.score || a.order - b.order)
    .slice(0, limit)
    .map(({ card, score, rows: keys }) => ({ card, score, rows: keys }));
}
