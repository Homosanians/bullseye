import { Component, type ErrorInfo, type ReactNode } from 'react';
import { isChunkLoadError, mayReload, page, reloadOnce } from '../staleBuild';
import { Button } from './Button';
import styles from './ErrorBoundary.module.css';

interface ErrorBoundaryProps {
  children: ReactNode;
}

interface ErrorBoundaryState {
  /**
   * `broken`: the screen threw. `gone`: its code could not be fetched (a build replaced since the
   * page loaded, `staleBuild.ts`). `reloading`: gone, and the page reloads for the new build.
   */
  failed: 'broken' | 'gone' | 'reloading' | null;
}

/**
 * Catches an error thrown while a screen renders, so that one broken screen leaves
 * the shell and the navigation working instead of a blank page. Give it a `key`
 * that changes with the route, and moving to another area clears the error.
 * A screen whose code is gone after an update reloads the page once, quietly; if
 * that did not help, it says the screen could not be loaded and offers Reload.
 */
export class ErrorBoundary extends Component<ErrorBoundaryProps, ErrorBoundaryState> {
  override state: ErrorBoundaryState = { failed: null };

  static getDerivedStateFromError(error: unknown): ErrorBoundaryState {
    if (!isChunkLoadError(error)) return { failed: 'broken' };
    return { failed: mayReload() ? 'reloading' : 'gone' };
  }

  override componentDidCatch(error: Error, info: ErrorInfo) {
    if (this.state.failed === 'reloading') {
      if (!reloadOnce()) this.setState({ failed: 'gone' });
      return;
    }
    // The only record of the failure until the app has a log to send it to.
    console.error('A screen failed to render', error, info.componentStack);
  }

  override render() {
    const { failed } = this.state;
    if (failed === null) return this.props.children;
    // The page is going: nothing to say in the moment before it does.
    if (failed === 'reloading') return null;
    if (failed === 'gone') {
      return (
        <div role="alert" className={styles.failed}>
          <p>This screen could not be loaded.</p>
          <Button
            onClick={() => {
              page.reload();
            }}
          >
            Reload
          </Button>
        </div>
      );
    }
    return (
      <div role="alert" className={styles.failed}>
        <p>This screen stopped working. The rest of the app is not affected.</p>
        <Button
          onClick={() => {
            this.setState({ failed: null });
          }}
        >
          Try again
        </Button>
      </div>
    );
  }
}
