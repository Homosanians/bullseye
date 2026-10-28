import type { ReactNode } from 'react';
import { TopBar } from '../components/TopBar';
import { TopBarSlotsProvider, useTopBarSlotTargets } from '../components/TopBarSlots';

function Bar() {
  const slots = useTopBarSlotTargets();
  return <TopBar siteName="Site" {...slots} />;
}

/**
 * The shell's top bar and its slots, for tests that render one screen without the shell: Live
 * puts its header (View options, Full screen) there. The bar comes after the screen, so that the
 * container's first child is still the screen.
 */
export function WithTopBar({ children }: { children: ReactNode }) {
  return (
    <TopBarSlotsProvider>
      {children}
      <Bar />
    </TopBarSlotsProvider>
  );
}
