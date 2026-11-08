import 'i18next';
import type { english } from './generated/english';

/*
 * Typed keys and arguments. `resources` is the English catalogs as literal types
 * (`npm run i18n:sync`), so a key that is not in English does not compile, and with
 * `parseInterpolation: 'icu'` i18next reads each message's ICU arguments: `{name}` takes a string or
 * a number, `plural` a number, `select` its cases, and a message with arguments needs them all.
 * src/i18n/types.check.ts holds the cases that must not compile.
 */
declare module 'i18next' {
  interface CustomTypeOptions {
    defaultNS: 'core';
    resources: typeof english;
    parseInterpolation: 'icu';
    returnNull: false;
  }
}
