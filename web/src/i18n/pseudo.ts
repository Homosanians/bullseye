import { parse, TYPE, type MessageFormatElement } from '@formatjs/icu-messageformat-parser';
import { printAST } from '@formatjs/icu-messageformat-parser/printer.js';

/** Each ASCII letter's accented look-alike: still readable, plainly not English. */
const ACCENTED = new Map<string, string>();
const PLAIN = 'abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ';
const LOOK_ALIKE = 'åƀçđéƒĝĥîĵķļɱñöþǫŕšţûṽŵẋýžÅƁÇĐÉƑĜĤÎĴĶĻṀÑÖÞǪŔŠŢÛṼŴẊÝŽ';
for (let index = 0; index < PLAIN.length; index += 1) {
  ACCENTED.set(PLAIN.charAt(index), LOOK_ALIKE.charAt(index));
}

const VOWEL = /[aeiouAEIOU]/;

/** Accents every letter and doubles the vowels: English grows by about a third, as German does. */
function stretch(text: string): string {
  let out = '';
  for (const char of text) {
    const accented = ACCENTED.get(char) ?? char;
    out += VOWEL.test(char) ? accented + accented : accented;
  }
  return out;
}

function walk(elements: MessageFormatElement[]): MessageFormatElement[] {
  return elements.map((element) => {
    switch (element.type) {
      case TYPE.literal:
        return { ...element, value: stretch(element.value) };
      case TYPE.plural:
      case TYPE.select:
        return {
          ...element,
          options: Object.fromEntries(
            Object.entries(element.options).map(([key, option]) => [
              key,
              { ...option, value: walk(option.value) },
            ]),
          ),
        };
      case TYPE.tag:
        return { ...element, children: walk(element.children) };
      default:
        return element;
    }
  });
}

/**
 * One ICU message in the pseudo-locale: the text outside arguments accented and stretched, the
 * whole in brackets. Argument names, plural and select keys and `#` stay as they are, so the
 * message takes the same arguments as its English.
 */
export function pseudoMessage(message: string): string {
  const ast = walk(parse(message));
  // The printer's types declare their own copy of the parser's TYPE enum: the same values.
  // eslint-disable-next-line @typescript-eslint/no-unsafe-enum-assignment
  return `[${printAST(ast)}]`;
}

/** A nested catalog with every message in the pseudo-locale. */
export function pseudoCatalog(catalog: unknown): unknown {
  if (typeof catalog === 'string') return pseudoMessage(catalog);
  if (catalog !== null && typeof catalog === 'object') {
    return Object.fromEntries(
      Object.entries(catalog).map(([key, value]) => [key, pseudoCatalog(value)]),
    );
  }
  return catalog;
}
