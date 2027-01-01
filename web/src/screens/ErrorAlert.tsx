import { useEffect, useRef } from 'react';

export interface ErrorAlertProps {
  /** What went wrong, in one string, or null when nothing did. The region stays mounted either way. */
  children: string | null;
  className?: string;
  /**
   * The answer may come while the person is at something else: a field they are in keeps the focus,
   * and a message that was there before does not take it again. It is announced all the same.
   */
  late?: boolean;
}

const FIELD = 'input, textarea, select, [contenteditable="true"]';

/**
 * An alert for a failure the user must notice: announced, and given the keyboard focus so the
 * next Tab starts from the message. Like `Status`, the element is rendered empty and its text
 * is set after it is in the page, because a live region that appears filled is often not read.
 */
export function ErrorAlert({ children, className, late = false }: ErrorAlertProps) {
  const region = useRef<HTMLDivElement>(null);
  const last = useRef<string | null>(null);

  useEffect(() => {
    const element = region.current;
    if (!element) return;
    element.textContent = children ?? '';
    if (!children) return;
    const known = late && (children === last.current || document.activeElement?.matches(FIELD));
    last.current = children;
    if (!known) element.focus();
  }, [children, late]);

  return <div ref={region} role="alert" tabIndex={-1} className={className} />;
}
