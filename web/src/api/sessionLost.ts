/*
 * The API client learns that the session ended (a 401) far from the component that decides
 * what the user sees. This is the wire between the two: the client's `onSessionLost` raises,
 * the session gate listens. Back the other way, the gate says when the session is good again
 * (`restored`), so what closed on the lost session (the events socket) opens again.
 */
type Listener = () => void;

const listeners = new Set<Listener>();
const restoredListeners = new Set<Listener>();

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
  /** The server says this page is signed in (again): the session gate calls it. */
  restored(): void {
    for (const listener of [...restoredListeners]) listener();
  },
  onRestored(listener: Listener): () => void {
    restoredListeners.add(listener);
    return () => {
      restoredListeners.delete(listener);
    };
  },
};
