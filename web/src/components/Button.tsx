import type { ButtonHTMLAttributes, Ref } from 'react';
import { cx } from './cx';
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
  ref?: Ref<HTMLButtonElement>;
}

export function Button({
  variant = 'secondary',
  block = false,
  type = 'button',
  className,
  ...rest
}: ButtonProps) {
  return (
    <button
      type={type}
      className={cx(styles.button, styles[variant], block && styles.block, className)}
      {...rest}
    />
  );
}
