import { useEffect, useRef } from 'react';

export interface ErrorAlertProps {
  /** What went wrong, in one string, or null when nothing did. The region stays mounted either way. */
  children: string | null;
  className?: string;
}

/**
 * An alert for a failure the user must notice: announced, and given the keyboard focus so the
 * next Tab starts from the message. Like `Status`, the element is rendered empty and its text
 * is set after it is in the page, because a live region that appears filled is often not read.
 */
export function ErrorAlert({ children, className }: ErrorAlertProps) {
  const region = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const element = region.current;
    if (!element) return;
    element.textContent = children ?? '';
    if (children) element.focus();
  }, [children]);

  return <div ref={region} role="alert" tabIndex={-1} className={className} />;
}
