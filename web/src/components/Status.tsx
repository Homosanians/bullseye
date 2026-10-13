import { useEffect, useRef } from 'react';

export interface StatusProps {
  /** The message, or null when there is nothing to say. The region stays mounted either way. */
  children: string | null;
  className?: string;
}

/**
 * A polite live region for short progress messages ("Loading devices…").
 *
 * A screen reader announces a live region when its text changes, and often not when
 * the region appears already filled. So the element is rendered empty and its text
 * is set after it is in the page; keep it mounted and pass null to clear it.
 */
export function Status({ children, className }: StatusProps) {
  const region = useRef<HTMLParagraphElement>(null);

  useEffect(() => {
    if (region.current) region.current.textContent = children ?? '';
  }, [children]);

  return <p ref={region} role="status" className={className} />;
}
