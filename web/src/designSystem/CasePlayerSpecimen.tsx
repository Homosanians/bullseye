import {
  ChevronLeft,
  ChevronRight,
  Download,
  FolderPlus,
  ListVideo,
  SquareArrowOutUpRight,
} from 'lucide-react';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import player from '../screens/search/search.module.css';
import { DoDont } from './DoDont';

const noop = () => undefined;

function HeaderButton({ label, tip, icon }: { label: string; tip: string; icon: typeof Download }) {
  return (
    <button
      type="button"
      className={player.playerButton}
      aria-label={label}
      title={tip}
      onClick={noop}
    >
      <Icon icon={icon} />
    </button>
  );
}

/** The case player's title bar as `ClipPlayer` draws it: its own classes, so the specimen is the real look. */
function Header({ title, fromEvent }: { title: string; fromEvent: boolean }) {
  return (
    <div className={player.playerPaneHead}>
      <h3 className={player.playerPaneTitle} title={title}>
        {title}
      </h3>
      <div className={player.playerHeader} role="group" aria-label="Clip actions">
        <HeaderButton label="Previous clip" tip="Previous clip ([)" icon={ChevronLeft} />
        <HeaderButton label="Next clip" tip="Next clip (])" icon={ChevronRight} />
        <HeaderButton label="Download clip" tip="Download the clip as MP4" icon={Download} />
        <HeaderButton label="Add to case" tip="Add to case" icon={FolderPlus} />
        {fromEvent && (
          <a
            className={player.playerButton}
            href="#case-player"
            aria-label="Open event"
            title="Open the event this clip was added from"
          >
            <Icon icon={ListVideo} />
          </a>
        )}
        <a
          className={player.playerButton}
          href="#case-player"
          aria-label="Open in timeline"
          title="Open in the full timeline here"
        >
          <Icon icon={SquareArrowOutUpRight} />
        </a>
      </div>
    </div>
  );
}

/** Open event as anything but the header's icon button: disabled on a time range, a text button under the picture. */
function WrongHeader() {
  return (
    <div className={player.player}>
      <div className={player.playerPaneHead}>
        <h3 className={player.playerPaneTitle} title="Gate">
          Gate
        </h3>
        <div className={player.playerHeader}>
          <HeaderButton label="Previous clip" tip="Previous clip ([)" icon={ChevronLeft} />
          <HeaderButton label="Next clip" tip="Next clip (])" icon={ChevronRight} />
          <HeaderButton label="Download clip" tip="Download the clip as MP4" icon={Download} />
          <span className={player.playerTip} title="This clip has no event">
            <button type="button" className={player.playerButton} aria-label="Open event" disabled>
              <Icon icon={ListVideo} />
            </button>
          </span>
        </div>
      </div>
      <div className={player.playerVideo} />
      <Button onClick={noop}>Open event</Button>
    </div>
  );
}

export function CasePlayerSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <>
            <div className={player.player}>
              <Header title="Shed" fromEvent />
              <div className={player.playerVideo} />
            </div>
            <div className={player.player}>
              <Header title="Gate" fromEvent={false} />
              <div className={player.playerVideo} />
            </div>
          </>
        ),
        why: "a clip added from an event has Open event among the header's icon buttons, after Add to case, to the event's details and Find similar on the Events page; a clip of a time range has no event, so no Open event.",
      }}
      bad={{
        example: <WrongHeader />,
        why: 'a disabled Open event on a clip that has no event, and a second, text Open event under the picture: two looks for one action, one of which can never be used. Nor is an event guessed from the camera and an overlapping time.',
      }}
    />
  );
}
