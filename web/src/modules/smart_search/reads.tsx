import type { ReadsModule } from '../searchFilters';
import manifest from './manifest.json';

/** The module's read event (`server_analytics.appearance`, 1g D4): one per track, about its object. */
const OWN_EVENTS: ReadonlySet<string> = new Set(manifest.eventKinds);

/**
 * Smart search's read slot. It owns its appearance event, so the event's confidence is said in
 * words, never a percentage, and the feed folds the event into its track's card (1g Task 6). The
 * attributes themselves are drawn by Task 13; until then the slot draws nothing.
 */
export const READ: ReadsModule['READ'] = {
  Read: () => null,
  owns: (source, kind) => OWN_EVENTS.has(`${source}.${kind}`),
};
