import { Check, Copy, TextSelect } from 'lucide-react';
import { useEffect, useState, type ReactNode, type RefObject } from 'react';
import { Button, CONFIRMATION_MS, type ButtonVariant } from './Button';
import { cx } from './cx';
import { Icon } from './Icon';
import { Status } from './Status';
import styles from './CopyButton.module.css';

/**
 * How a copy ended. `copied`: the text is on the clipboard. `select`: there is no clipboard (a page
 * on plain HTTP) and the browser would not copy either, so the shown text is selected for the
 * person to copy. `failed`: the same, with no shown text to select.
 */
export type CopyResult = 'copied' | 'select' | 'failed';

/** What the control says for a moment after a press, and what the live region says aloud. */
export const COPY_WORDS: Readonly<Record<CopyResult, string>> = {
  copied: 'Copied',
  select: 'Select and copy',
  failed: 'Not copied',
};

function select(target: HTMLElement) {
  if (target instanceof HTMLInputElement || target instanceof HTMLTextAreaElement) {
    target.focus();
    target.select();
    return;
  }
  const range = document.createRange();
  range.selectNodeContents(target);
  const selection = window.getSelection();
  selection?.removeAllRanges();
  selection?.addRange(range);
}

function execCopy(): boolean {
  try {
    // The only way to copy where the page has no clipboard (plain HTTP).
    // eslint-disable-next-line @typescript-eslint/no-deprecated
    return document.execCommand('copy');
  } catch {
    return false;
  }
}

/**
 * Puts the text on the clipboard. Without a clipboard it selects `target` (an input, or any
 * element's text), or a hidden copy of the text when there is none, and asks the browser to copy
 * the selection; a target stays selected, so that the person can copy it by hand.
 */
export async function copyText(text: string, target?: HTMLElement | null): Promise<CopyResult> {
  try {
    // eslint-disable-next-line @typescript-eslint/no-unnecessary-condition
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(text);
      return 'copied';
    }
  } catch {
    // Refused, or no clipboard: select and copy below.
  }
  if (target) {
    select(target);
    return execCopy() ? 'copied' : 'select';
  }
  const back = document.activeElement instanceof HTMLElement ? document.activeElement : null;
  const scratch = document.createElement('textarea');
  scratch.value = text;
  scratch.readOnly = true;
  scratch.className = 'sr-only';
  document.body.append(scratch);
  scratch.select();
  const copied = execCopy();
  scratch.remove();
  back?.focus();
  return copied ? 'copied' : 'failed';
}

/**
 * A copy action's state: `copy()` copies, and `result` holds how it ended for CONFIRMATION_MS
 * (the moment a button shows "✓ Saved", patterns/feedback.md), then goes back to null.
 */
export function useCopy(
  text: string | (() => string),
  target?: RefObject<HTMLElement | null>,
): { result: CopyResult | null; copy: () => Promise<CopyResult> } {
  const [result, setResult] = useState<CopyResult | null>(null);
  const [press, setPress] = useState(0);
  useEffect(() => {
    if (result === null) return undefined;
    const timer = setTimeout(() => {
      setResult(null);
    }, CONFIRMATION_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [result, press]);
  async function copy() {
    const ended = await copyText(typeof text === 'function' ? text() : text, target?.current);
    setResult(ended);
    // A second press inside the moment starts the moment again.
    setPress((count) => count + 1);
    return ended;
  }
  return { result, copy };
}

/**
 * The faces of a copy control, stacked in one cell: at rest its own content, then a check and
 * "Copied". The cell is as wide as the wider face, so nothing moves when they swap. "Select and
 * copy" (no clipboard, rare) is drawn only when it happens, and may widen the control.
 * The resting face is only made transparent, so it still names the control.
 */
export function CopyFace({
  result,
  children,
  icon = false,
}: {
  result: CopyResult | null;
  /** The resting face: "Copy", a copy icon, a person's name. */
  children: ReactNode;
  /** An icon control: the faces are icons (a check, a text selection), never words. */
  icon?: boolean;
}) {
  const word = result === null ? null : COPY_WORDS[result];
  const done = (
    <span
      className={cx(styles.copyFace, result === 'copied' ? styles.copyShown : styles.copyHidden)}
      aria-hidden="true"
    >
      <Icon icon={Check} size={icon ? 'md' : 'sm'} />
      {!icon && COPY_WORDS.copied}
    </span>
  );
  const other =
    result === 'select' || result === 'failed' ? (
      <span className={cx(styles.copyFace, styles.copyShown)} aria-hidden="true">
        {icon ? <Icon icon={TextSelect} /> : word}
      </span>
    ) : null;
  return (
    <span className={styles.copyFaces}>
      <span className={cx(styles.copyFace, result !== null && styles.copyRestHidden)}>
        {children}
      </span>
      {done}
      {other}
    </span>
  );
}

export interface CopyButtonProps {
  /** What goes on the clipboard; a function is read at the press. */
  text: string | (() => string);
  /** The shown text to select when there is no clipboard: the field or the element that holds it. */
  target?: RefObject<HTMLElement | null>;
  /** The visible word at rest. */
  label?: string;
  /** The button's name read aloud, when "Copy" alone does not say what: "Copy invite link". */
  'aria-label'?: string;
  variant?: ButtonVariant;
  /** A copy icon alone (`Button icon`); it turns into a check for the moment. */
  icon?: boolean;
  className?: string;
  /** The text is on the clipboard. Not called when the browser would not copy and the person has to. */
  onCopied?: () => void;
}

/**
 * The one copy button (shown "for few moments in the button itself"). On a press
 * it copies, and its content turns into a check and "Copied" for CONFIRMATION_MS at the same width,
 * then back; a polite live region says it. Without a clipboard it selects `target` and says
 * "Select and copy" in the same place.
 */
export function CopyButton({
  text,
  target,
  label = 'Copy',
  'aria-label': name,
  variant = 'secondary',
  icon = false,
  className,
  onCopied,
}: CopyButtonProps) {
  const { result, copy } = useCopy(text, target);
  const spoken = result === null ? null : COPY_WORDS[result];
  return (
    <>
      <Button
        variant={variant}
        icon={icon}
        className={className}
        aria-label={name ?? label}
        title={icon ? (result === 'select' ? COPY_WORDS.select : label) : undefined}
        onClick={() => {
          void copy().then((ended) => {
            if (ended === 'copied') onCopied?.();
          });
        }}
      >
        <CopyFace result={result} icon={icon}>
          {icon ? <Icon icon={Copy} /> : label}
        </CopyFace>
      </Button>
      <Status as="span" className="sr-only">
        {spoken}
      </Status>
    </>
  );
}
