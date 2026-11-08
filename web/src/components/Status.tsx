import { useEffect, useRef } from 'react';

export interface StatusProps {
  /** The message, or null when there is nothing to say. The region stays mounted either way. */
  children: string | null;
  className?: string;
  /** `span` for a region inside running text or a heading, where a paragraph cannot stand. */
  as?: 'p' | 'span';
}

/**
 * A polite live region for short messages ("Saved", "3 cameras found"); never a loading text (README rule 24).
 *
 * A screen reader announces a live region when its text changes, and often not when
 * the region appears already filled. So the element is rendered empty and its text
 * is set after it is in the page; keep it mounted and pass null to clear it.
 */
export function Status({ children, className, as = 'p' }: StatusProps) {
  const region = useRef<HTMLParagraphElement & HTMLSpanElement>(null);

  useEffect(() => {
    if (region.current) region.current.textContent = children ?? '';
  }, [children]);

  const Element = as;
  return <Element ref={region} role="status" className={className} />;
}
