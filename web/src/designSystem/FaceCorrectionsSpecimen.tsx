import { Info } from 'lucide-react';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { InfoTip } from '../components/InfoTip';
import { MenuButton } from '../components/MenuButton';
import { FacePicture } from '../modules/faces/parts';
import people from '../modules/faces/people.module.css';
import picker from '../modules/faces/whoIsThis.module.css';
import { DoDont } from './DoDont';

const noop = () => undefined;
const MENU = [
  { value: 'not', label: 'Not Person A' },
  { value: 'move', label: 'Move to…' },
];

/** A tile of Seen N times, its (i) and "⋯" on the words line (the rule) or over the face (the Don't). */
function Tile({ why, over }: { why: string | null; over: boolean }) {
  const foot = (why === null ? 0 : 1) + 1;
  const tip =
    why === null ? null : (
      <InfoTip about={why} buttonLabel="Why not a sample" placement="bottom">
        {why}
      </InfoTip>
    );
  const menu = (
    <MenuButton
      rowAction
      label="More for this sighting"
      menuLabel="More for this sighting"
      align="end"
      options={MENU}
      onChoose={noop}
    />
  );
  return (
    <li className={people.tileItem} data-foot={over ? undefined : foot}>
      <span className={people.tile}>
        <FacePicture url={null} who="Face on Gate" when="Today 09:41" />
        <span className={people.tileWords}>
          <span className={people.tileCamera}>Gate</span>
          <span className={people.muted}>09:41</span>
        </span>
      </span>
      {over ? (
        <>
          {why !== null && (
            <span
              style={{
                position: 'absolute',
                top: 'var(--space-1)',
                left: 'var(--space-1)',
                display: 'inline-flex',
                padding: 'var(--space-1)',
                borderRadius: 'var(--radius-control)',
                background: 'var(--color-accent)',
                color: 'var(--color-text-on-accent)',
              }}
            >
              <Icon icon={Info} size="sm" />
            </span>
          )}
          <span
            style={{
              position: 'absolute',
              top: 'var(--space-1)',
              right: 'var(--space-1)',
              borderRadius: 'var(--radius-control)',
              background: 'var(--color-surface-raised)',
            }}
          >
            {menu}
          </span>
        </>
      ) : (
        <span className={people.tileFoot}>
          {tip}
          {menu}
        </span>
      )}
    </li>
  );
}

function Grid({ over }: { over: boolean }) {
  return (
    <ul className={people.foundGrid} aria-label="Too small or unclear" style={{ maxWidth: 260 }}>
      <Tile why="Too small: 70 px, needs 80" over={over} />
      <Tile why="Turned away" over={over} />
    </ul>
  );
}

/** Seen N times: the (i) and the "⋯" of a tile sit under the face, never over it. */
export function FaceTileSpecimen() {
  return (
    <DoDont
      good={{
        example: <Grid over={false} />,
        why: 'the (i) and the "⋯" end the words line under the face: what they open drops below the tile, and the face stays whole.',
      }}
      bad={{
        example: <Grid over />,
        why: 'the "⋯" at the face\'s corner opens its menu over the tile, and the (i) is a boxed blue square instead of the app\'s info icon.',
      }}
    />
  );
}

/** "Add to X?" for a face Bullseye would refuse as a sample: Add off, with why. */
function Confirm({ refused }: { refused: boolean }) {
  return (
    <div className={picker.picker} style={{ maxWidth: 320 }}>
      <p className={picker.ask}>Add to Person B?</p>
      <p className={picker.hint}>Also removes it from Person A&rsquo;s samples</p>
      {refused ? (
        <p className={picker.hint}>Too small: 70 px, needs 80</p>
      ) : (
        <p className={picker.hint} role="alert">
          Not added. This face is too small to be a sample.
        </p>
      )}
      <div className={picker.answers}>
        <Button onClick={noop}>Back</Button>
        <Button variant="primary" disabled={refused} onClick={noop}>
          Add
        </Button>
      </div>
    </div>
  );
}

/** An Add the server would refuse is never offered: it is off, and the picker says why first. */
export function RefusedAddSpecimen() {
  return (
    <DoDont
      good={{
        example: <Confirm refused />,
        why: "Bullseye said the face cannot be a sample (the sighting's own check): Add is off and the reason is there before any press.",
      }}
      bad={{
        example: <Confirm refused={false} />,
        why: 'Add offered on a face Bullseye refuses, so the press only brings back a refusal.',
      }}
    />
  );
}
