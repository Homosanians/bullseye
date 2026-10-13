import type { LucideIcon } from 'lucide-react';
import { cx } from './cx';
import styles from './Icon.module.css';

export type IconSize = 'xs' | 'sm' | 'md' | 'rail';

interface IconProps {
  icon: LucideIcon;
  /** xs 12 px and sm 16 px inline marks, md 20 px (default), rail 24 px. */
  size?: IconSize;
  className?: string;
}

/**
 * A Lucide glyph (ISC License) drawn at the design system's stroke width.
 * Always decorative: the control around it carries the accessible name.
 */
export function Icon({ icon: Glyph, size = 'md', className }: IconProps) {
  return (
    <Glyph
      aria-hidden="true"
      focusable="false"
      className={cx(styles.icon, styles[size], className)}
    />
  );
}
