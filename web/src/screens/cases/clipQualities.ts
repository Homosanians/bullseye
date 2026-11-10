import type { TFunction } from 'i18next';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import type { ApiClient } from '../../api/client';
import type { CaseClip, Coverage, StreamRole } from '../../api/types';

/*
 * Which quality a span of footage still has. Retention by space keeps HQ (main) fewer days than
 * LQ (sub), so a clip added in HQ may have only LQ left, or HQ for part of it only. Read from the
 * recorder's coverage, as the player reads it; the box chooses the same way for the clip download
 * and the case archive (`SegmentReader.ChooseAsync`).
 */

/** How much less of a span a stream may cover and still count as covering it whole (the box's slack). */
export const WHOLE_SLACK_MS = 2000;

/** The longest span one coverage request takes (`VideoApi.MaxRange`). */
const MAX_COVERAGE_MS = 31 * 24 * 3_600_000;

/** How much of a span each stream holds, in ms. */
export interface Kept {
  main: number;
  sub: number;
  length: number;
}

/** Why a quality other than the clip's own was taken: its own is missing, or covers part only. */
export type QualityReason = 'own' | 'missing' | 'partial';

export interface QualityChoice {
  /** The quality to show and take; null when neither stream kept any of the span. */
  stream: StreamRole | null;
  reason: QualityReason;
}

/** How much of `fromMs` to `toMs` each stream of the coverage holds. */
export function keptOf(coverage: Coverage, fromMs: number, toMs: number): Kept {
  const covered = (role: StreamRole) =>
    coverage.streams
      .filter((stream) => stream.role === role)
      .flatMap((stream) => stream.ranges)
      .reduce(
        (sum, range) =>
          sum +
          Math.max(
            0,
            Math.min(toMs, Date.parse(range.end)) - Math.max(fromMs, Date.parse(range.start)),
          ),
        0,
      );
  return { main: covered('main'), sub: covered('sub'), length: toMs - fromMs };
}

/**
 * The quality to take, as the box takes it: the one asked for where it covers the span as well as
 * the other, else the other. Not known (null): the one asked for.
 */
export function chooseQuality(asked: StreamRole, kept: Kept | null): QualityChoice {
  if (kept === null) return { stream: asked, reason: 'own' };
  const other: StreamRole = asked === 'main' ? 'sub' : 'main';
  const own = kept[asked];
  const theirs = kept[other];
  if (own === 0 && theirs === 0) return { stream: null, reason: 'own' };
  if (own >= kept.length - WHOLE_SLACK_MS) return { stream: asked, reason: 'own' };
  if (theirs > own + WHOLE_SLACK_MS || (own === 0 && theirs > 0)) {
    return { stream: other, reason: own === 0 ? 'missing' : 'partial' };
  }
  return { stream: asked, reason: 'own' };
}

/** The sentence that says which quality is left: of a clip or a span, none of the other or part. */
export function qualityWords(
  t: TFunction,
  stream: StreamRole,
  kind: 'clipOnly' | 'clipWhole' | 'spanOnly' | 'spanWhole',
): string {
  const standard = stream === 'sub';
  switch (kind) {
    case 'clipOnly':
      return standard ? t('caseQuality.clipOnlyStandard') : t('caseQuality.clipOnlyHigh');
    case 'clipWhole':
      return standard ? t('caseQuality.clipWholeStandard') : t('caseQuality.clipWholeHigh');
    case 'spanOnly':
      return standard ? t('caseQuality.spanOnlyStandard') : t('caseQuality.spanOnlyHigh');
    case 'spanWhole':
      return standard ? t('caseQuality.spanWholeStandard') : t('caseQuality.spanWholeHigh');
  }
}

/** The kept qualities of one span, asked once; null if the recorder does not answer. */
export async function readKept(
  api: ApiClient,
  cameraId: string,
  fromMs: number,
  toMs: number,
  signal?: AbortSignal,
): Promise<Kept | null> {
  try {
    const coverage = await api.getCoverage(
      cameraId,
      { from: new Date(fromMs).toISOString(), to: new Date(toMs).toISOString() },
      signal,
    );
    return keptOf(coverage, fromMs, toMs);
  } catch {
    return null;
  }
}

/** One coverage request: a camera from its earliest clip's start to its latest clip's end. */
interface Window {
  key: string;
  cameraId: string;
  fromMs: number;
  toMs: number;
}

/**
 * The windows that cover the clips: one per camera, cut where it would pass the longest range a
 * coverage request takes.
 */
export function windowsOf(clips: readonly CaseClip[]): Window[] {
  const byCamera = new Map<string, { fromMs: number; toMs: number }[]>();
  for (const clip of clips) {
    const spans = byCamera.get(clip.cameraId) ?? [];
    spans.push({ fromMs: Date.parse(clip.start), toMs: Date.parse(clip.end) });
    byCamera.set(clip.cameraId, spans);
  }
  const windows: Window[] = [];
  for (const [cameraId, spans] of byCamera) {
    spans.sort((a, b) => a.fromMs - b.fromMs);
    let open: { fromMs: number; toMs: number } | null = null;
    const close = () => {
      if (open !== null) {
        windows.push({ key: `${cameraId}|${open.fromMs}|${open.toMs}`, cameraId, ...open });
      }
    };
    for (const span of spans) {
      if (open !== null && Math.max(open.toMs, span.toMs) - open.fromMs <= MAX_COVERAGE_MS) {
        open.toMs = Math.max(open.toMs, span.toMs);
      } else {
        close();
        open = { ...span };
      }
    }
    close();
  }
  return windows;
}

/**
 * The kept qualities of each clip of a case: one coverage request per camera (over its clips'
 * whole stretch), asked again only for a camera whose stretch changed, and abandoned when it no
 * longer matters. Answers null for a clip until its camera's coverage has come.
 */
export function useClipKept(
  api: ApiClient,
  clips: readonly CaseClip[] | null,
): (clip: CaseClip) => Kept | null {
  const windows = useMemo(() => windowsOf(clips ?? []), [clips]);
  const keys = windows.map((window) => window.key).join('\n');
  const [held, setHeld] = useState<Readonly<Record<string, Coverage>>>({});
  const asked = useRef(new Map<string, AbortController>());

  useEffect(() => {
    const wanted = new Set(keys === '' ? [] : keys.split('\n'));
    for (const [key, controller] of asked.current) {
      if (wanted.has(key)) continue;
      controller.abort();
      asked.current.delete(key);
    }
    for (const key of wanted) {
      if (asked.current.has(key)) continue;
      const [cameraId = '', from = '', to = ''] = key.split('|');
      const controller = new AbortController();
      asked.current.set(key, controller);
      api
        .getCoverage(
          cameraId,
          { from: new Date(Number(from)).toISOString(), to: new Date(Number(to)).toISOString() },
          controller.signal,
        )
        .then(
          (coverage) => {
            if (!controller.signal.aborted) setHeld((was) => ({ ...was, [key]: coverage }));
          },
          () => undefined,
        );
    }
  }, [api, keys]);

  useEffect(() => {
    const running = asked.current;
    return () => {
      for (const controller of running.values()) controller.abort();
      running.clear();
    };
  }, []);

  return useCallback(
    (clip: CaseClip) => {
      const fromMs = Date.parse(clip.start);
      const toMs = Date.parse(clip.end);
      const window = windows.find(
        (each) => each.cameraId === clip.cameraId && each.fromMs <= fromMs && each.toMs >= toMs,
      );
      const coverage = window === undefined ? undefined : held[window.key];
      return coverage === undefined ? null : keptOf(coverage, fromMs, toMs);
    },
    [windows, held],
  );
}
