/*
 * The API client learns that the session ended (a 401) far from the component that decides
 * what the user sees. This is the wire between the two: the client's `onSessionLost` raises,
 * the session gate listens.
 */
type Listener = () => void;

const listeners = new Set<Listener>();

export const sessionLost = {
  raise(): void {
    for (const listener of [...listeners]) listener();
  },
  subscribe(listener: Listener): () => void {
    listeners.add(listener);
    return () => {
      listeners.delete(listener);
    };
  },
};
