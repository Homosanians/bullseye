import { Component, type ErrorInfo, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import {
  RELOAD_GRACE_MS,
  isChunkLoadError,
  newerBuildServed,
  page,
  reloadForNewerBuild,
} from '../staleBuild';
import { Button } from './Button';
import styles from './ErrorBoundary.module.css';

interface ErrorBoundaryProps {
  children: ReactNode;
  /**
   * Set for a part of a screen (`screens/lazyPart.tsx`): what is not saved beside it must stay, so the page
   * is never reloaded without being told to, and the part's code can be asked for again.
   */
  part?: { onFailed: () => void; onTryAgain: () => void };
}

interface ErrorBoundaryState {
  /**
   * `broken`: the screen threw. `checking`: its code could not be fetched, and the server is asked
   * whether a newer build replaced this one (`staleBuild.ts`). `gone`: it could not be fetched and
   * a reload by itself would not help, or did not happen. `updated`: a part's code could not be
   * fetched and the server has a newer build: only a reload brings it.
   */
  failed: 'broken' | 'checking' | 'gone' | 'updated' | null;
}

/**
 * Catches an error thrown while a screen renders, so that one broken screen leaves
 * the shell and the navigation working instead of a blank page. Give it a `key`
 * that changes with the route, and moving to another area clears the error.
 * A screen whose code could not be fetched reloads the page once when the server
 * has a newer build; else (Bullseye out of reach, or the same build) it says the
 * screen could not be loaded and offers Reload. A `part` of a screen says so at once and
 * offers Try again; it offers Reload only where the server has a newer build.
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
    const { part } = this.props;
    part?.onFailed();
    if (this.state.failed === 'checking' && part !== undefined) {
      void newerBuildServed().then((newer) => {
        // Tried again meanwhile: the answer was about the last try.
        if (newer && this.mounted && this.state.failed === 'checking') {
          this.setState({ failed: 'updated' });
        }
      });
      return;
    }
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
    const { part } = this.props;
    const tryAgain = () => {
      part?.onTryAgain();
      this.setState({ failed: null });
    };
    if (failed === 'broken') return <ScreenFailure words="broken" onAction={tryAgain} />;
    if (failed === 'checking') {
      // The server is being asked, or the page is reloading: a moment with nothing to say.
      return part === undefined ? null : <ScreenFailure words="part" onAction={tryAgain} />;
    }
    return (
      <ScreenFailure
        words={failed === 'updated' ? 'partUpdated' : 'gone'}
        onAction={() => {
          page.reload();
        }}
      />
    );
  }
}

/** What a failed screen or part says, and its one action: a function component, so its words come from the catalog. */
function ScreenFailure({
  words,
  onAction,
}: {
  words: 'broken' | 'gone' | 'part' | 'partUpdated';
  onAction: () => void;
}) {
  const { t } = useTranslation('core');
  const reloads = words === 'gone' || words === 'partUpdated';
  return (
    <div role="alert" className={styles.failed}>
      <p>{t(`screenFailure.${words}`)}</p>
      <Button onClick={onAction}>
        {reloads ? t('screenFailure.reload') : t('screenFailure.tryAgain')}
      </Button>
    </div>
  );
}
