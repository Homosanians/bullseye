import type { MockAiLoadRow } from '../../api/mockAiLoad';
import manifest from './manifest.json';

/**
 * Smart search's row in the mock's AI load (`GET system/ai-load`), found by file so the core mock
 * names no module: idle, nothing loaded, with two of its manifest's own figures, labelled by keys
 * of its catalog, one not reported yet.
 */
export const AI_LOAD_ROW: MockAiLoadRow = {
  seed: 6,
  base: 0,
  source: {
    id: manifest.id,
    kind: 'module',
    name: manifest.name,
    state: 'idle',
    stuckSinceUnixMs: null,
    cpuSecondsPerMinute: 0,
    acceleratorSecondsPerMinute: 0,
    memoryBytes: 0,
    ratePerSecond: 0,
    rateUnit: 'jobs',
    skippedPerMinute: 0,
    skippedBusyPerMinute: null,
    skippedRatePerMinute: null,
    errorsPerMinute: 0,
    queue: 0,
    jobMsP50: null,
    jobMsP95: null,
    restarts: 0,
    overUsual: false,
    cameras: [],
    figures: [
      { id: 'object_jobs', label: 'metrics.objectJobs', unit: 'count', kind: 'counter', value: 0 },
      { id: 'index_rows', label: 'metrics.indexRows', unit: 'count', kind: 'gauge', value: null },
    ],
  },
};
