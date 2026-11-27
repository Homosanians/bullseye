import { House, Maximize, Monitor, SlidersHorizontal, TriangleAlert } from 'lucide-react';
import { Avatar } from '../components/Avatar';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { TopBar } from '../components/TopBar';
import { DoDont } from './DoDont';

/** One of the bar's icon buttons, drawn quiet as the bar's own are. */
function BarButton({ label, icon }: { label: string; icon: typeof House }) {
  return (
    <Button variant="text" icon aria-label={label} title={label}>
      <Icon icon={icon} size="sm" />
    </Button>
  );
}

/** The bar's own items: the mode, the camera warning and the theme. */
function Own() {
  return (
    <>
      <BarButton label="Home mode" icon={House} />
      <BarButton label="1 camera needs attention" icon={TriangleAlert} />
      <BarButton label="Theme: System" icon={Monitor} />
    </>
  );
}

/** What Live puts in the end slot: View options, then Full screen. */
function LiveEnd() {
  return (
    <>
      <BarButton label="View options" icon={SlidersHorizontal} />
      <BarButton label="Full screen" icon={Maximize} />
    </>
  );
}

/** The top bar's right end on a desktop (the avatar at the far right). */
export function TopBarOrderSpecimen() {
  return (
    <DoDont
      stacked
      good={{
        example: (
          <TopBar siteName="Home" account={<Avatar name="Admin" size="sm" />}>
            <Own />
            <LiveEnd />
          </TopBar>
        ),
        why: "the account last, at the bar's far right end, after the screen's View options and Full screen, as macOS puts it.",
      }}
      bad={{
        example: (
          <TopBar siteName="Home">
            <Own />
            <Avatar name="Admin" size="sm" />
            <LiveEnd />
          </TopBar>
        ),
        why: "the avatar in the middle, between the theme and the screen's controls: the account moves as screens fill the bar, and the far right end is not where people look for it.",
      }}
    />
  );
}
