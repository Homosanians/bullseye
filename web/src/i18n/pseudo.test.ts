import { IntlMessageFormat } from 'intl-messageformat';
import { expect, test } from 'vitest';
import { flattenCatalog, shapeOf } from './catalogChecks';
import { english } from './generated/english';
import { PSEUDO_LOCALE } from './locale';
import { pseudoCatalog, pseudoMessage } from './pseudo';

test('a pseudo message is bracketed, accented and about a third longer', () => {
  const pseudo = pseudoMessage('Sign in');
  expect(pseudo).toBe('[Šîîĝñ îîñ]');
  expect(pseudo.length - 2).toBeGreaterThanOrEqual(Math.ceil('Sign in'.length * 1.25));
});

test('arguments, plural cases and # stay as they are, so it takes the same arguments', () => {
  const source =
    "Try again in about {seconds, plural, one {# second} other {# seconds}} or {who}, can''t wait.";
  const pseudo = pseudoMessage(source);
  expect(shapeOf(pseudo)).toEqual(shapeOf(source));
  const format = (seconds: number) =>
    new IntlMessageFormat(pseudo, PSEUDO_LOCALE).format({ seconds, who: 'Ann' }) as string;
  expect(format(1)).toBe("[Ţŕý ååĝååîîñ îîñ ååƀööûûţ 1 šééçööñđ ööŕ Ann, çååñ'ţ ŵååîîţ.]");
  expect(format(5)).toContain('5 šééçööñđš');
});

test('every English message has a pseudo message with its arguments', () => {
  for (const [ns, nested] of Object.entries(english)) {
    const source = flattenCatalog(nested);
    const pseudo = flattenCatalog(pseudoCatalog(nested));
    expect(Object.keys(pseudo), ns).toEqual(Object.keys(source));
    for (const [key, message] of Object.entries(source)) {
      expect(shapeOf(pseudo[key] ?? ''), `${ns}:${key}`).toEqual(shapeOf(message));
      expect(pseudo[key]).toMatch(/^\[.*\]$/s);
    }
  }
});
