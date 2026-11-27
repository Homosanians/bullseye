import { Monitor, Moon, Sun, type LucideIcon } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { applyThemeChoice, useTheme, type ThemeChoice } from '../theme';
import { MenuButton } from './MenuButton';

/** The icon of each choice: the button shows the one in force. */
const ICONS: Record<ThemeChoice, LucideIcon> = { system: Monitor, light: Sun, dark: Moon };

function isChoice(value: string): value is ThemeChoice {
  return value === 'system' || value === 'light' || value === 'dark';
}

/**
 * The theme at the right of the top bar (and in the phone's More): a menu of System, Light and
 * Dark, the choice in force checked and drawn as the button's icon (a monitor, a sun, a moon). It
 * is the same choice as Settings › General › Theme, remembered in this browser; one press never
 * drops System, as a light and dark flip would.
 */
export function ThemeToggle() {
  const { t } = useTranslation('core');
  const { choice } = useTheme();
  const names: Record<ThemeChoice, string> = {
    system: t('themeMenu.system'),
    light: t('themeMenu.light'),
    dark: t('themeMenu.dark'),
  };
  return (
    <MenuButton
      quiet
      label={t('themeMenu.button', { choice: names[choice] })}
      menuLabel={t('themeMenu.menu')}
      icon={ICONS[choice]}
      value={choice}
      options={(['system', 'light', 'dark'] as const).map((value) => ({
        value,
        label: names[value],
      }))}
      onChoose={(value) => {
        if (isChoice(value)) applyThemeChoice(value);
      }}
    />
  );
}
