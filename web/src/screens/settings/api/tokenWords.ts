import type { TFunction } from 'i18next';
import type { AccessRight, AccessToken } from '../../../api/types';
import { boxFormat, formatClock, formatDate } from '../../../time/boxTime';

/*
 * What the list and the panel say of a token, in one place, so the two never say it differently.
 */

const DAY_MS = 86_400_000;

/** From how many days before its end a token says so: the server warns the administrators from then on too. */
const EXPIRY_AHEAD_DAYS = 14;

/** A right's own words, as the form's rows say them. */
export function rightWords(t: TFunction, right: AccessRight): string {
  switch (right) {
    case 'read':
      return t('accessTokens.read');
    case 'images':
      return t('accessTokens.images');
    case 'names':
      return t('accessTokens.names');
    case 'see_mode':
      return t('accessTokens.seeMode');
    case 'switch_mode':
      return t('accessTokens.switchMode');
  }
}

/** Everything it may do, whole: "Read cameras and events, Images, Names". */
export const rightsWhole = (t: TFunction, rights: readonly AccessRight[]): string =>
  rights.map((right) => rightWords(t, right)).join(', ');

/** The same in as few words as a table's second line has room for: "Read, Images, Names", "Mode". */
export function rightsShort(t: TFunction, rights: readonly AccessRight[]): string {
  const words = rights.map((right) => {
    if (right === 'read') return t('accessTokens.readShort');
    if (right === 'see_mode' || right === 'switch_mode') return t('accessTokens.modeShort');
    return rightWords(t, right);
  });
  return [...new Set(words)].join(', ');
}

/**
 * Its cameras as a count. A token that reads none needs none; one whose cameras were all deleted has none left, which is not
 * the same as all of them.
 */
export function camerasShort(t: TFunction, token: Pick<AccessToken, 'rights' | 'cameras'>): string {
  if (!token.rights.includes('read')) return t('accessTokens.camerasNotNeeded');
  if (token.cameras === null) return t('accessTokens.all');
  return t('accessTokens.camerasCount', { count: token.cameras.length });
}

/** Its cameras by name, once the names are known; the count until then. */
export function camerasWhole(
  t: TFunction,
  token: Pick<AccessToken, 'rights' | 'cameras'>,
  names: ReadonlyMap<string, string>,
): string {
  const cameras = token.rights.includes('read') ? (token.cameras ?? []) : [];
  const named = cameras.flatMap((id) => names.get(id) ?? []);
  return named.length === 0 || named.length < cameras.length
    ? camerasShort(t, token)
    : named.join(', ');
}

/** The day a moment falls on where the server is, counted, so that two of them can be told apart by whole days. */
function dayOf(at: number): number {
  const zone = boxFormat()?.zone ?? new Intl.DateTimeFormat().resolvedOptions().timeZone;
  const day = formatDate(at, { format: { zone, clockFormat: '24h', dateFormat: 'ymd' } });
  return Date.parse(day) / DAY_MS;
}

/** What a token near its end or past it says beside the date; null for one with time left. */
function expiryNotice(
  t: TFunction,
  expires: string | null,
  now: number,
): { words: string; tone: 'warning' | 'danger' } | null {
  if (expires === null) return null;
  const end = Date.parse(expires);
  if (end <= now) return { words: t('accessTokens.expired'), tone: 'danger' };
  if (end - now > EXPIRY_AHEAD_DAYS * DAY_MS) return null;
  return {
    words: t('accessTokens.expiresIn', { days: dayOf(end) - dayOf(now) }),
    tone: 'warning',
  };
}

/** What the list says of a token that does not work, or not for long: that it expired, that its maker is disabled, or that its end is near. */
export function tokenNotice(
  t: TFunction,
  token: Pick<AccessToken, 'expires' | 'makerActive'>,
  now: number,
): { words: string; tone: 'warning' | 'danger' } | null {
  const end = expiryNotice(t, token.expires, now);
  // An expired one stays expired when its maker is enabled again.
  if (token.makerActive || end?.tone === 'danger') return end;
  return { words: t('accessTokens.stopped'), tone: 'danger' };
}

/** The day of a moment that has been: `today`, `yesterday`, or its date. */
export function dayWords(t: TFunction, at: string, now: number): string {
  const ago = dayOf(now) - dayOf(Date.parse(at));
  if (ago <= 0) return t('accessTokens.today');
  return ago === 1 ? t('accessTokens.yesterday') : formatDate(at);
}

/** The same at the start of a line: `Today`, `Yesterday`, or its date. */
export function dayTitle(t: TFunction, at: string, now: number): string {
  const ago = dayOf(now) - dayOf(Date.parse(at));
  if (ago <= 0) return t('accessTokens.todayTitle');
  return ago === 1 ? t('accessTokens.yesterdayTitle') : formatDate(at);
}

/** When it was last used, day and clock: "Today, 13:58". */
export const lastUsedWhole = (t: TFunction, at: string | null, now: number): string =>
  at === null ? t('accessTokens.never') : `${dayTitle(t, at, now)}, ${formatClock(at)}`;
