import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { MOCK_PLATE_READS } from '../../api/mockPhase1f';
import type { PlateRead } from '../../api/types';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { CheckboxTree } from '../../components/CheckboxTree';
import { SettingGroup, SettingNote } from '../../components/SettingRow';
import { DoDont } from '../../designSystem/DoDont';
import { keyframeHintOf } from '../cameraHints';
import { PlateReadRow } from './PlateReadRow';
import styles from './plates.module.css';

/*
 * The licence plates module's specimens on the design-system page (design-system/components.md ›
 * Plate reads, Add to list): drawn by its own code from the mock's made-up reads, found by the page
 * by file so the core names no module. Development-only words, as the page's own are: the i18n
 * ratchet leaves `modules/<id>/specimens.tsx` out by name.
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
  // All four: an older read (no format), an unknown-format one and a Russian one (generated text).
  return MOCK_PLATE_READS.map((read, index) => ({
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
    format: read.format ?? null,
    country: read.country ?? null,
  }));
}

const CAMERAS: Readonly<Record<string, string>> = { gate: 'Gate', dune: 'Dune' };

/** Words on a row in place of a drawn one: the Don't of a rule. */
function Said({ lines }: { lines: readonly string[] }) {
  return (
    <ul className={styles.reads}>
      {lines.map((line) => (
        <li key={line} className={styles.read}>
          {line}
        </li>
      ))}
    </ul>
  );
}

function ReadsSpecimen() {
  return (
    <div>
      <ul className={styles.reads} aria-label="Recent reads (specimen)">
        {specimenReads().map((read) => (
          <PlateReadRow
            key={read.id}
            read={read}
            cameraName={CAMERAS[read.camera] ?? read.camera}
            me={null}
            onAddToList={() => undefined}
          />
        ))}
      </ul>
      <DoDont
        good={{
          example: (
            <span className={styles.on}>
              <Badge tone="warning">Unsure</Badge>
              <span className={styles.meta}>Sure</span>
            </span>
          ),
          why: 'the confidence in a word: Unsure marked for a read below the confidence setting, Sure plain.',
        }}
        bad={{
          example: <Said lines={['ZZ1001 96 %', 'XQ5507 42 % (red)']} />,
          why: 'a percentage, and a colour that says what a word should (owner: words only).',
        }}
      />
      <DoDont
        good={{
          example: (
            <span className={styles.what}>
              <span className={styles.meta}>Russia</span>
              <span className={styles.meta}>Unknown format</span>
            </span>
          ),
          why: "the plate format in words on its own muted line: the country's name in the user's language, or Unknown format; nothing for a read stored before formats.",
        }}
        bad={{
          example: (
            <Said
              lines={[
                'X000XX00 (a flag), RU 88 %',
                'XQ5507 unknown 42 %',
                'Gate, 09:25 and Russia joined by a middle dot',
              ]}
            />
          ),
          why: 'a flag, a country code or a confidence percentage for the format, and a middle dot as a separator (owner: words only).',
        }}
      />
      <DoDont
        good={{
          example: (
            <span className={styles.on}>
              <Badge tone="neutral">Staff</Badge>
              <Button variant="link">Add to list</Button>
            </span>
          ),
          why: "a read's lists as neutral badges, and an administrator's Add to list as the row's link.",
        }}
        bad={{
          example: (
            <Said lines={['Staff (green chip), Blacklist (red chip), + (an icon without words)']} />
          ),
          why: 'a colour per list, and an unnamed icon for the action.',
        }}
      />
    </div>
  );
}

function AddToListSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <Said
            lines={[
              'List: Staff, or New list… with its name under it',
              '[Add] busy while the box answers; the dialog closes when it is done',
              'A new list made before a refused Add stays chosen: the next Add uses it',
            ]}
          />
        ),
        why: 'the one shared dialog (AddToListDialog), its save state on its button.',
      }}
      bad={{
        example: (
          <Said lines={['Added to Staff ✓ (a line under the form, the dialog left open)']} />
        ),
        why: 'a status line for a save (save state on the button).',
      }}
    />
  );
}

/** The keyframe hint (1f Task 1): under the cameras plates runs on, in the module's own words. */
function KeyframeHintSpecimen() {
  const { t } = useTranslation('core');
  const hint = keyframeHintOf('plates');
  const cameras = ['Gate', 'Yard', 'Dune'];
  const [checked, setChecked] = useState<ReadonlySet<string>>(() => new Set(['all', ...cameras]));
  const tree = (
    <CheckboxTree
      label="Cameras Licence plates runs on"
      tickParents
      mixedTicksAll
      items={[
        {
          id: 'all',
          label: 'All cameras',
          children: cameras.map((name) => ({ id: name, label: name })),
        },
      ]}
      checked={checked}
      onChange={setChecked}
    />
  );
  return (
    <DoDont
      good={{
        example: (
          <SettingGroup title="Cameras">
            {tree}
            {hint && <SettingNote>{hint.words(t, ['Gate (4 s)'])}</SettingNote>}
          </SettingGroup>
        ),
        why: 'one quiet line under the cameras, naming the ones whose keyframes are far apart and what to change.',
      }}
      bad={{
        example: (
          <SettingGroup title="Cameras">
            {tree}
            <Callout tone="danger">Gate: keyframe interval invalid.</Callout>
          </SettingGroup>
        ),
        why: 'an alarm for a camera that still works, with no figure and no fix.',
      }}
    />
  );
}

export const SPECIMENS: readonly Specimen[] = [
  {
    id: 'plate-reads',
    title: 'Plate reads',
    rule: "The Plates screen's Recent reads (1f Task 17): one row per read, never a wide table, so a phone never scrolls sideways. The plate's crop in its own 4 by 1 slot (StillImage aspect), the text as read in the mono face, the camera and the time, the plate format in words on its own muted line (the country's name in the user's language, Unknown format for a read that fits no enabled format, nothing for a read stored before formats; never a flag, a code or a percentage), how a search matched in words (Similar characters, One character off), the confidence in a word, the lists as neutral badges and the known vehicle's name. The row is a link that plays its moment from the box's lead-in.",
    draw: () => <ReadsSpecimen />,
  },
  {
    id: 'add-to-list',
    title: 'Add to list',
    rule: 'Anything a module reads (a plate now, a face in 1h) goes on a list through one dialog (AddToListDialog, web/src/components): the lists there are, or a new one by name. Add is busy until the box answers and the dialog closes on success; a refused name is said under its field, any other refusal marked on Add.',
    draw: () => <AddToListSpecimen />,
  },
  {
    id: 'keyframe-hint',
    title: 'Keyframe hint',
    rule: "Settings › Modules, a module's panel (1f Task 1, Task 19): a read comes about one keyframe gap after the frame, so under its Cameras plates names the ticked cameras whose main stream's keyframes are further apart than 2 s, with what to change. Its words are the module's (cameraHint.ts), found by the core through keyframeHintOf.",
    draw: () => <KeyframeHintSpecimen />,
  },
];
