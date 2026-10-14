import { Contrast } from 'lucide-react';
import { applyThemeChoice, useTheme } from '../theme';
import { Icon } from './Icon';
import styles from './ThemeToggle.module.css';

/**
 * The light/dark switch at the right of the top bar. It flips the theme shown now and remembers
 * it in this browser; Settings › General can return it to following the system.
 */
export function ThemeToggle() {
  const { theme } = useTheme();
  const next = theme === 'dark' ? 'light' : 'dark';
  return (
    <button
      type="button"
      className={styles.toggle}
      aria-label="Dark theme"
      aria-pressed={theme === 'dark'}
      title={`Switch to the ${next} theme`}
      onClick={() => {
        applyThemeChoice(next);
      }}
    >
      <Icon icon={Contrast} />
    </button>
  );
}
