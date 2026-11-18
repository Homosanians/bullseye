import type { TFunction } from 'i18next';
import type { ExplainCondition, FilterCondition, SmartSearchReasonWord } from '../../api/types';
import type { ConditionWords } from '../conditions';

/*
 * Smart search's words for its attributes, their values and its two filter conditions (1g D5, D13,
 * D14), from its own catalog (`locales/<lang>/smart_search.json`). The vocabulary's codes
 * (`upper_color`, `long_sleeve`) are never shown: each has its words here, and a code a newer box
 * sends that this app does not know yet reads as the box's own word for it. The box ships the
 * attributes of `attributes.json` (Task 1 trimmed D5); the words of the rest of D5 are kept under
 * `reserved` in the catalog, for when a model reads them, and no screen offers them before.
 */

export type SmartSearchT = TFunction<'smart_search'>;

/** An attribute's name ("Top colour"); null for one this app has no words for. */
export function attributeName(t: SmartSearchT, attribute: string): string | null {
  switch (attribute) {
    case 'upper_color':
      return t('attributes.upperColor');
    case 'lower_color':
      return t('attributes.lowerColor');
    case 'upper_type':
      return t('reserved.attributes.upperType');
    case 'lower_type':
      return t('reserved.attributes.lowerType');
    case 'bag':
      return t('reserved.attributes.bag');
    case 'hat':
      return t('reserved.attributes.hat');
    case 'color':
      return t('attributes.color');
    case 'type':
      return t('reserved.attributes.type');
    case 'direction':
      return t('attributes.direction');
    default:
      return null;
  }
}

/** A value's words in a sentence ("red", "long sleeves", "no bag"); null for one this app has no words for. */
export function valueName(t: SmartSearchT, attribute: string, value: string): string | null {
  // The values whose words depend on their attribute.
  if (attribute === 'bag' && value === 'none') return t('reserved.values.noBag');
  if (attribute === 'hat' && value === 'yes') return t('reserved.values.withHat');
  if (attribute === 'hat' && value === 'no') return t('reserved.values.noHat');
  switch (value) {
    case 'black':
      return t('values.black');
    case 'white':
      return t('values.white');
    case 'grey':
      return t('values.grey');
    case 'red':
      return t('values.red');
    case 'orange':
      return t('values.orange');
    case 'yellow':
      return t('values.yellow');
    case 'green':
      return t('values.green');
    case 'blue':
      return t('values.blue');
    case 'purple':
      return t('values.purple');
    case 'pink':
      return t('values.pink');
    case 'brown':
      return t('values.brown');
    case 'beige':
      return t('values.beige');
    case 'short_sleeve':
      return t('reserved.values.shortSleeve');
    case 'long_sleeve':
      return t('reserved.values.longSleeve');
    case 'jacket_coat':
      return t('reserved.values.jacketCoat');
    case 'dress':
      return t('reserved.values.dress');
    case 'trousers':
      return t('reserved.values.trousers');
    case 'shorts':
      return t('reserved.values.shorts');
    case 'skirt':
      return t('reserved.values.skirt');
    case 'backpack':
      return t('reserved.values.backpack');
    case 'handbag':
      return t('reserved.values.handbag');
    case 'shoulder_bag':
      return t('reserved.values.shoulderBag');
    case 'car':
      return t('reserved.values.car');
    case 'suv':
      return t('reserved.values.suv');
    case 'van':
      return t('reserved.values.van');
    case 'pickup':
      return t('reserved.values.pickup');
    case 'truck':
      return t('reserved.values.truck');
    case 'bus':
      return t('reserved.values.bus');
    case 'motorcycle':
      return t('reserved.values.motorcycle');
    case 'bicycle':
      return t('reserved.values.bicycle');
    case 'towards':
      return t('values.towards');
    case 'away':
      return t('values.away');
    case 'left':
      return t('values.left');
    case 'right':
      return t('values.right');
    case 'still':
      return t('values.still');
    default:
      return null;
  }
}

/** A word that starts a chip or a line: its first letter in capitals ("Red", "SUV"). */
export const capital = (words: string, language: string) =>
  words.charAt(0).toLocaleUpperCase(language) + words.slice(1);

/** How sure, as a word in a sentence ("good", "strong"). */
export const strengthWord = (t: SmartSearchT, word: SmartSearchReasonWord) =>
  word === 'strong'
    ? t('words.strong')
    : word === 'possible'
      ? t('words.possible')
      : t('words.good');

/** A least confidence as a number in the page's language ("0.6"): one saved that is neither Good nor Strong. */
export const leastNumber = (least: number, language: string) =>
  new Intl.NumberFormat(language, { maximumFractionDigits: 2 }).format(least);

/**
 * The module's words for its two kinds (`modules/conditions.ts`): `t` is its catalog's, `language`
 * the page's (for the lists' "or" and the scores' decimals), `strong` the probability the box says
 * Strong asks (`GET smart-search/vocabulary`; null before it is read). `known` gives the box's own
 * word for an attribute or a value this app has none for.
 */
export function wordsOf(
  t: SmartSearchT,
  language: string,
  strong: () => number | null = () => null,
  known: {
    attribute: (attribute: string) => string | null;
    value: (value: string) => string | null;
  } = {
    attribute: () => null,
    value: () => null,
  },
): Record<'attribute' | 'describes', ConditionWords> {
  const or = (words: readonly string[]) =>
    new Intl.ListFormat(language, { type: 'disjunction' }).format(words);
  const score = (value: number) =>
    new Intl.NumberFormat(language, { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(
      value,
    );
  const attributeOf = (attribute: string) =>
    attributeName(t, attribute) ?? known.attribute(attribute) ?? t('conditions.appearance');
  const valueOf = (attribute: string, value: string) =>
    valueName(t, attribute, value) ?? known.value(value) ?? value.replaceAll('_', ' ');
  const attributeLine = (condition: Extract<FilterCondition, { kind: 'attribute' }>) => {
    const values = or(condition.values.map((value) => valueOf(condition.attribute, value)));
    const attribute = attributeOf(condition.attribute);
    const least = condition.minConfidence;
    if (least === undefined) return t('words.attribute', { attribute, values });
    return least === strong()
      ? t('words.attributeStrong', { attribute, values })
      : t('words.attributeAtLeast', { attribute, values, least: leastNumber(least, language) });
  };
  const describesLine = (condition: Extract<FilterCondition, { kind: 'describes' }>) =>
    condition.strength === 'strong'
      ? t('words.describesStrong', { text: condition.text })
      : t('words.describes', { text: condition.text });
  return {
    attribute: {
      name: t('conditions.appearance'),
      line: (condition) => (condition.kind === 'attribute' ? attributeLine(condition) : ''),
      summary: (condition) =>
        condition.kind === 'attribute'
          ? t('words.summaryAttribute', {
              attribute: attributeOf(condition.attribute).toLocaleLowerCase(language),
              values: or(condition.values.map((value) => valueOf(condition.attribute, value))),
            })
          : '',
      explain: (condition, line: ExplainCondition) => {
        if (condition.kind !== 'attribute') return { label: '', value: '' };
        const seen = line.value === undefined ? null : valueOf(condition.attribute, line.value);
        return {
          label: attributeLine(condition),
          value:
            seen === null
              ? ''
              : line.word !== undefined && line.score !== undefined
                ? t('words.explainValue', {
                    value: seen,
                    word: strengthWord(t, line.word),
                    score: score(line.score),
                  })
                : seen,
        };
      },
    },
    describes: {
      name: t('conditions.describes'),
      line: (condition) => (condition.kind === 'describes' ? describesLine(condition) : ''),
      summary: (condition) =>
        condition.kind === 'describes' ? t('words.summaryDescribes', { text: condition.text }) : '',
      explain: (condition, line: ExplainCondition) => {
        if (condition.kind !== 'describes') return { label: '', value: '' };
        return {
          label: describesLine(condition),
          value:
            line.word !== undefined && line.score !== undefined
              ? t('words.explainScore', {
                  word: strengthWord(t, line.word),
                  score: score(line.score),
                })
              : line.score !== undefined
                ? t('words.explainWeak')
                : '',
        };
      },
    },
  };
}
