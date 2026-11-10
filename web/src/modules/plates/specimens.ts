import { createElement as h, type ReactNode } from 'react';
import type { PlateRead } from '../../api/types';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { DoDont } from '../../designSystem/DoDont';
import { MOCK_PLATE_READS } from '../../api/mockPhase1f';
import { PlateReadRow } from './PlateReadRow';
import styles from './plates.module.css';

/*
 * The licence plates module's specimens on the design-system page (design-system/components.md ›
 * Plate reads, Add to list): drawn by its own code from the mock's made-up reads, found by the page
 * by file so the core names no module. A `.ts` of `createElement`, as the page's own specimens are
 * development-only words.
 */

/** A specimen block of the design-system page: its anchor, title, rule and drawing. */
export interface Specimen {
  id: string;
  title: string;
  rule: string;
  draw: () => ReactNode;
}

const NOW = Date.parse('2026-11-10T09:30:00Z');

/** The mock's made-up reads as the reads list draws them. */
function specimenReads(): PlateRead[] {
  return MOCK_PLATE_READS.slice(0, 3).map((read, index) => ({
    id: read.id,
    objectId: `object-${read.id}`,
    camera: read.camera,
    at: new Date(NOW - read.minutesAgo * 60_000).toISOString(),
    text: read.text,
    confidence: read.confidence,
    lists: index === 0 ? [{ id: 'list-staff', name: 'Staff' }] : [],
    vehicle: index === 0 ? { id: 'vehicle-van', name: 'Grey van' } : null,
    cropUrl: `api/v1/plates/reads/${read.id}/crop`,
    contextUrl: `api/v1/plates/reads/${read.id}/context`,
    cropKept: true,
    low: read.low,
    match: index === 2 ? 'similar' : null,
  }));
}

const CAMERAS: Readonly<Record<string, string>> = { gate: 'Gate', dune: 'Dune' };

/** Words on a row in place of a drawn one: the Don't of a rule. */
const said = (...lines: string[]) =>
  h(
    'ul',
    { className: styles.reads },
    lines.map((line) => h('li', { key: line, className: styles.read }, line)),
  );

function ReadsSpecimen() {
  const reads = specimenReads();
  return h(
    'div',
    null,
    h(
      'ul',
      { className: styles.reads, 'aria-label': 'Recent reads (specimen)' },
      reads.map((read) =>
        h(PlateReadRow, {
          key: read.id,
          read,
          cameraName: CAMERAS[read.camera] ?? read.camera,
          me: null,
          onAddToList: () => undefined,
        }),
      ),
    ),
    h(DoDont, {
      good: {
        example: h(
          'span',
          { className: styles.on },
          h(Badge, { tone: 'warning', children: 'Unsure' }),
          h('span', { className: styles.meta }, 'Sure'),
        ),
        why: 'the confidence in a word: Unsure marked for a read below the confidence setting, Sure plain.',
      },
      bad: {
        example: said('ZZ1001 96 %', 'XQ5507 42 % (red)'),
        why: 'a percentage, and a colour that says what a word should (owner: words only).',
      },
    }),
    h(DoDont, {
      good: {
        example: h(
          'span',
          { className: styles.on },
          h(Badge, { tone: 'neutral', children: 'Staff' }),
          h(Button, { variant: 'link' }, 'Add to list'),
        ),
        why: "a read's lists as neutral badges, and an administrator's Add to list as the row's link.",
      },
      bad: {
        example: said('Staff (green chip), Blacklist (red chip), + (an icon without words)'),
        why: 'a colour per list, and an unnamed icon for the action.',
      },
    }),
  );
}

function AddToListSpecimen() {
  return h(DoDont, {
    good: {
      example: said(
        'List: Staff, or New list… with its name under it',
        '[Add] busy while the box answers; the dialog closes when it is done',
      ),
      why: 'the one shared dialog (AddToListDialog), its save state on its button.',
    },
    bad: {
      example: said('Added to Staff ✓ (a line under the form, the dialog left open)'),
      why: 'a status line for a save (save state on the button).',
    },
  });
}

export const SPECIMENS: readonly Specimen[] = [
  {
    id: 'plate-reads',
    title: 'Plate reads',
    rule: "The Plates screen's Recent reads (1f Task 17): one row per read, never a wide table, so a phone never scrolls sideways. The plate's crop in its own 4 by 1 slot (StillImage aspect), the text as read in the mono face, the camera and the time, how a search matched in words (Similar characters, One character off), the confidence in a word, the lists as neutral badges and the known vehicle's name. The row is a link that plays its moment from the box's lead-in.",
    draw: () => h(ReadsSpecimen),
  },
  {
    id: 'add-to-list',
    title: 'Add to list',
    rule: 'Anything a module reads (a plate now, a face in 1h) goes on a list through one dialog (AddToListDialog, web/src/components): the lists there are, or a new one by name. Add is busy until the box answers and the dialog closes on success; a refused name is said under its field, any other refusal marked on Add.',
    draw: () => h(AddToListSpecimen),
  },
];
