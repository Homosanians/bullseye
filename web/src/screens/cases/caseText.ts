import { ApiError } from '../../api/client';
import { PROBLEM_CASE_FULL, PROBLEM_CLIP_TOO_LONG } from '../../api/types';
import type { ZoneClock } from '../zoneClock';

/** What a case says about footage it holds (Q11). */
export const KEPT_LINE =
  'Footage in a case is kept while the case is open: until you close it, remove the clip or delete the case.';

/** What a closed case says about its footage: it is not kept any more. */
export const CLOSED_LINE =
  'This case is closed, so its footage ages out like other footage; reopening it keeps what is still there.';

/** Q6: what a share link lets a person do, and what it needs. */
export function reachSentence(maxViewers: number): string {
  const devices = maxViewers === 1 ? 'device' : 'devices';
  return `Anyone with this link can watch these clips until it expires, on at most ${maxViewers.toString()} ${devices}, if they can reach this server: on your network, over your VPN or through your own proxy.`;
}

const dateTime = new Intl.DateTimeFormat('en-US', { dateStyle: 'medium', timeStyle: 'medium' });

/** A moment as the clip list writes it: "Oct 22, 2026, 2:03:10 PM". */
export function formatMoment(iso: string): string {
  return dateTime.format(new Date(iso));
}

/** "3 min", "1 h 5 min", "45 s": how long a clip lasts. */
export function formatSpan(startIso: string, endIso: string): string {
  return formatLength(Date.parse(endIso) - Date.parse(startIso));
}

/** The same, from a length in milliseconds (the clip range on the time scale says it too). */
export function formatLength(ms: number): string {
  const seconds = Math.max(0, Math.round(ms / 1000));
  const hours = Math.floor(seconds / 3600);
  const minutes = Math.floor((seconds % 3600) / 60);
  const rest = seconds % 60;
  const parts: string[] = [];
  if (hours > 0) parts.push(`${hours.toString()} h`);
  if (minutes > 0) parts.push(`${minutes.toString()} min`);
  if (rest > 0 && hours === 0) parts.push(`${rest.toString()} s`);
  return parts.length === 0 ? '0 s' : parts.join(' ');
}

/** The value of a `datetime-local` input (local time, to the second) for a moment. */
export function toLocalInput(ms: number): string {
  const date = new Date(ms);
  const two = (value: number) => value.toString().padStart(2, '0');
  const day = `${date.getFullYear().toString()}-${two(date.getMonth() + 1)}-${two(date.getDate())}`;
  return `${day}T${two(date.getHours())}:${two(date.getMinutes())}:${two(date.getSeconds())}`;
}

/** The moment a `datetime-local` value means, or NaN. */
export function fromLocalInput(value: string): number {
  return value === '' ? Number.NaN : new Date(value).getTime();
}

const pad2 = (value: number) => value.toString().padStart(2, '0');

/**
 * The value of a `datetime-local` input for a moment, on the wall clock of `clock`'s zone (the
 * server's): the times a clip range shows on the scale are the times its fields hold.
 */
export function toZoneInput(ms: number, clock: ZoneClock): string {
  const p = clock.parts(ms);
  const day = `${p.year.toString().padStart(4, '0')}-${pad2(p.month)}-${pad2(p.day)}`;
  return `${day}T${pad2(p.hour)}:${pad2(p.minute)}:${pad2(p.second)}`;
}

/**
 * The moment a `datetime-local` value means on the wall clock of `clock`'s zone, or NaN. A wall
 * time the clocks skip (the hour they go forward) lands just after the skip; one they pass twice
 * is the first.
 */
export function fromZoneInput(value: string, clock: ZoneClock): number {
  const match = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})(?::(\d{2}))?$/.exec(value);
  if (!match) return Number.NaN;
  // A value without seconds (a browser may write one) has no sixth group: it is :00.
  const [year, month, day, hour, minute, second] = Array.from({ length: 6 }, (_, at) =>
    Number(match[at + 1] ?? 0),
  );
  const wall = Date.UTC(year ?? 0, (month ?? 1) - 1, day ?? 1, hour ?? 0, minute ?? 0, second ?? 0);
  if (Number.isNaN(wall)) return Number.NaN;
  // The offset half a day before and after: a change of the clocks near the time is between them.
  const before = wall - clock.offsetAt(wall - HALF_DAY_MS);
  const after = wall - clock.offsetAt(wall + HALF_DAY_MS);
  const shows = (at: number) => at + clock.offsetAt(at) === wall;
  const valid = [before, after].filter(shows).sort((a, b) => a - b);
  return valid[0] ?? before;
}

const HALF_DAY_MS = 12 * 3_600_000;

export type FieldName = 'start' | 'end' | 'note' | 'title' | 'case';

/**
 * What a refused call says, sorted under the field it is about. A 422 names its fields; the
 * clip-too-long and case-full answers have none, so they go under the end time and the case.
 * Anything else is `other`, for an alert.
 */
export function refusalOf(error: unknown): {
  fields: Partial<Record<FieldName, string>>;
  other: unknown;
} {
  const fields: Partial<Record<FieldName, string>> = {};
  if (!(error instanceof ApiError)) return { fields, other: error };
  const { problem } = error;
  if (problem.type === PROBLEM_CLIP_TOO_LONG) {
    fields.end = problem.title;
    return { fields, other: null };
  }
  if (problem.type === PROBLEM_CASE_FULL) {
    fields.case = problem.title;
    return { fields, other: null };
  }
  for (const item of problem.errors ?? []) {
    if (
      item.path === 'start' ||
      item.path === 'end' ||
      item.path === 'note' ||
      item.path === 'title'
    ) {
      fields[item.path] = item.message;
    }
  }
  return { fields, other: Object.keys(fields).length > 0 ? null : error };
}
