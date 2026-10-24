import { ApiError } from '../../api/client';
import { PROBLEM_CASE_FULL, PROBLEM_CLIP_TOO_LONG } from '../../api/types';

/** What a case says about footage it holds (Q11). */
export const KEPT_LINE = 'Footage in a case is kept until you remove it from the case.';
export const KEPT_ADDING = 'Footage in a case is kept until the case is deleted.';

/** Q6: what a share link lets a person do, and what it needs. */
export function reachSentence(maxViewers: number): string {
  const devices = maxViewers === 1 ? 'device' : 'devices';
  return `Anyone with this link can watch these clips until it expires, on at most ${maxViewers.toString()} ${devices}, if they can reach this box: on your network, over your VPN or through your own proxy.`;
}

const dateTime = new Intl.DateTimeFormat('en-US', { dateStyle: 'medium', timeStyle: 'medium' });

/** A moment as the clip list writes it: "Oct 22, 2026, 2:03:10 PM". */
export function formatMoment(iso: string): string {
  return dateTime.format(new Date(iso));
}

/** "3 min", "1 h 5 min", "45 s": how long a clip lasts. */
export function formatSpan(startIso: string, endIso: string): string {
  const seconds = Math.max(0, Math.round((Date.parse(endIso) - Date.parse(startIso)) / 1000));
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
