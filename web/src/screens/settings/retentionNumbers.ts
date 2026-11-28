import type { StreamEstimate } from '../../api/types';
import type { CellEstimate, CellKey, GridState } from './retentionGrid';
import type { EventCost } from './eventCost';
import type { PreviewOptions } from './retentionPreview';

/** Red stub (retention grid plan, Task 7). */
export interface KeptNumbers {
  now: number | null;
  fits: number | null;
  cap: number | null;
  state?: 'notKept' | 'sameAsRegular';
}
export type CellNumbers = Record<CellKey, KeptNumbers>;
export interface FootageAges {
  regular: { high: number | null; low: number | null };
  events: { high: number | null; low: number | null };
}

export function formatKept(_numbers: KeptNumbers): string {
  return '';
}
export function spokenKept(_numbers: KeptNumbers): string {
  return '';
}
export function timelineEnd(_numbers: CellNumbers): number {
  return 150;
}
export function timelineX(_days: number, _end: number): number {
  return 0;
}
export function footageAges(_streams: readonly StreamEstimate[], _now: number): FootageAges {
  return { regular: { high: null, low: null }, events: { high: null, low: null } };
}
export function reallocate(
  streams: readonly StreamEstimate[],
  _options: PreviewOptions,
): StreamEstimate[] {
  return [...streams];
}
export function cellNumbers(
  _grid: GridState,
  _cost: EventCost | null,
  _ages: FootageAges,
  _maxDays: number | null,
): CellNumbers {
  const none: KeptNumbers = { now: null, fits: null, cap: null };
  return { regularHigh: none, regularLow: none, eventHigh: none, eventLow: none };
}
export function keptEstimates(
  _grid: GridState,
  _numbers: CellNumbers,
): Record<CellKey, CellEstimate> {
  const none: CellEstimate = { rule: '', detail: null };
  return { regularHigh: none, regularLow: none, eventHigh: none, eventLow: none };
}
