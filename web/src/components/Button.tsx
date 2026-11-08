import { Check } from 'lucide-react';
import { useCallback, useEffect, useState, type ButtonHTMLAttributes, type Ref } from 'react';
import { useBusyAfterDelay } from './busyDelay';
import { cx } from './cx';
import { Icon } from './Icon';
import { SAVE_FAILED_CLASS, saveFailureProps, type SaveFailure } from './saveFailure';
import styles from './Button.module.css';

/**
 * `primary`, `secondary` and `text` are boxed 32 px buttons. `link` and `linkDanger` are
 * text-link actions in a row ("Back up now", "Remove"); `destructive` confirms a destructive action.
 */
export type ButtonVariant =
  'primary' | 'secondary' | 'text' | 'link' | 'linkDanger' | 'destructive';

export interface ButtonProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  variant?: ButtonVariant;
  /** Share the row's width equally with the other block buttons (modal button row). */
  block?: boolean;
  /**
   * An icon alone: a `--size-control` square around one `Icon`. It needs an `aria-label` and a
   * `title` (its name and its tooltip, design-system/foundations.md › Icons).
   */
  icon?: boolean;
  /**
   * The action just succeeded: the button shows a check and this past-tense word ("Saved") in
   * place of its label for a moment (`useConfirmation`), then its label again. It is the only
   * visible confirmation (design-system/patterns/feedback.md); say it aloud with a `Status`.
   */
  confirmed?: string | null;
  /**
   * The action is running: a small spinner over the label, which stays (hidden) so the button keeps its
   * width; `aria-busy`, and its clicks are ignored. Never a status line beside it.
   */
  busy?: boolean;
  /**
   * The answer to what it started is still to come (README rule 24): its clicks are ignored from
   * the first moment, and it turns `busy` once the wait has run past --motion-busy-delay, never
   * before, so a quick answer flickers nothing. Never on a playback toggle, which always answers
   * (`usePictureBusy` shows a player's wait over its picture).
   */
  waiting?: boolean;
  /**
   * The box refused what the button asked (README rule 23: a refused save or delete): its error
   * ring, the reason on its tooltip and in its description, for --motion-save-failed
   * (`useSaveFailures`). Never a red line beside it.
   */
  saveFailure?: SaveFailure | null;
  /**
   * What it opens holds a value the box refused (a table cell's setting with an error): the same
   * danger ring as `saveFailure`, for as long as the refusal stands; the reason is read out
   * through the caller's `aria-describedby` (a button takes no `aria-invalid`).
   */
  invalid?: boolean;
  ref?: Ref<HTMLButtonElement>;
}

export function Button({
  variant = 'secondary',
  block = false,
  icon = false,
  type = 'button',
  className,
  confirmed = null,
  busy: busyNow = false,
  waiting = false,
  saveFailure = null,
  invalid = false,
  children,
  onClick,
  ...rest
}: ButtonProps) {
  const late = useBusyAfterDelay(waiting);
  const busy = busyNow || late.busy;
  const failed = saveFailureProps(saveFailure);
  return (
    <button
      type={type}
      className={cx(
        styles.button,
        styles[variant],
        block && styles.block,
        icon && styles.icon,
        confirmed !== null && styles.confirmed,
        busy && styles.busy,
        late.timer.className,
        (saveFailure || invalid) && styles.invalid,
        saveFailure && SAVE_FAILED_CLASS,
        className,
      )}
      aria-busy={busy || undefined}
      {...failed}
      onAnimationEnd={(event) => {
        late.timer.onAnimationEnd?.(event);
        failed.onAnimationEnd?.(event);
      }}
      onClick={(event) => {
        if (busy || waiting) {
          event.preventDefault();
          return;
        }
        onClick?.(event);
      }}
      {...rest}
    >
      {busy ? (
        <>
          <span className={styles.busyLabel} data-busy-label="">
            {children}
          </span>
          <span className={styles.spinner} data-spinner="" aria-hidden="true" />
        </>
      ) : confirmed === null ? (
        children
      ) : (
        <>
          <Icon icon={Check} size="sm" />
          {confirmed}
        </>
      )}
    </button>
  );
}

/** How long a button shows its confirmation: long enough to see, short enough to be gone. */
export const CONFIRMATION_MS = 2000;

/**
 * A button's moment of confirmation: `confirm('Saved')` after the action succeeded, and pass
 * `confirmed` to the button. It clears itself after CONFIRMATION_MS, and on `clear()` (an edit).
 */
export function useConfirmation(): {
  confirmed: string | null;
  confirm: (word: string) => void;
  clear: () => void;
} {
  const [confirmed, setConfirmed] = useState<string | null>(null);
  useEffect(() => {
    if (confirmed === null) return;
    const timer = setTimeout(() => {
      setConfirmed(null);
    }, CONFIRMATION_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [confirmed]);
  const clear = useCallback(() => {
    setConfirmed(null);
  }, []);
  return { confirmed, confirm: setConfirmed, clear };
}
