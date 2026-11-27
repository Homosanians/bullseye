import { Contrast } from 'lucide-react';
import { useState } from 'react';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { ThemeToggle } from '../components/ThemeToggle';
import { DoDont } from './DoDont';

/** The old one-press switch, drawn for the Don't: it flips a pretend theme, never the page's. */
function OldFlip() {
  const [dark, setDark] = useState(false);
  return (
    <Button
      variant="text"
      icon
      aria-label="Dark theme"
      aria-pressed={dark}
      title={`Switch to the ${dark ? 'light' : 'dark'} theme`}
      onClick={() => {
        setDark((was) => !was);
      }}
    >
      <Icon icon={Contrast} />
    </Button>
  );
}

/** The top bar's theme: a menu of System, Light and Dark. */
export function ThemeMenuSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <span style={{ display: 'flex', justifyContent: 'flex-end', minHeight: 140 }}>
            <ThemeToggle />
          </span>
        ),
        why: 'a menu of System, Light and Dark, the choice checked and drawn as the icon (a monitor, a sun, a moon); the same choice as Settings › General › Theme, so System is a press away. It changes this page too.',
      }}
      bad={{
        example: (
          <span style={{ display: 'flex', justifyContent: 'flex-end', minHeight: 140 }}>
            <OldFlip />
          </span>
        ),
        why: 'a one-press flip between light and dark: the first press throws System away, and only Settings can bring it back.',
      }}
    />
  );
}
