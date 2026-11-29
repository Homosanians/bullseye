import type { CellNumbers, KeptNumbers } from './retentionNumbers';

/** Red stub (the timeline back by dates). */
export interface Run {
  kind: 'regular' | 'events';
  shade: 'now' | 'fits';
  near: number;
  far: number;
}
export function warp(days: number): number {
  return days;
}
export function calendarX(_daysAgo: number, _span: number): number {
  return 0;
}
export function calendarSpan(_numbers: CellNumbers): number {
  return 0;
}
export function calendarTicks(_span: number, _width: number | null): number[] {
  return [];
}
export function tickDate(_daysAgo: number, _today: number): string {
  return '';
}
export function laneSegments(_regular: KeptNumbers, _events: KeptNumbers): Run[] {
  return [];
}
