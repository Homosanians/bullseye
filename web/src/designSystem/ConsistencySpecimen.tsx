import type { CSSProperties } from 'react';
import { TitleCount } from '../components/TitleCount';
import { DoDont } from './DoDont';

/*
 * The consistency pass of 2026-12-02 on the design-system page: a role's token, not an equal
 * literal (a hairline, a finger's target), and a zero count without a state colour. The first two
 * look the same on screen today; the Don't is the sheet's line, which a guard refuses
 * (designSystem.test.ts), because a literal drifts when its token changes.
 */

const CODE: CSSProperties = {
  fontFamily: 'var(--font-family-mono)',
  fontSize: 'var(--font-size-sm)',
  color: 'var(--color-text-secondary)',
};

const LINE: CSSProperties = {
  paddingTop: 'var(--space-2)',
  borderTop: 'var(--border-width) solid var(--color-border)',
  color: 'var(--color-text-secondary)',
};

function Sheet({ line }: { line: string }) {
  return (
    <div style={LINE}>
      <code style={CODE}>{line}</code>
    </div>
  );
}

export function HairlineSpecimen() {
  return (
    <DoDont
      good={{
        example: <Sheet line="border-top: var(--border-width) solid var(--color-border);" />,
        why: 'the hairline token: every divider stays one width if the hairline changes.',
      }}
      bad={{
        example: <Sheet line="border-top: 1px solid var(--color-border);" />,
        why: '1px written out: it looks the same today and drifts from the others tomorrow.',
      }}
    />
  );
}

export function TouchTargetSpecimen() {
  return (
    <DoDont
      good={{
        example: <Sheet line="min-height: var(--size-touch-target);" />,
        why: "a finger's target that is not a control takes --size-touch-target (44 px).",
      }}
      bad={{
        example: <Sheet line="min-height: 44px;" />,
        why: 'the size written out: README rule 10, never fix a height in px.',
      }}
    />
  );
}

const ROW: CSSProperties = {
  display: 'flex',
  justifyContent: 'space-between',
  gap: 'var(--space-4)',
  color: 'var(--color-text-secondary)',
};

function LabelRow({ label }: { label: string }) {
  return (
    <div style={ROW}>
      <span>{label}</span>
      <span style={{ color: 'var(--color-text-primary)' }}>5 fps</span>
    </div>
  );
}

export function LabelBudgetSpecimen() {
  return (
    <DoDont
      good={{
        example: <LabelRow label="Frame rate limit" />,
        why: 'three words name the setting; "at most" and its range live in its (i).',
      }}
      bad={{
        example: <LabelRow label="Frames a second, at most" />,
        why: 'a clause for a label: the row reads as a sentence and the column grows.',
      }}
    />
  );
}

const STATES: CSSProperties = {
  display: 'flex',
  gap: 'var(--space-6)',
  textAlign: 'center',
  color: 'var(--color-text-secondary)',
};

const COUNT: CSSProperties = {
  display: 'block',
  fontSize: 'var(--font-size-readout)',
  lineHeight: 'var(--line-height-readout)',
  fontWeight: 'var(--font-weight-bold)',
  fontVariantNumeric: 'tabular-nums',
  color: 'var(--color-text-primary)',
};

function States({ zeroColour }: { zeroColour?: string }) {
  return (
    <div style={STATES}>
      <span>
        <span style={{ ...COUNT, color: 'var(--color-text-danger)' }}>2</span>
        Needs attention
      </span>
      <span>
        <span style={zeroColour === undefined ? COUNT : { ...COUNT, color: zeroColour }}>0</span>
        With warnings
      </span>
    </div>
  );
}

export function ZeroCountSpecimen() {
  return (
    <DoDont
      good={{
        example: <States />,
        why: 'a state with cameras in it takes its colour; a zero is plain text.',
      }}
      bad={{
        example: <States zeroColour="var(--color-text-warning)" />,
        why: 'a zero in a status colour: it asks for attention that nothing needs.',
      }}
    />
  );
}

const HEADS: CSSProperties = {
  display: 'flex',
  flexWrap: 'wrap',
  gap: 'var(--space-6)',
  color: 'var(--color-text-primary)',
};

const DRAWN: CSSProperties = { fontWeight: 'var(--font-weight-bold)' };

const MUTED: CSSProperties = { color: 'var(--color-text-tertiary-small)' };

export function TitleCountSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <div style={HEADS}>
            <TitleCount title="Cameras" count={10} />
            <TitleCount title="Health" count={3} />
            <TitleCount title="Results" count="50+" />
          </div>
        ),
        why: 'one part: the title in bold, the count after it, regular, muted and tabular.',
      }}
      bad={{
        example: (
          <div style={HEADS}>
            <span style={DRAWN}>Cameras (10)</span>
            <span style={MUTED}>50+ results</span>
          </div>
        ),
        why: 'each screen its own count: brackets on one, the count first and in words on another.',
      }}
    />
  );
}

const SURFACE: CSSProperties = {
  display: 'inline-block',
  padding: 'var(--space-3) var(--space-4)',
  border: 'var(--border-width) solid var(--color-border)',
  background: 'var(--color-surface-raised)',
  color: 'var(--color-text-secondary)',
};

function Surface({ radius, label }: { radius: string; label: string }) {
  return <div style={{ ...SURFACE, borderRadius: radius }}>{label}</div>;
}

export function SurfaceRadiusSpecimen() {
  return (
    <DoDont
      good={{
        example: <Surface radius="var(--radius-card)" label="A card, modal or toast: 8 px" />,
        why: 'what groups or floats takes --radius-card, so every card in the app has the same corner.',
      }}
      bad={{
        example: <Surface radius="var(--radius-control)" label="A card with a control's 4 px" />,
        why: 'a card, modal or toast drawn with --radius-control: two kinds of card with two corners.',
      }}
    />
  );
}
