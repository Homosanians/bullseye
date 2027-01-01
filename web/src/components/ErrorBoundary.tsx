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
import { Callout } from './Callout';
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
  /** Try again was pressed: should it fail once more, a browser may have kept the failed code for good. */
  tried: boolean;
}

/**
 * Catches an error thrown while a screen renders, so that one broken screen leaves
 * the shell and the navigation working instead of a blank page. Give it a `key`
 * that changes with the route, and moving to another area clears the error.
 * A screen whose code could not be fetched reloads the page once when the server
 * has a newer build; else (Bullseye out of reach, or the same build) it says the
 * screen could not be loaded and offers Reload. A `part` of a screen says so at once and
 * offers Try again, with Reload beside it once that has failed too; where the server has a newer
 * build it says so and offers Reload.
 */
export class ErrorBoundary extends Component<ErrorBoundaryProps, ErrorBoundaryState> {
  override state: ErrorBoundaryState = { failed: null, tried: false };
  private mounted = false;
  private graceTimer: number | undefined;

  static getDerivedStateFromError(error: unknown): Pick<ErrorBoundaryState, 'failed'> {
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
    const { failed, tried } = this.state;
    if (failed === null) return this.props.children;
    const { part } = this.props;
    const tryAgain = () => {
      part?.onTryAgain();
      this.setState({ failed: null, tried: true });
    };
    const reload = () => {
      page.reload();
    };
    if (failed === 'broken') return <ScreenFailure kind="broken" onTryAgain={tryAgain} />;
    if (failed === 'checking') {
      // The server is being asked, or the page is reloading: a moment with nothing to say.
      return part === undefined ? null : (
        <ScreenFailure kind="part" onTryAgain={tryAgain} {...(tried ? { onReload: reload } : {})} />
      );
    }
    return failed === 'updated' ? (
      <PartUpdated onReload={reload} />
    ) : (
      <ScreenFailure kind="gone" onReload={reload} />
    );
  }
}

/** What a failed screen or part says, and what can be done: a function component, so its words come from the catalog. */
function ScreenFailure({
  kind,
  onTryAgain,
  onReload,
}: {
  kind: 'broken' | 'gone' | 'part';
  onTryAgain?: () => void;
  onReload?: () => void;
}) {
  const { t } = useTranslation('core');
  return (
    <div role="alert" className={styles.failed}>
      <p>
        {kind === 'broken' && t('screenFailure.broken')}
        {kind === 'gone' && t('screenFailure.gone')}
        {kind === 'part' && t('screenFailure.part')}
      </p>
      <div className={styles.actions}>
        {onTryAgain && <Button onClick={onTryAgain}>{t('screenFailure.tryAgain')}</Button>}
        {onReload && <Button onClick={onReload}>{t('screenFailure.reload')}</Button>}
      </div>
    </div>
  );
}

/** A newer build is there: nothing failed, and the part comes with it once the person reloads the page. */
function PartUpdated({ onReload }: { onReload: () => void }) {
  const { t } = useTranslation('core');
  return (
    <div role="alert" className={styles.updated}>
      <Callout
        action={
          <Button variant="link" onClick={onReload}>
            {t('screenFailure.reload')}
          </Button>
        }
      >
        {t('screenFailure.partUpdated')}
      </Callout>
    </div>
  );
}
