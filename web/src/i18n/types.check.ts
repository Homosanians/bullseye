import type { TFunction } from 'i18next';

/*
 * Compiled by `tsc`, never run: proof that keys and ICU arguments are type-checked. Each
 * `@ts-expect-error` fails the type check if the line under it starts to compile, so a change that
 * loosened the typing (a widened catalog, a lost `parseInterpolation`) breaks the build.
 */
export function typedTextChecks(t: TFunction): string[] {
  return [
    t('signIn.title'),
    t('signIn.tooManyAttemptsSeconds', { seconds: 3 }),
    // @ts-expect-error A key that is not in the English catalog.
    t('signIn.noSuchKey'),
    // @ts-expect-error A plural's count is a number.
    t('signIn.tooManyAttemptsSeconds', { seconds: 'three' }),
    // @ts-expect-error A message with an argument needs it.
    t('signIn.tooManyAttemptsSeconds'),
    // @ts-expect-error The argument is named as the message names it.
    t('signIn.tooManyAttemptsMinutes', { seconds: 3 }),
  ];
}
