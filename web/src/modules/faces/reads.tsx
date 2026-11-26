import type { ReadsModule } from '../searchFilters';
import manifest from './manifest.json';

const OWN_EVENTS: ReadonlySet<string> = new Set(manifest.eventKinds);

export const READ: ReadsModule['READ'] = {
  Read: () => null,
  owns: (source, kind) => OWN_EVENTS.has(`${source}.${kind}`),
};
