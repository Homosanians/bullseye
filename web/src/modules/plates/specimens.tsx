import { HitMark } from '../../components/HitMark';
import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { MOCK_PLATE_READS } from '../../api/mockPhase1f';
import type { PlateRead, StaticPlace } from '../../api/types';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { CheckboxTree } from '../../components/CheckboxTree';
import { Collapsible } from '../../components/Collapsible';
import {
  SettingGroup,
  SettingNote,
  SettingRow,
  SettingSubheading,
} from '../../components/SettingRow';
import { DoDont } from '../../designSystem/DoDont';
import { formatDateTime } from '../../time/boxTime';
import { keyframeHintOf } from '../cameraHints';
import { PlacesPicture } from './PlacesPicture';
import { placeWords } from './placeWords';
import { PlateReadRow } from './PlateReadRow';
import { SEARCH_FILTERS } from './searchFilters';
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
    // The second as a search for "550" finds it: a part of the plate, marked (2026-11-17).
    match: index === 2 ? 'similar' : index === 1 ? 'part' : null,
    part: index === 1 ? { start: 2, length: 3 } : null,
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
            <span className={styles.what}>
              <span className={styles.plateText}>
                XQ<HitMark>550</HitMark>7
              </span>
              <span className={styles.meta}>Part of the plate</span>
            </span>
          ),
          why: 'the part a search found marked in the plate, the plate in its own colour and weight, and how it matched in words.',
        }}
        bad={{
          example: <Said lines={['XQ5507, Matched: 550 (in red, underlined)']} />,
          why: 'the part in another colour or underlined, or said again on a line of its own: the plate no longer reads as one.',
        }}
      />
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
              '[Add] busy while Bullseye answers; the dialog closes when it is done',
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

/** The Events page's Plate and List groups (1f Task 18), and a result's read. */
function SearchSpecimen() {
  const [text, setText] = useState('A12?BC45');
  const [lists, setLists] = useState<ReadonlySet<string>>(() => new Set(['list-staff']));
  const Plate = SEARCH_FILTERS.plate_text?.Filter;
  return (
    <DoDont
      good={{
        example: (
          <div className={styles.specimenColumn}>
            <Collapsible title="Event type">
              <span />
            </Collapsible>
            {Plate && (
              <Plate
                value={{ text }}
                onChange={(next) => {
                  setText(next.text ?? '');
                }}
              />
            )}
            <Collapsible title="List" description="A read on any of these" defaultOpen>
              <CheckboxTree
                label="List"
                items={[
                  { id: 'list-staff', label: 'Staff' },
                  { id: 'list-banned', label: 'Banned' },
                ]}
                checked={lists}
                onChange={setLists}
              />
            </Collapsible>
            <span className={styles.resultRead} data-place="card">
              <span className={styles.resultPlate}>QA2002</span>
              <span className={styles.resultFacts}>
                <span className={styles.meta}>Unknown format</span>
                <Badge tone="warning">Unsure</Badge>
              </span>
            </span>
          </div>
        ),
        why: "Plate and List after Event type, each its own group, only while plates are on; a result's read in words under its picture.",
      }}
      bad={{
        example: (
          <Said
            lines={[
              'Plate (greyed out): Turn plates on to search plates',
              'QA2002 71% on the picture, a flag for its country',
            ]}
          />
        ),
        why: "a module's group drawn while it is off, and a percentage or a flag for a read (owner: words only).",
      }}
    />
  );
}

/** A made-up camera picture for the places specimen: a dusk dune, a light strip where a clock would be. */
const PLACES_PICTURE = `data:image/svg+xml,${encodeURIComponent(
  '<svg xmlns="http://www.w3.org/2000/svg" width="320" height="180"><defs><linearGradient id="g" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#3a4a5c"/><stop offset="1" stop-color="#1c2229"/></linearGradient></defs><rect width="320" height="180" fill="url(#g)"/><path d="M0 180 L130 95 L190 95 L320 180 Z" fill="#2b3036"/><rect x="246" y="5" width="60" height="7" fill="#d8dde3"/><rect x="15" y="156" width="34" height="9" fill="#9aa4ae"/></svg>',
)}`;

/** The on-screen text places of one camera (plates precision, Task 5), as the Licence plates tab draws them. */
function PlacesSpecimen() {
  const { t } = useTranslation('core');
  const at = new Date(NOW - 3_600_000).toISOString();
  const place = (id: string, box: StaticPlace['box']): StaticPlace => ({
    id,
    camera: 'dune',
    cameraName: 'Dune',
    state: 'learned',
    box,
    firstSeenAt: at,
    lastSeenAt: at,
    learnedAt: at,
    blockedAt: null,
    tracks: 7,
  });
  const places = [
    place('clock', { x: 0.76, y: 0.02, width: 0.2, height: 0.05 }),
    place('sign', { x: 0.04, y: 0.86, width: 0.12, height: 0.06 }),
  ];
  return (
    <DoDont
      good={{
        example: (
          <SettingGroup title={t('plates.staticPlaces.title')} info={t('plates.staticPlaces.info')}>
            <SettingSubheading>
              {t('plates.staticPlaces.camera', { count: 2, camera: 'Dune' })}
            </SettingSubheading>
            <PlacesPicture
              src={PLACES_PICTURE}
              label={t('plates.staticPlaces.picture', { camera: 'Dune' })}
              places={places}
            />
            {places.map((one, index) => (
              <SettingRow
                key={one.id}
                label={placeWords(t, one.box)}
                labelFor="group"
                note={t('plates.staticPlaces.lastUsed', { time: formatDateTime(at) })}
              >
                <Button variant="secondary" busy={index === 1} disabled={index === 1}>
                  {t('plates.staticPlaces.forget')}
                </Button>
              </SettingRow>
            ))}
          </SettingGroup>
        ),
        why: 'each place where it is in words and outlined on the camera’s picture; the second Forget is running, busy on its own button.',
      }}
      bad={{
        example: (
          <SettingGroup title="On-screen text">
            <SettingRow label="Dune · x 0.76, y 0.02, w 0.20, h 0.05" labelFor="group">
              <span>
                <Button variant="secondary">Forget</Button> Forgetting…
              </span>
            </SettingRow>
          </SettingGroup>
        ),
        why: 'raw fractions nobody can place, a middle dot, and a status line beside the button instead of its busy state.',
      }}
    />
  );
}

export const SPECIMENS: readonly Specimen[] = [
  {
    id: 'plate-reads',
    title: 'Plate reads',
    rule: "The Plates screen's Recent reads (1f Task 17): one row per read, never a wide table, so a phone never scrolls sideways. The plate's crop in its own 4 by 1 slot (StillImage aspect), the text as read in the mono face, the camera and the time, the plate format in words on its own muted line (the country's name in the user's language, Unknown format for a read that fits no enabled format, nothing for a read stored before formats; never a flag, a code or a percentage), how a search matched in words (Similar characters, Near match, one character off, Part of the plate; a part, or a part one character off, marked in the plate with a tint, the text kept as it is), the confidence in a word, the lists as neutral badges and the known vehicle's name. The row is a link that plays its moment from Bullseye's lead-in.",
    draw: () => <ReadsSpecimen />,
  },
  {
    id: 'plate-search',
    title: "A module's search filters",
    rule: "The Events page (1f Task 18): a module that is on adds its groups under the core's in the filter column, found by file (searchFilters.tsx), in its own words. Plate asks a plate's text (? one character, * any run, similar characters alike, one character off without a wildcard, from three characters any plate holding it, and from four one character off: said in its (i)); List a read on any of the lists ticked. They are the filter conditions (text_match, list_match) in the search's words. A result shows the read (reads.tsx) in words: the plate, its format, the confidence word; the details add the lists and an administrator's Add to list. Nothing of a module is drawn or asked while it is off.",
    draw: () => <SearchSpecimen />,
  },
  {
    id: 'add-to-list',
    title: 'Add to list',
    rule: 'Anything a module reads (a plate now, a face in 1h) goes on a list through one dialog (AddToListDialog, web/src/components): the lists there are, or a new one by name. Add is busy until Bullseye answers and the dialog closes on success; a refused name is said under its field, any other refusal marked on Add.',
    draw: () => <AddToListSpecimen />,
  },
  {
    id: 'on-screen-text-places',
    title: 'On-screen text places',
    rule: "Settings › Intelligence › Licence plates, after its settings (plates precision, Task 5): the module's own panel (modulePanel.tsx, found by the core through ModulePanelSlot), for administrators, while plates are on, and nothing at all while no place is learned. One sub-heading per camera, Ignored as on-screen text: 2 places, Dune; the camera's snapshot small with an outline over each place (PlacesPicture), left out when there is no picture; then each place a SettingRow whose label says where it lies in words (Top right, about 20% wide) and whose control is a secondary Forget. Forget is busy on its button and the row leaves on success; a refusal marks the button. What Forget does is in the card's (i).",
    draw: () => <PlacesSpecimen />,
  },
  {
    id: 'keyframe-hint',
    title: 'Keyframe hint',
    rule: "Settings › Modules, a module's panel (1f Task 1, Task 19): a read comes about one keyframe gap after the frame, so under its Cameras plates names the ticked cameras whose main stream's keyframes are further apart than 2 s, with what to change. Its words are the module's (cameraHint.ts), found by the core through keyframeHintOf.",
    draw: () => <KeyframeHintSpecimen />,
  },
];
