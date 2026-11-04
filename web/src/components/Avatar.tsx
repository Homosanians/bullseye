import styles from './Avatar.module.css';

/** The first letters of the first two words of a name: "Ann Lee" is "AL". */
export function initials(name: string): string {
  const letters = name
    .trim()
    .split(/\s+/)
    .slice(0, 2)
    .map((word) => Array.from(word)[0] ?? '');
  return letters.join('').toUpperCase();
}

export interface AvatarProps {
  name: string;
  /** `sm` 24 px (the top bar), `md` 28 px (a table row). */
  size?: 'sm' | 'md';
}

/**
 * A user's round avatar: their initials on the accent's subtle surface. One element wherever a user
 * is shown (the top bar's account button, the Users table); decorative, the words around it name the user.
 */
export function Avatar({ name, size = 'md' }: AvatarProps) {
  return (
    <span className={styles.userAvatar} data-size={size} aria-hidden="true" data-avatar="">
      {initials(name)}
    </span>
  );
}
