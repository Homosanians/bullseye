import { Component, type ErrorInfo, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { RELOAD_GRACE_MS, isChunkLoadError, page, reloadForNewerBuild } from '../staleBuild';
import { Button } from './Button';
import styles from './ErrorBoundary.module.css';

interface ErrorBoundaryProps {
  children: ReactNode;
}

interface ErrorBoundaryState {
  /**
   * `broken`: the screen threw. `checking`: its code could not be fetched, and the server is asked
   * whether a newer build replaced this one (`staleBuild.ts`). `gone`: it could not be fetched and
   * a reload by itself would not help, or did not happen.
   */
  failed: 'broken' | 'checking' | 'gone' | null;
}

/**
 * Catches an error thrown while a screen renders, so that one broken screen leaves
 * the shell and the navigation working instead of a blank page. Give it a `key`
 * that changes with the route, and moving to another area clears the error.
 * A screen whose code could not be fetched reloads the page once when the server
 * has a newer build; else (Bullseye out of reach, or the same build) it says the
 * screen could not be loaded and offers Reload.
 */
export class ErrorBoundary extends Component<ErrorBoundaryProps, ErrorBoundaryState> {
  override state: ErrorBoundaryState = { failed: null };
  private mounted = false;
  private graceTimer: number | undefined;

  static getDerivedStateFromError(error: unknown): ErrorBoundaryState {
    return { failed: isChunkLoadError(error) ? 'checking' : 'broken' };
  }

  override componentDidMount() {
    this.mounted = true;
  }

  override componentWillUnmount() {
    this.mounted = false;
    window.clearTimeout(this.graceTimer);
  }

  override componentDidCatch(error: Error, info: ErrorInfo) {
    if (this.state.failed === 'checking') {
      void reloadForNewerBuild().then((reloading) => {
        if (!this.mounted) return;
        // A reload the page did not do (the person stayed to keep their edits) leaves Reload here.
        if (reloading) {
          this.graceTimer = window.setTimeout(() => {
            if (this.mounted) this.setState({ failed: 'gone' });
          }, RELOAD_GRACE_MS);
        } else {
          this.setState({ failed: 'gone' });
        }
      });
      return;
    }
    // The only record of the failure until the app has a log to send it to.
    console.error('A screen failed to render', error, info.componentStack);
  }

  override render() {
    const { failed } = this.state;
    if (failed === null) return this.props.children;
    // The server is being asked, or the page is reloading: a moment with nothing to say.
    if (failed === 'checking') return null;
    if (failed === 'gone') {
      return (
        <ScreenFailure
          gone
          onAction={() => {
            page.reload();
          }}
        />
      );
    }
    return (
      <ScreenFailure
        gone={false}
        onAction={() => {
          this.setState({ failed: null });
        }}
      />
    );
  }
}

/** What a failed screen says, and its one action: a function component, so its words come from the catalog. */
function ScreenFailure({ gone, onAction }: { gone: boolean; onAction: () => void }) {
  const { t } = useTranslation('core');
  return (
    <div role="alert" className={styles.failed}>
      <p>{gone ? t('screenFailure.gone') : t('screenFailure.broken')}</p>
      <Button onClick={onAction}>
        {gone ? t('screenFailure.reload') : t('screenFailure.tryAgain')}
      </Button>
    </div>
  );
}
