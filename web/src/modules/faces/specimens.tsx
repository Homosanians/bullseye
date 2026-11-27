import { useState, type ReactNode } from 'react';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { Card } from '../../components/Card';
import { DurationField, formatDuration } from '../../components/DurationField';
import { NumberField } from '../../components/NumberField';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import { CheckboxTree } from '../../components/CheckboxTree';
import { SettingGroup, SettingNote, SettingRow } from '../../components/SettingRow';
import { DoDont } from '../../designSystem/DoDont';
import styles from './faces.module.css';

/*
 * Face recognition's specimens on the design-system page (design-system/patterns/settings.md › A
 * module's one of a few is a choice), found by file so the core names no module. Development-only
 * words, as the page's own are.
 */

/** A specimen block of the design-system page: its anchor, title, rule and drawing. */
export interface Specimen {
  id: string;
  title: string;
  rule: string;
  draw: () => ReactNode;
}

const TIERS = [
  { value: 'auto', label: 'Automatic' },
  { value: 'on', label: 'On' },
  { value: 'off', label: 'Off' },
] as const;

type Tier = (typeof TIERS)[number]['value'];

function VectorDays() {
  const [days, setDays] = useState('14');
  return (
    <SettingRow label="Keep face vectors of unknown people for">
      <NumberField
        label="Keep face vectors of unknown people for"
        hideLabel
        value={days}
        onChange={setDays}
        unit="days"
      />
    </SettingRow>
  );
}

function ChoiceSpecimen() {
  const [tier, setTier] = useState<Tier>('auto');
  const [picked, setPicked] = useState<string>('auto');
  return (
    <DoDont
      good={{
        example: (
          <SettingGroup title="Settings">
            <SettingRow
              kind="choice"
              summary={TIERS.find((option) => option.value === tier)?.label ?? ''}
              label="Middle tier"
            >
              <SegmentedControl
                label="Middle tier"
                options={TIERS}
                value={tier}
                onChange={setTier}
              />
            </SettingRow>
            <VectorDays />
          </SettingGroup>
        ),
        why: "a module's setting of two to four values is its field spec's `choice`, drawn by the slot as ChoiceSetting's segmented capsule, every value in sight.",
      }}
      bad={{
        example: (
          <SettingGroup title="Settings">
            <SettingRow
              kind="choice"
              summary={TIERS.find((option) => option.value === picked)?.label ?? ''}
              label="Middle tier"
            >
              <Select
                label="Middle tier"
                hideLabel
                options={TIERS}
                value={picked}
                onChange={(event) => {
                  setPicked(event.target.value);
                }}
              />
            </SettingRow>
            <VectorDays />
          </SettingGroup>
        ),
        why: 'a Select for three short values, or a custom row of the module’s own: the values hide behind a press and the row looks unlike every other choice.',
      }}
    />
  );
}

/** The match threshold's row with a proposal: its note says it, Accept beside it, busy on itself. */
function ThresholdSpecimen({ broken }: { broken: boolean }) {
  const [value, setValue] = useState('28');
  const [accepted, setAccepted] = useState(false);
  const note = accepted ? (
    <span>Calibrated on 27/11/2026</span>
  ) : (
    <>
      <span>Not calibrated yet</span>
      <span>Raise to 35% suggested</span>
    </>
  );
  const action = accepted ? undefined : (
    <Button
      variant="text"
      onClick={() => {
        setValue('35');
        setAccepted(true);
      }}
    >
      Accept 35%
    </Button>
  );
  return (
    <SettingGroup title="Settings">
      <SettingRow
        label="Match threshold"
        note={broken ? undefined : note}
        noteAction={broken ? undefined : action}
      >
        <NumberField label="Match threshold" hideLabel value={value} onChange={setValue} unit="%" />
      </SettingRow>
      {broken && (
        <>
          <SettingNote>Not calibrated yet. The calibration proposes 35%.</SettingNote>
          <Button
            onClick={() => {
              setValue('35');
              setAccepted(true);
            }}
          >
            Use calibration
          </Button>
          {accepted && <SettingNote>Threshold accepted.</SettingNote>}
        </>
      )}
    </SettingGroup>
  );
}

/**
 * "Merge into…" as its dialog draws it (1h Task 16b), inline: the other people told apart by their
 * samples, both named and what happens, and Merge carrying its own wait.
 */
function MergeSpecimen({ broken }: { broken: boolean }) {
  const [picked, setPicked] = useState('a1');
  const [busy, setBusy] = useState(false);
  const [said, setSaid] = useState(false);
  const options = broken
    ? [
        { value: 'a1', label: 'Person A' },
        { value: 'a2', label: 'Person A' },
      ]
    : [
        { value: 'a1', label: 'Person A, 12 samples' },
        { value: 'a2', label: 'Person B, 3 samples' },
      ];
  return (
    <div style={{ display: 'grid', gap: 'var(--space-row)', maxWidth: '360px' }}>
      <strong>Merge Person A into…</strong>
      <Select
        label="Person"
        options={options}
        value={picked}
        onChange={(event) => {
          setPicked(event.target.value);
        }}
      />
      <p style={{ margin: 0, color: 'var(--color-text-secondary)' }}>
        {broken
          ? 'Are you sure?'
          : 'Person A with 9 samples goes into Person A with 12 samples, who keeps their own name. Person A gets the samples of both, a place on every list either was on, and the sightings, reviews and saved filters of Person A. A person keeps at most 20 samples, so the 1 of the lowest quality is dropped. This cannot be undone.'}
      </p>
      <span style={{ display: 'flex', gap: 'var(--space-3)' }}>
        <Button block>Cancel</Button>
        <Button
          block
          variant="destructive"
          busy={!broken && busy}
          onClick={() => {
            if (broken) {
              setSaid(true);
              return;
            }
            setBusy(true);
            window.setTimeout(() => {
              setBusy(false);
            }, 1200);
          }}
        >
          Merge
        </Button>
      </span>
      {broken && said && <SettingNote>Merged.</SettingNote>}
    </div>
  );
}

/** A person's card as the People tab draws it: samples side by side, each with its own Remove. */
function PersonSpecimen({ broken }: { broken: boolean }) {
  const [samples, setSamples] = useState(['s1', 's2', 's3']);
  const [said, setSaid] = useState(false);
  return (
    <Card
      title="Person A"
      action={
        <span style={{ display: 'inline-flex', gap: 'var(--space-3)' }}>
          <Button variant="link">Rename</Button>
          <Button variant="link">Merge into…</Button>
          <Button variant="link">Delete</Button>
        </span>
      }
    >
      <p style={{ display: 'flex', gap: 'var(--space-3)', margin: 0 }}>
        <span>{samples.length} samples</span>
        <Badge tone="neutral">Staff</Badge>
      </p>
      <ul
        aria-label="Samples of Person A"
        style={{
          display: 'grid',
          gridTemplateColumns: 'repeat(auto-fill, minmax(72px, 1fr))',
          gap: 'var(--space-2)',
          margin: 'var(--space-2) 0 0',
          padding: 0,
          listStyle: 'none',
        }}
      >
        {samples.map((sample) => (
          <li
            key={sample}
            style={{
              display: 'flex',
              flexDirection: 'column',
              alignItems: 'center',
              gap: 'var(--space-1)',
            }}
          >
            <span
              style={{
                width: '100%',
                aspectRatio: '1 / 1',
                borderRadius: 'var(--radius-control)',
                background: 'var(--color-surface-inverse-soft)',
              }}
            />
            <Button
              variant="link"
              onClick={() => {
                setSamples((was) => was.filter((one) => one !== sample));
                setSaid(true);
              }}
            >
              Remove
            </Button>
          </li>
        ))}
      </ul>
      {broken && said && <p>Sample removed. Saved.</p>}
    </Card>
  );
}

/**
 * A face list's break between pushes (1h Task 11): the list's card says it in words, and Change
 * break opens a short dialog with a DurationField whose empty value follows Bullseye's setting.
 */
function BreakSpecimen({ broken }: { broken: boolean }) {
  const [seconds, setSeconds] = useState<number | null>(null);
  const [saved, setSaved] = useState<number | null>(null);
  const [text, setText] = useState('300');
  const said =
    saved === null
      ? "Break between pushes: Bullseye's setting"
      : saved === 0
        ? 'Break between pushes: none'
        : `Break between pushes: ${formatDuration(saved)}`;
  return (
    <Card title="Staff">
      <p
        style={{
          display: 'flex',
          flexWrap: 'wrap',
          alignItems: 'center',
          gap: 'var(--space-1) var(--space-3)',
          margin: 0,
        }}
      >
        <span>{said}</span>
        <Button variant="link">Change break</Button>
      </p>
      <div style={{ marginTop: 'var(--space-3)' }}>
        {broken ? (
          <NumberField label="Break" value={text} onChange={setText} unit="s" />
        ) : (
          <DurationField
            label="Break"
            seconds={seconds}
            onChange={setSeconds}
            min={0}
            max={86_400}
            emptyMeans="Bullseye's setting"
          />
        )}
      </div>
      <p style={{ display: 'flex', gap: 'var(--space-3)', marginTop: 'var(--space-3)' }}>
        <Button
          variant="primary"
          onClick={() => {
            setSaved(broken ? Number(text) : seconds);
          }}
        >
          Save
        </Button>
      </p>
      {broken && saved !== null && <p>Break saved.</p>}
    </Card>
  );
}

/** A face's square stand-in: no real face is ever in git. */
function FaceSquare({ size }: { size: number }) {
  return (
    <span
      aria-hidden="true"
      style={{
        flex: '0 0 auto',
        width: size,
        aspectRatio: '1 / 1',
        borderRadius: 'var(--radius-control)',
        background: 'var(--color-surface-inverse-soft)',
      }}
    />
  );
}

/** Two rows of Recent sightings: a name with its claim, and a suggestion that names no one. */
function SightingsSpecimen({ broken }: { broken: boolean }) {
  return (
    <ul className={styles.sightings} aria-label="Recent sightings">
      <li className={styles.sighting}>
        <a className={styles.open} href="#face-sightings">
          <FaceSquare size={56} />
          <span className={styles.what}>
            <span className={styles.who}>Person A</span>
            <span className={styles.claim}>{broken ? 'likely' : 'face 82%, likely'}</span>
            <span className={styles.meta}>Gate, 14:05</span>
          </span>
        </a>
        <span className={styles.on}>
          <Badge tone="neutral">Staff</Badge>
        </span>
      </li>
      <li className={styles.sighting}>
        <a className={styles.open} href="#face-sightings">
          <FaceSquare size={56} />
          <span className={styles.what}>
            <span className={styles.who}>{broken ? 'Person A?' : 'Unknown'}</span>
            <span className={broken ? styles.claim : styles.meta}>
              {broken ? 'face crops + body · 47%' : 'Might be Person A, face crops + body 47%'}
            </span>
            <span className={styles.meta}>Gate, 13:44</span>
          </span>
        </a>
      </li>
    </ul>
  );
}

/** A group of unknown faces and a manager's Name this person: named once, the group goes. */
function UnknownGroupSpecimen({ broken }: { broken: boolean }) {
  const [named, setNamed] = useState(false);
  if (named && !broken) return <p className={styles.meta}>No unknown faces</p>;
  return (
    <ul className={styles.groups} aria-label="Unknown faces">
      <li className={styles.group}>
        <FaceSquare size={72} />
        <span className={styles.what}>
          <span className={styles.who}>{broken ? 'Unknown 1' : 'Seen 3 times'}</span>
          <span className={styles.meta}>First 11/24/2026, last 11/26/2026</span>
          <span className={styles.meta}>Gate</span>
        </span>
        <Button
          variant="link"
          onClick={() => {
            setNamed(true);
          }}
        >
          Name this person
        </Button>
        {broken && named && <p className={styles.meta}>Named. Saved.</p>}
      </li>
    </ul>
  );
}

/** Naming a group that looks like someone enrolled: the dialog asks, or (broken) names them silently. */
function LinkedGroupSpecimen({ broken }: { broken: boolean }) {
  return (
    <Card title="Name this person">
      <p className={styles.meta}>Name: Person C</p>
      {broken ? (
        <p className={styles.meta}>Named Person A.</p>
      ) : (
        <>
          <p className={styles.hint}>This looks like Person A</p>
          <p style={{ display: 'flex', flexWrap: 'wrap', gap: 'var(--space-2)', margin: 0 }}>
            <Button>Make a new person</Button>
            <Button variant="primary">Add to Person A</Button>
          </p>
        </>
      )}
    </Card>
  );
}

/** A face's claim on a search result and in the event's details, as a manager sees them. */
function ClaimSpecimen({ broken }: { broken: boolean }) {
  const [saved, setSaved] = useState<'right' | 'wrong' | null>(null);
  if (broken) {
    return (
      <Card title="Gate">
        <span className={styles.claimRead}>
          <span className={styles.who}>Person A?</span>
          <span className={styles.claim}>82%</span>
        </span>
        <div className={styles.detailsRead}>
          <span className={styles.meta}>Marked as the right person.</span>
          <Button variant="link">Add Person A to a list</Button>
        </div>
      </Card>
    );
  }
  return (
    <Card title="Gate">
      <span className={styles.claimRead}>
        <span className={styles.who}>Person A</span>
        <span className={styles.claim}>face 82%, likely</span>
      </span>
      <span className={styles.claimRead}>
        <span className={styles.who}>Unknown</span>
        <span className={styles.meta}>Might be Person A, face crops + body 47%</span>
      </span>
      <div className={styles.detailsRead}>
        <div className={styles.review} role="group" aria-label="Review this match">
          <Button
            aria-pressed={saved === 'right'}
            onClick={() => {
              setSaved('right');
            }}
          >
            Right person
          </Button>
          <Button
            aria-pressed={saved === 'wrong'}
            onClick={() => {
              setSaved('wrong');
            }}
          >
            Wrong person
          </Button>
        </div>
        <Button variant="link" className={styles.cardAction}>
          Add to list
        </Button>
      </div>
    </Card>
  );
}

/** A filter's Person card: the people I am shown, ticked by id; one I am not shown kept and counted (Do), or shown by id with its name in the line (Don't). */
function PersonConditionSpecimen({ broken }: { broken: boolean }) {
  const [checked, setChecked] = useState<ReadonlySet<string>>(new Set(['person-a']));
  return (
    <SettingGroup title="Person" info="A face that named any of the people ticked.">
      <SettingRow
        kind="block"
        label="Person"
        labelFor="group"
        note={
          broken
            ? undefined
            : '1 person you are not shown, or a deleted person, is kept. A deleted person matches nothing.'
        }
      >
        {() =>
          broken ? (
            <div>
              <div>Person A, 3f9c27a1e0b4 (hidden)</div>
              <div>Matches: Person A at the door</div>
            </div>
          ) : (
            <CheckboxTree
              label="Person"
              items={[
                { id: 'person-a', label: 'Person A' },
                { id: 'person-b', label: 'Person B' },
              ]}
              checked={checked}
              onChange={setChecked}
            />
          )
        }
      </SettingRow>
      {!broken && (
        <SettingNote>Its notice names the person only to someone who may see the face.</SettingNote>
      )}
    </SettingGroup>
  );
}

export const SPECIMENS: readonly Specimen[] = [
  {
    id: 'face-conditions',
    title: "Face recognition: a filter's Person and Unknown face",
    rule: ": Person (identity_match) and Unknown face (unknown_face) are a saved filter's conditions, offered by Add condition only while faces are on and the user views them. Person is the people the user is shown as a CheckboxTree, by id; a person the filter holds whom the user is not shown is kept and counted in the row's note, never shown by id and never dropped by a save. Unknown face is a card with one SettingNote. Each reader of the filter, and each notice's recipient, finds faces only on cameras whose recordings they may watch, and a notice names the person ('Person A, Door') only to a recipient who may see the face, the filter's name to anyone else; a face filter takes no rule for everyone (its For everyone card says why). For a user without faces view a saved one is Kept as it is, and finds no face for them.",
    draw: () => (
      <DoDont
        good={{
          example: <PersonConditionSpecimen broken={false} />,
          why: 'people ticked by id, a hidden person kept and counted, and the person named in a notice only to someone who may see the face.',
        }}
        bad={{
          example: <PersonConditionSpecimen broken />,
          why: "a person the user may not see shown by a raw id, and the person's name put in the filter's line, which a notice would then carry to anyone told by the filter.",
        }}
      />
    ),
  },
  {
    id: 'face-claim',
    title: "Face recognition: a face's claim on a result",
    rule: '1h Task 13: wherever a face is shown outside the Faces screen (a search result, a review item in the feed, the event\'s details), the person it names is bold with its claim on the line under it: the method, the whole percent (formatPercent) and the word, "face 82%, likely", from faceClaimWords. A face that names no one is Unknown, a middle-tier suggestion a muted line of its own under it, never in the name\'s place. Only a user with the faces feature sees it, and only a face from a camera whose recordings they may watch. In the details a manager has Right person and Wrong person (two Buttons, each busy on itself while Bullseye saves the review, pressed once saved, a refusal marked on it; a viewer has neither) and Add to list on any face, named or not: the faces naming dialog (a name and the face lists), never AddToListDialog, because a face may be a new person. A face that names someone, or is one of their samples, asks first (409): Add to Person A or Make a new person.',
    draw: () => (
      <DoDont
        good={{
          example: <ClaimSpecimen broken={false} />,
          why: 'the name with how it was made and how sure, a suggestion under Unknown, and the review saved on its own button.',
        }}
        bad={{
          example: <ClaimSpecimen broken />,
          why: 'a suggestion drawn as a name ("Person A?"), a bare percentage with no method or word, a status line after a review (save state lives on the button), and Add to list as a known subject, which would put the face on Person A without asking.',
        }}
      />
    ),
  },
  {
    id: 'face-group-linked',
    title: 'Face recognition: a group that looks like someone',
    rule: 'PR 469: when Bullseye answers that a group of unknown faces looks like a person already enrolled whom the manager is shown (409), the naming dialog stays open, says "This looks like Person A" in a muted line, and its buttons become Make a new person and, primary, Add to Person A, each busy and refused on itself; it closes on success. A link to a person the manager is not shown is never told.',
    draw: () => (
      <DoDont
        good={{
          example: <LinkedGroupSpecimen broken={false} />,
          why: 'the manager decides: the faces go to the person they look like, or to a new one.',
        }}
        bad={{
          example: <LinkedGroupSpecimen broken />,
          why: 'the name typed is dropped and the faces silently go to someone else, with a status line saying so after the fact.',
        }}
      />
    ),
  },
  {
    id: 'face-sightings',
    title: 'Face recognition: recent sightings',
    rule: '1h Task 12: a sighting is a row of a bordered list with hairlines, as a plate read, never a wide Table. The row is a link that plays its moment from Bullseye\'s lead-in. It shows the face (a square StillImage, no time chip), then the person it names in bold, or Unknown. A name always comes with its method, whole percent and word on the line under it ("face 82%, likely", formatPercent). A middle-tier suggestion is a muted line of its own, "Might be Person A, face crops + body 47%", with no word, and never stands in the name\'s place. A person without the score and word that named them (a small face or a body link only links a track) is drawn as Unknown. Then the camera and the time, and the lists of a named person as neutral Badges.',
    draw: () => (
      <DoDont
        good={{
          example: <SightingsSpecimen broken={false} />,
          why: 'the name with how it was made and how sure; a suggestion its own muted line under Unknown.',
        }}
        bad={{
          example: <SightingsSpecimen broken />,
          why: 'a suggestion in the name’s place ("Person A?") reads as a name, a word with no method or percent, and a middle dot between them (owner: never a middle dot in UI text).',
        }}
      />
    ),
  },
  {
    id: 'face-unknown-group',
    title: 'Face recognition: a group of unknown faces',
    rule: "1h Task 12: unknown faces grouped by likeness are tiles in a grid (one column on a phone), not Cards: a list that grows. A tile shows the group's best face, how many times it was seen, from when to when, and the cameras; it is never a person and has no name. A manager's Name this person (a link button) opens the name dialog with the face lists as a CheckboxTree under the name; Name is busy on itself, the dialog closes on success, and the group goes: it is named once. A viewer sees the tiles with no button.",
    draw: () => (
      <DoDont
        good={{
          example: <UnknownGroupSpecimen broken={false} />,
          why: 'the group says what was seen, and once named it is gone: the button said the rest while it was busy.',
        }}
        bad={{
          example: <UnknownGroupSpecimen broken />,
          why: 'a made-up name for a group ("Unknown 1") draws it as a person, and a status line after naming with the group left in place (save state lives on the button).',
        }}
      />
    ),
  },
  {
    id: 'module-choice',
    title: 'Face recognition: a choice of a few',
    rule: "Module settings tabs, Task 5: a module's setting of two to four values is a `choice` field spec, drawn as ChoiceSetting's segmented capsule on its tab and in a camera's block (Middle tier: Automatic, On, Off); a number of days is a number with its unit, its (i) the server's description (Keep face vectors of unknown people for: 0 keeps them as long as their objects). Unknown faces' own days are not drawn.",
    draw: () => <ChoiceSpecimen />,
  },
  {
    id: 'face-threshold',
    title: 'Face recognition: a proposed threshold',
    rule: "1h Task 14: the match threshold's row on the module's tab says its calibration in its own note: Not calibrated yet until a threshold is accepted, then Calibrated on and the day; a proposal in words (Raise to 35% suggested, Lower to 23% suggested) with a text Button Accept 35% beside it. Accept writes at once, outside the Save bar and audited: waiting on itself, a refusal marked on itself, and the page reads its settings again. It is disabled while the threshold has an unsaved edit. Accept is the row's noteAction, never in the field's description; it sends the value it shows (409 if the proposal moved), and waits with its reason while the row holds an edit or a Save is on its way. Calibrated on shows only while the value in force is the one accepted, else Set by hand. A camera's own row says none of it.",
    draw: () => (
      <DoDont
        good={{
          example: <ThresholdSpecimen broken={false} />,
          why: "the proposal and its Accept in the row's own note; once accepted the value moves and the note says the day.",
        }}
        bad={{
          example: <ThresholdSpecimen broken />,
          why: 'the proposal in a loose paragraph away from the row, a button with no value on it, and "Threshold accepted." as status text (save state lives on the button).',
        }}
      />
    ),
  },
  {
    id: 'face-person',
    title: 'Face recognition: a person and their samples',
    rule: "1h Task 7: a person is a Card in the People tab's grid (one column on a phone). Its samples stand side by side, each its own square face with its own Remove, never one averaged picture; a Remove is busy on its own button while Bullseye answers and the face simply goes. Delete asks first in a ConfirmAction that names what goes: the samples, the person's place on every list, and the face pictures and face data of every sighting that named or suggested them, and that the recordings and the events stay with no name or face picture. Only a manager who may watch every camera the person was seen on may delete them; anyone else is refused with the reason on the button. Only a face of at least 80 px that passes quality ever becomes a sample.",
    draw: () => (
      <DoDont
        good={{
          example: <PersonSpecimen broken={false} />,
          why: 'each sample its own face with its own Remove; the face goes, and the button said the rest while it was busy.',
        }}
        bad={{
          example: <PersonSpecimen broken />,
          why: 'a status line under the card after a Remove (save state lives on the button), and nothing that says a delete also takes the sightings’ faces.',
        }}
      />
    ),
  },
  {
    id: 'face-merge',
    title: 'Face recognition: merging two people',
    rule: "1h Task 16b: a person's card has Merge into… (a link beside Rename and Delete) for a faces manager. It opens a compact Modal: a Select of the other people the manager is shown, each with their samples so two of the same name are told apart, then a muted line that names both people with their samples and says what happens: the person merged in goes, the one kept keeps their name and gets the samples of both, every list either was on, and the sightings, reviews and saved filters of the one merged in; how many samples are dropped, only when the two together hold more than 20; and that it cannot be undone. Merge is destructive, busy on itself while Bullseye answers, closes the dialog on success and marks a refusal on itself (a manager who may not watch every camera of either person's data is refused).",
    draw: () => (
      <DoDont
        good={{
          example: <MergeSpecimen broken={false} />,
          why: 'people of one name told apart by their samples, both named and what happens said before Merge, and Merge carrying its own wait.',
        }}
        bad={{
          example: <MergeSpecimen broken />,
          why: 'two "Person A" options no one can tell apart, an "Are you sure?" that says nothing of what moves and what is dropped, and a status line after Merge (save state lives on the button).',
        }}
      />
    ),
  },
  {
    id: 'face-list-break',
    title: "Face recognition: a list's break between pushes",
    rule: "1h Task 11: a face list's card says its break between pushes about one person on one camera in words (Bullseye's setting, none, or its own such as 5 min) beside a Change break link. The link opens a short Modal with a DurationField (a number and its unit, the empty field's placeholder \"Bullseye's setting\"), Cancel and Save. Save is busy on itself, closes the dialog on success and marks a refusal on itself; nothing is written under the card. Empty follows faces.list_cooldown; 0 is no break; a day at most.",
    draw: () => (
      <DoDont
        good={{
          example: <BreakSpecimen broken={false} />,
          why: 'a DurationField whose empty value says what it follows, and the card says the break in words.',
        }}
        bad={{
          example: <BreakSpecimen broken />,
          why: 'a bare seconds number with a fixed "s" and no way to follow the setting, and a status line under the card after Save (save state lives on the button).',
        }}
      />
    ),
  },
];
