import { lazy, useState, type ComponentType, type ReactNode } from 'react';
import { ErrorBoundary } from '../components/ErrorBoundary';
import { loadSheetsAgain } from '../staleBuild';

/**
 * A part of a screen whose code comes when it is first drawn. Where it does not come, the part says so
 * in its own place and can be tried again, and the rest of the screen, with what is not saved there,
 * stays. The wait is the caller's `Suspense`. Not for a whole screen: the shell's boundary has those.
 */
export function lazyPart<Props extends object>(
  load: () => Promise<{ default: (props: Props) => ReactNode }>,
): ComponentType<Props> {
  // React keeps a failed `lazy` for good: each failure puts a new one in its place, for Try again
  // and for the next time the part is opened.
  let next = lazy(load);
  return function LazyPart(props: Props) {
    const [Part, setPart] = useState(() => next);
    return (
      <ErrorBoundary
        part={{
          onFailed: () => {
            next = lazy(async () => {
              await loadSheetsAgain();
              return load();
            });
          },
          onTryAgain: () => {
            setPart(() => next);
          },
        }}
      >
        <Part {...props} />
      </ErrorBoundary>
    );
  };
}
