import { useEffect, useState } from 'react';
import type { ApiClient } from '../../api/client';
import type { CaseClip, Coverage, StreamRole } from '../../api/types';

/*
 * Which qualities a span of footage still has. Retention by space keeps HQ (main) fewer days than
 * LQ (sub), so a clip added in HQ may have only LQ left, and a span chosen in HQ may have none.
 * Read from the recorder's coverage, as the player reads it.
 */

/** The roles with footage in `fromMs` to `toMs`, main first. */
export function keptRoles(coverage: Coverage, fromMs: number, toMs: number): StreamRole[] {
  const kept = coverage.streams
    .filter((stream) =>
      stream.ranges.some(
        (range) => Date.parse(range.start) < toMs && Date.parse(range.end) > fromMs,
      ),
    )
    .map((stream) => stream.role);
  return (['main', 'sub'] as const).filter((role) => kept.includes(role));
}

/**
 * The quality to take: the one asked for where it is kept, else the one that is. Not known (null)
 * or nothing kept: the one asked for, which the box answers as it can.
 */
export function keptStream(asked: StreamRole, kept: readonly StreamRole[] | null): StreamRole {
  if (kept === null || kept.length === 0 || kept.includes(asked)) return asked;
  return kept[0] ?? asked;
}

/** The kept qualities of a span, asked once; null until the recorder answers, or if it does not. */
export async function readKept(
  api: ApiClient,
  cameraId: string,
  fromMs: number,
  toMs: number,
): Promise<StreamRole[] | null> {
  try {
    const coverage = await api.getCoverage(cameraId, {
      from: new Date(fromMs).toISOString(),
      to: new Date(toMs).toISOString(),
    });
    return keptRoles(coverage, fromMs, toMs);
  } catch {
    return null;
  }
}

/** The kept qualities of each clip of a case, by clip id; a clip is missing until its answer comes. */
export function useKeptQualities(
  api: ApiClient,
  clips: readonly CaseClip[] | null,
): Record<string, StreamRole[]> {
  const [kept, setKept] = useState<Record<string, StreamRole[]>>({});
  // One key for the spans asked: a note saved does not ask again.
  const spans =
    clips?.map((clip) => `${clip.id} ${clip.cameraId} ${clip.start} ${clip.end}`).join('\n') ?? '';
  useEffect(() => {
    if (spans === '') return;
    let alive = true;
    for (const line of spans.split('\n')) {
      const [id = '', cameraId = '', start = '', end = ''] = line.split(' ');
      void readKept(api, cameraId, Date.parse(start), Date.parse(end)).then((roles) => {
        if (alive && roles !== null) setKept((was) => ({ ...was, [id]: roles }));
      });
    }
    return () => {
      alive = false;
    };
  }, [api, spans]);
  return kept;
}
