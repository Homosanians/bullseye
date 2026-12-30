import { Info } from 'lucide-react';
import { useEffect, useState, type ReactNode } from 'react';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { Card } from '../../components/Card';
import { DurationField, formatDuration } from '../../components/DurationField';
import { NumberField } from '../../components/NumberField';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import { CheckboxTree } from '../../components/CheckboxTree';
import { SettingGroup, SettingNote, SettingRow } from '../../components/SettingRow';
import { TextInput } from '../../components/TextInput';
import { DoDont } from '../../designSystem/DoDont';
import { KIND_ICONS } from '../../events/EventGlyph';
import { ListCard, ListCards } from '../../filters/ListCard';
import { CountBars } from '../../components/CountBars';
import { MenuButton } from '../../components/MenuButton';
import { SearchField } from '../../components/SearchField';
import { Icon } from '../../components/Icon';
import { InfoTip } from '../../components/InfoTip';
import { FacePicture } from './parts';
import styles from './faces.module.css';
import people from './people.module.css';
import picker from './whoIsThis.module.css';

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
 * "Merge into…" as its dialog draws it, inline: the other people told apart by their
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

/** A person's card as the People tab draws it: one column, one footer. */
function PersonSpecimen({ broken }: { broken: boolean }) {
  const [samples, setSamples] = useState(['s1', 's2', 's3']);
  const [name, setName] = useState('Person A');
  const [said, setSaid] = useState(false);
  if (broken) {
    return (
      <Card
        title="Person A"
        action={
          <span style={{ display: 'inline-flex', gap: 'var(--space-3)' }}>
            <Button variant="link">Rename</Button>
            <Button variant="link">Upload a photo</Button>
            <Button variant="link">Merge into…</Button>
            <Button variant="link">Delete</Button>
          </span>
        }
      >
        <p style={{ display: 'flex', gap: 'var(--space-3)', margin: 0 }}>
          <span>{samples.length} samples</span>
          <Badge tone="neutral">Staff</Badge>
        </p>
        <ul aria-label="Samples of Person A" className={people.samples}>
          {samples.map((sample) => (
            <li key={sample} className={people.sample}>
              <FaceSquare size={72} />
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
        {said && <p>Sample removed. Saved.</p>}
      </Card>
    );
  }
  return (
    <section className={people.card} aria-label="Person A" style={{ maxWidth: '360px' }}>
      <div className={people.cardBody}>
        <div className={people.hero}>
          <span
            aria-hidden="true"
            style={{
              display: 'block',
              aspectRatio: '1 / 1',
              background: 'var(--color-surface-inverse-soft)',
            }}
          />
          <span className={people.heroAction}>
            <Button>Upload photo</Button>
          </span>
        </div>
        <div className={people.nameRow}>
          <TextInput
            className={people.nameField}
            label="Name"
            hideLabel
            value={name}
            onChange={(event) => {
              setName(event.target.value);
            }}
          />
          <MenuButton
            label="More"
            menuLabel="More"
            align="end"
            options={[{ value: 'merge', label: 'Merge into…' }]}
            onChoose={() => undefined}
          />
        </div>
        <div className={people.block}>
          <div className={people.blockHead}>
            <h3 className={people.title}>Last 24 hours</h3>
            <span className={people.muted}>4</span>
          </div>
          <CountBars
            label="Last 24 hours"
            summary="Seen 4 times in the last 24 hours"
            values={[0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 1]}
            axis={['15:00', '21:00', '03:00', '09:00', 'Now']}
          />
        </div>
        <div className={people.block}>
          <div className={people.blockHead}>
            <h3 className={people.title}>{samples.length} samples</h3>
            <Button variant="link">Select</Button>
          </div>
          <ul aria-label="Samples of Person A" className={people.samples}>
            {samples.map((sample) => (
              <li key={sample} className={people.sample}>
                <FaceSquare size={72} />
                <span className={people.sampleAction}>
                  <Button
                    onClick={() => {
                      setSamples((was) => was.filter((one) => one !== sample));
                    }}
                  >
                    Remove
                  </Button>
                </span>
              </li>
            ))}
          </ul>
        </div>
        <div className={people.blockHead}>
          <span>In lists: Staff</span>
          <Button variant="link">Change</Button>
        </div>
      </div>
      <div className={people.footer}>
        <Button variant="linkDanger">Delete</Button>
        <span className={people.spacer} />
        <Button>Cancel</Button>
        <Button variant="primary" disabled={name === 'Person A'}>
          Save
        </Button>
      </div>
    </section>
  );
}

const nothing = () => undefined;

/** A mock server with one filter, which its maker follows, as a new list's. */
async function listServer() {
  const mock = createMockControlPlane();
  const api = createApiClient({ fetch: (input, init) => mock.fetch(input, init) });
  const { id } = await api.createFilter({
    name: 'Staff',
    visibility: 'public',
    conditions: { version: 1, all: [{ kind: 'kind', include: ['face'], leaveOut: [] }] },
  });
  await api.putMyFilterSubscription(id, { channels: null, nudge: 0 });
  return { api, filterId: id };
}

/** A list with people and an empty one: the switch follows the mock server's filter. */
function ListCardSpecimen() {
  const [server, setServer] = useState<Awaited<ReturnType<typeof listServer>> | null>(null);
  useEffect(() => {
    void listServer().then(setServer);
  }, []);
  if (server === null) return null;
  const { api, filterId } = server;
  const shared = {
    filterId,
    empty: 'No one on this list yet',
    emptyIcon: KIND_ICONS.face,
    add: { label: 'Add a person', onClick: nothing },
    onTakeOff: () => Promise.resolve(),
    commands: [
      { value: 'break', label: 'Change break', onChoose: nothing },
      { value: 'rename', label: 'Rename', onChoose: nothing },
    ],
    remove: {
      title: 'Delete Staff',
      body: 'Its filter goes with it. Its people stay enrolled.',
      onConfirm: () => Promise.resolve(),
    },
  };
  return (
    <ApiContext value={api}>
      <ListCards>
        <ListCard
          {...shared}
          name="Staff"
          size="2 people"
          note="Break between pushes: 5 min"
          membersLabel="On Staff"
          members={[
            { id: 'a', name: 'Person A', picture: <FaceSquare size={40} /> },
            { id: 'b', name: 'Person B', picture: <FaceSquare size={40} /> },
          ]}
        />
        <ListCard {...shared} name="VIP" size="0 people" membersLabel="On VIP" members={[]} />
      </ListCards>
    </ApiContext>
  );
}

/** The card before: every command a link of its own, a default said as a fact, and a hole below. */
function LooseListCard() {
  const row = { display: 'flex', flexWrap: 'wrap', gap: 'var(--space-3)', margin: 0 } as const;
  return (
    <Card
      title="Staff"
      action={
        <span style={{ display: 'inline-flex', gap: 'var(--space-3)' }}>
          <Button variant="link">Rename</Button>
          <Button variant="linkDanger">Delete</Button>
        </span>
      }
    >
      <div style={{ minHeight: '280px' }}>
        <p style={row}>
          <span>0 people</span>
          <Button variant="link">Open its filter</Button>
        </p>
        <p style={row}>
          <span>{"Break between pushes: Bullseye's setting"}</span>
          <Button variant="link">Change break</Button>
        </p>
        <Button>Add a person</Button>
      </div>
    </Card>
  );
}

/**
 * A face list's break between pushes: the list's card says it in words when it is its own, and Change
 * break opens a short dialog with a DurationField whose empty value follows Bullseye's setting.
 */
function BreakSpecimen({ broken }: { broken: boolean }) {
  const [seconds, setSeconds] = useState<number | null>(null);
  const [saved, setSaved] = useState<number | null>(null);
  const [text, setText] = useState('300');
  const said =
    saved === null
      ? null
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
        {said !== null && <span>{said}</span>}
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

/**
 * Two tiles of Seen N times with a manager's Add as sample shown (as under the pointer): one face
 * Bullseye may keep, one under the 80 px sample floor.
 */
function SeenSampleSpecimen({ broken }: { broken: boolean }) {
  const tile = (time: string, reason: string | null, failure?: string) => (
    <li className={people.tileItem}>
      <a className={people.tile} href="#face-seen-sample">
        <FaceSquare size={112} />
        <span className={people.tileWords}>
          <span className={people.tileCamera}>Gate</span>
          <span className={people.muted}>{time}</span>
        </span>
      </a>
      <span className={people.tileAction} data-shown="">
        <Button
          disabled={!broken && reason !== null}
          {...(failure === undefined
            ? {}
            : { saveFailure: { reason: failure, onEnd: () => undefined } })}
        >
          Add as sample
        </Button>
      </span>
      {!broken && reason !== null && <span className={people.tileReason}>{reason}</span>}
    </li>
  );
  return (
    <ul className={people.foundGrid} style={{ maxWidth: 260 }}>
      {tile('14:05', null)}
      {tile(
        'Yesterday',
        'Too small: 70 px, needs 80',
        broken ? 'Some fields are not valid' : undefined,
      )}
    </ul>
  );
}

/** One tile of the grid: the face, where at the top, the count, and the chip over the picture. */
function GroupTileSpecimen({ where, count }: { where: string; count: number }) {
  return (
    <li className={styles.faceTile}>
      <span className={styles.faceTileButton} aria-hidden="true">
        <span className={styles.faceTileFace} style={{ display: 'flex' }}>
          <FaceSquare size={168} />
        </span>
        <span className={styles.faceTileWhere}>{where}</span>
        <span className={styles.faceTileCount}>{count}</span>
      </span>
      <span className={`${picker.root} ${styles.faceTileWho}`}>
        <Button variant="text" className={picker.pickerOnPicture}>
          Identify
        </Button>
      </span>
    </li>
  );
}

/**
 * The Unknown faces tab: a grid of faces, and a group opened with its
 * sightings by day, two ticked, Split off on the button (Do); or the old long tile with a made-up
 * name, dates that wrap, a middle dot and a status line after the split (Don't).
 */
function UnknownGroupSpecimen({ broken }: { broken: boolean }) {
  const [split, setSplit] = useState(false);
  if (broken) {
    return (
      <div className={styles.meta}>
        <p className={styles.who}>Unknown 1</p>
        <p>First 11/24/2026 · last 11/26/2026, Gate</p>
        <Button
          variant="link"
          onClick={() => {
            setSplit(true);
          }}
        >
          Split
        </Button>
        {split && <p>Split. Saved. 2 faces moved.</p>}
      </div>
    );
  }
  return (
    <div style={{ display: 'grid', gap: 'var(--space-3)', maxWidth: 400 }}>
      <ul className={styles.faceGrid} aria-label="Unknown faces">
        <GroupTileSpecimen where="2 cameras" count={6} />
        <GroupTileSpecimen where="Gate" count={1} />
      </ul>
      <div className={styles.openedBody} style={{ padding: 0 }}>
        <span className={styles.meta}>2 cameras, Nov 27 to Nov 29</span>
        <section className={styles.openedDay} aria-label="Today">
          <h3 className={styles.openedDayHeading}>Today</h3>
          <ul className={styles.openedSightings}>
            {[
              ['09:58', 'Gate', true],
              ['08:15', 'Dune', false],
            ].map(([time, camera, picked]) => (
              <li
                key={String(time)}
                className={`${styles.openedSighting} ${picked ? styles.openedSightingPicked : ''}`}
              >
                <input type="checkbox" readOnly checked={Boolean(picked)} aria-label="Tick" />
                <FaceSquare size={48} />
                <span className={styles.what}>
                  <span className={styles.who}>{time}</span>
                  <span className={styles.meta}>{camera}</span>
                </span>
              </li>
            ))}
          </ul>
        </section>
        <div className={styles.openedFoot}>
          <span className={styles.meta}>1 selected</span>
          <Button>Split off 1</Button>
        </div>
      </div>
    </div>
  );
}

/** A row of the picker: a face and a name, or the new person typed. */
function PickerRow({ name, active, add }: { name: ReactNode; active?: boolean; add?: boolean }) {
  return (
    <li className={`${picker.option} ${active ? picker.active : ''}`}>
      {add ? (
        <span className={picker.plus} aria-hidden="true">
          +
        </span>
      ) : (
        <span className={picker.avatar} aria-hidden="true">
          <FaceSquare size={24} />
        </span>
      )}
      <span className={picker.name}>{name}</span>
    </li>
  );
}

/**
 * Identify: one picker for every face and group (Do); or the two old
 * dialogs, Name this person and Add to person, side by side on one face (Don't).
 */
function WhoIsThisSpecimen({ broken }: { broken: boolean }) {
  if (broken) {
    return (
      <div style={{ display: 'flex', flexWrap: 'wrap', gap: 'var(--space-3)' }}>
        <Card title="Name this person">
          <div className={styles.form}>
            <TextInput label="Name" defaultValue="Person C" maxLength={64} />
            <CheckboxTree
              label="Put on lists"
              items={[{ id: 'staff', label: 'Staff' }]}
              checked={new Set()}
              onChange={() => undefined}
            />
            <p style={{ display: 'flex', gap: 'var(--space-2)', margin: 0 }}>
              <Button>Cancel</Button>
              <Button variant="primary">Name</Button>
            </p>
          </div>
        </Card>
        <Card title="Add to person">
          <div className={styles.form}>
            <Select
              label="Person"
              options={[
                { value: 'new', label: 'New person', group: 'new' },
                { value: 'person-a', label: 'Person A', group: 'people' },
              ]}
              value="person-a"
              onChange={() => undefined}
            />
            <p style={{ display: 'flex', gap: 'var(--space-2)', margin: 0 }}>
              <Button>Cancel</Button>
              <Button variant="primary">Add</Button>
            </p>
          </div>
        </Card>
      </div>
    );
  }
  return (
    <div className={picker.popover} style={{ position: 'static' }}>
      <div className={picker.picker}>
        <SearchField label="Name" placeholder="Name or new person" defaultValue="" />
        <ul className={picker.list} aria-label="People">
          <li>
            <span className={picker.section}>Looks like</span>
            <ul className={picker.list}>
              <PickerRow name="Person A" active />
            </ul>
          </li>
          <li>
            <span className={picker.section}>People</span>
            <ul className={picker.list}>
              <PickerRow name="Person B" />
              <PickerRow name="Person C" />
            </ul>
          </li>
          <li>
            <ul className={picker.list}>
              <PickerRow
                add
                name={
                  <>
                    New person: <b>Person D</b>
                  </>
                }
              />
            </ul>
          </li>
        </ul>
      </div>
    </div>
  );
}

/** A face that names someone else, picked for another: the picker asks (Do), or adds it silently (Don't). */
function AskFirstSpecimen({ broken }: { broken: boolean }) {
  return (
    <div className={picker.popover} style={{ position: 'static' }}>
      {broken ? (
        <p className={styles.meta}>Added to Person B. Saved.</p>
      ) : (
        <div className={picker.picker}>
          <p className={picker.hint}>This looks like Person A</p>
          <div className={picker.answers}>
            <Button>Add to Person B anyway</Button>
            <Button variant="primary">Add to Person A</Button>
          </div>
        </div>
      )}
    </div>
  );
}

/** Upload a photo: the face found shown before Save (Do); or Save straight after picking, the photo itself shown (Don't). */
function PhotoSpecimen({ broken }: { broken: boolean }) {
  return (
    <Card title="Upload a photo of Person A">
      <div className={styles.form}>
        {broken ? (
          <>
            <span
              aria-hidden="true"
              style={{
                width: '100%',
                aspectRatio: '4 / 3',
                borderRadius: 'var(--radius-control)',
                background: 'var(--color-surface-inverse-soft)',
              }}
            />
            <p className={styles.meta}>IMG_2041.jpg uploaded. Saved.</p>
          </>
        ) : (
          <div className={styles.photo}>
            <FaceSquare size={96} />
            <span className={styles.photoSide}>
              <Button>Choose another photo</Button>
              <span className={styles.meta}>
                One person alone, the face clear and from the front. Only the face is kept, with no
                metadata; the file and its metadata never leave this browser.
              </span>
            </span>
          </div>
        )}
        <p style={{ display: 'flex', flexWrap: 'wrap', gap: 'var(--space-2)', margin: 0 }}>
          <Button>Cancel</Button>
          <Button variant="primary">Save</Button>
        </p>
      </div>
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
function FaceTileSpecimen() {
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
function RefusedAddSpecimen() {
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

export const SPECIMENS: readonly Specimen[] = [
  {
    id: 'face-conditions',
    title: "Face recognition: a filter's Person and Unknown face",
    rule: "Person (identity_match) and Unknown face (unknown_face) are a saved filter's conditions, offered by Add condition only while faces are on and the user views them. Person is the people the user is shown as a CheckboxTree, by id; a person the filter holds whom the user is not shown is kept and counted in the row's note, never shown by id and never dropped by a save. Unknown face is a card with one SettingNote. Each reader of the filter, and each notice's recipient, finds faces only on cameras whose recordings they may watch, and a notice names the person ('Person A, Door') only to a recipient who may see the face, the filter's name to anyone else; a face filter takes no rule for everyone (its For everyone card says why). For a user without faces view a saved one is Kept as it is, and finds no face for them.",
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
    rule: 'Wherever a face is shown outside the Faces screen (a search result, a review item in the feed, the event\'s details), the person it names is bold with its claim on the line under it: the method, the whole percent (formatPercent) and the word, "face 82%, likely", from faceClaimWords. A face that names no one is Unknown, a middle-tier suggestion a muted line of its own under it, never in the name\'s place. A face under the recognition floor is Face unclear, with no claim or suggestion; the details add Face quality, "0.42", or "0.06, too unclear to recognise: turned away" (faceQualityWords), and offer an unclear face no Identify and no review. Only a user with the faces feature sees it, and only a face from a camera whose recordings they may watch. In the details a manager has Right person and Wrong person (two Buttons, each busy on itself while Bullseye saves the review, pressed once saved, a refusal marked on it; a viewer has neither) and Add to list on any face, named or not: the faces naming dialog (a name and the face lists), never AddToListDialog, because a face may be a new person. A face that names someone, or is one of their samples, asks first (409): Add to Person A or Make a new person.',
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
    id: 'face-who-is-this',
    title: 'Face recognition: Identify',
    rule: "One picker names every face a manager is shown: a group of unknown faces, a Recent sightings row (after the row's link, outside it), a face in the event's details, and a sample cut from a sighting on a person's card (Select, then one sample). Identify is a link button; it opens WhoIsThis in a Popover beside it, or a BottomSheet on a phone. A search field (a combobox; its placeholder Name or new person) over the people: Looks like first, the person Bullseye links the face to (a group's linkedPerson, or the person a sighting names with its word; never a suggestion), then People, everyone else with their face; typed words narrow them, each with its samples, and the last row is New person: and the words. The words highlight a person only on their whole name, any case, else the new person (\"Person\" never picks \"Person A\"); the arrows move the highlight, Enter picks it, a press picks any. A person picked asks once in place, Add to Person A? with Back and Add; New person names the faces at once, and faces that look like someone ask first: Make a new person or Add to Person A. A refusal is said in Bullseye's words in an ErrorBlock in the picker, which stays open; it closes on success. The lists are not asked here: they are the person card's In lists, Change.",
    draw: () => (
      <DoDont
        good={{
          example: <WhoIsThisSpecimen broken={false} />,
          why: 'one picker, the closest person first, a new person by the name typed: one place to say who a face is.',
        }}
        bad={{
          example: <WhoIsThisSpecimen broken />,
          why: 'two dialogs for one question, Name this person and Add to person, side by side on the same face (replaced by Identify).',
        }}
      />
    ),
  },
  {
    id: 'face-ask-first',
    title: 'Face recognition: Identify, asked first',
    rule: 'PR 469: when Bullseye answers that the face or group names someone else whom the manager is shown (409, linkedPerson), the picker says "This looks like Person A" in a muted line and asks: Add to Person B anyway and, primary, Add to Person A, each busy and refused on itself; it closes on success. A link to a person the manager is not shown is never told.',
    draw: () => (
      <DoDont
        good={{
          example: <AskFirstSpecimen broken={false} />,
          why: 'the manager decides whose sample a face that names someone else becomes, and the answer is on the button pressed.',
        }}
        bad={{
          example: <AskFirstSpecimen broken />,
          why: "a face that names Person A silently made Person B's sample, then a status line saying so (save state lives on the button).",
        }}
      />
    ),
  },
  {
    id: 'face-photo',
    title: 'Face recognition: enrolling from a photo',
    rule: "Upload photo (a Button over the person's face on their card) opens FacePhotoDialog, and New person holds the same FacePhotoPicker under its name. Choose a photo is a Button over a hidden file input, busy while the browser decodes the photo and Bullseye reads its pixels; the face found is then shown as the square crop that would be kept (96 px), beside Choose another photo and a muted hint that only the face is kept, with no metadata. Save (Create in New person) is disabled until a face is shown, busy on itself, and closes the dialog on success. A refused photo (no face, two faces, a face too small or blurred) says why under Choose a photo in the danger text, as a refused field, and nothing is held. The photo itself is never drawn and its file name never shown: only the pixels go to Bullseye.",
    draw: () => (
      <DoDont
        good={{
          example: <PhotoSpecimen broken={false} />,
          why: 'the face Bullseye would keep is shown before anything is saved, and a refusal says what to change under the button that chose the photo.',
        }}
        bad={{
          example: <PhotoSpecimen broken />,
          why: 'the whole photo drawn with its file name, saved before the face was shown, and a status line after it.',
        }}
      />
    ),
  },
  {
    id: 'face-sightings',
    title: 'Face recognition: recent sightings',
    rule: 'A sighting is a row of a bordered list with hairlines, as a plate read, never a wide Table. The row is a link that plays its moment from Bullseye\'s lead-in. It shows the face (a square StillImage, no time chip), then the person it names in bold, or Unknown. A name always comes with its method, whole percent and word on the line under it ("face 82%, likely", formatPercent). A middle-tier suggestion is a muted line of its own, "Might be Person A, face crops + body 47%", with no word, and never stands in the name\'s place. A person without the score and word that named them (a small face or a body link only links a track) is drawn as Unknown. A face under the recognition floor reads Face unclear in the name\'s place, with no claim, no suggestion and no Identify; its quality and why it is unclear are in the event\'s details only, never on the row. Then the camera and the time, and the lists of a named person as neutral Badges.',
    draw: () => (
      <DoDont
        good={{
          example: <SightingsSpecimen broken={false} />,
          why: 'the name with how it was made and how sure; a suggestion its own muted line under Unknown.',
        }}
        bad={{
          example: <SightingsSpecimen broken />,
          why: 'a suggestion in the name’s place ("Person A?") reads as a name, a word with no method or percent, and a middle dot between them (owner: never a middle dot in UI text). Nor a name, a suggestion or the quality number on an unclear face’s row: it says Face unclear and nothing more.',
        }}
      />
    ),
  },
  {
    id: 'face-unknown-group',
    title: 'Face recognition: a group of unknown faces',
    rule: "Unknown faces grouped by likeness are a grid of square faces (two columns on a phone), Most seen or Most recent and the time (Last 7 days) over it. A tile is the group's best face with where it was seen at the top (the camera, or '2 cameras'), the count at the bottom right and a manager's Identify chip at the bottom left, beside the face's press, never inside it. A press opens the group beside the grid (a bottom sheet on a phone): its sightings, cameras and days, 'Looks like Person A' when it looks like someone the user is shown, a primary Identify for the whole group, then every sighting by day with its face, time, camera and a play link, and for a manager a tick on each and Split off N, which moves the ticked sightings into a group of their own. A group is never a person and has no name; named, it goes. A viewer sees no chip, tick or Split off.",
    draw: () => (
      <DoDont
        good={{
          example: <UnknownGroupSpecimen broken={false} />,
          why: 'the grid is faces; the days and every sighting are the opened group’s, and Split off says the count on the button, which is busy while Bullseye answers.',
        }}
        bad={{
          example: <UnknownGroupSpecimen broken />,
          why: 'a made-up name for a group ("Unknown 1") draws it as a person, long dates that wrap on a phone, a middle dot, and a status line after the split (save state lives on the button).',
        }}
      />
    ),
  },
  {
    id: 'module-choice',
    title: 'Face recognition: a choice of a few',
    rule: "Module settings tabs: a module's setting of two to four values is a `choice` field spec, drawn as ChoiceSetting's segmented capsule on its tab and in a camera's block (Middle tier: Automatic, On, Off); a number of days is a number with its unit, its (i) the server's description (Keep face vectors of unknown people for: 0 keeps them as long as their objects). Unknown faces' own days are not drawn.",
    draw: () => <ChoiceSpecimen />,
  },
  {
    id: 'face-threshold',
    title: 'Face recognition: a proposed threshold',
    rule: "The match threshold's row on the module's tab says its calibration in its own note: Not calibrated yet until a threshold is accepted, then Calibrated on and the day; a proposal in words (Raise to 35% suggested, Lower to 23% suggested) with a text Button Accept 35% beside it. Accept writes at once, outside the Save bar and audited: waiting on itself, a refusal marked on itself, and the page reads its settings again. It is disabled while the threshold has an unsaved edit. Accept is the row's noteAction, never in the field's description; it sends the value it shows (409 if the proposal moved), and waits with its reason while the row holds an edit or a Save is on its way. Calibrated on shows only while the value in force is the one accepted, else Set by hand. A camera's own row says none of it.",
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
    rule: 'The People tab is a dense list (each person\'s face, name, how often and when last they were seen on the cameras the user may watch, GET faces/seen; Search people and New person over it), one person\'s card beside it, and where they were seen beside that (Seen N times, a camera filter, a grid of their faces that play their moments); on a phone the list and the card are two views, the card with a back arrow. The card is one column: the best face large with Upload photo; the name, renamed in place in a TextInput; a "…" MenuButton with Merge into…; when they were added; Last 24 hours as CountBars, an hourly bar each; the samples side by side, each its own square face, never one averaged picture, Remove over a sample under the pointer and, on touch, Select then Remove 2; In lists: and the names, with Change opening the lists as a CheckboxTree in place. The footer: Delete (red text, a ConfirmAction that names what goes) on the left, Cancel and Save on the right; Save is always drawn, disabled until there is an edit, busy on itself, and on a phone the card closes on success. Only a face of at least 80 px that passes quality ever becomes a sample.',
    draw: () => (
      <DoDont
        good={{
          example: <PersonSpecimen broken={false} />,
          why: 'one column, one footer: the edits wait for Save, which says its own wait; each sample its own face.',
        }}
        bad={{
          example: <PersonSpecimen broken />,
          why: 'a row of links over a card of samples, Rename in a dialog of its own, and a status line under the card after a Remove (save state lives on the button).',
        }}
      />
    ),
  },
  {
    id: 'face-seen-sample',
    title: 'Face recognition: a sighting as a sample',
    rule: "A manager adds a face of Seen N times to the person's samples with Add as sample, over the face under the pointer or the keyboard and, on touch, in the tile's \"⋯\" (MenuButton rowAction); no confirm, it is the same person; busy on the button, and the samples read again on success. Bullseye says of every face it lists whether it may be a sample (sighting.sample, the add's own rule), so a face it would refuse has the action disabled and a muted line under the tile that says why: Too small: 70 px, needs 80 (the 80 px floor, or the camera's faces.min_size when higher; recognition may go lower), Not sharp or frontal, Marked too small, No face kept, or Already a sample. The same rule takes Identify away from such a face in Recent sightings and an event's details. A refusal in a race is said on the button in Bullseye's own words.",
    draw: () => (
      <DoDont
        good={{
          example: <SeenSampleSpecimen broken={false} />,
          why: 'the face Bullseye would refuse says why before the press, and its add is off.',
        }}
        bad={{
          example: <SeenSampleSpecimen broken />,
          why: 'an add offered on every face, then refused with a general error once pressed (never offer what Bullseye refuses).',
        }}
      />
    ),
  },
  {
    id: 'face-tile',
    title: "Face recognition: a face tile's (i) and ⋯",
    rule: "Seen N times is two grids: Can be a sample, and Too small or unclear. A tile is the face, then a words line, the camera and the time. Its InfoTip (Why not a sample: Too small: 70 px, needs 80, Turned away, Blurred, Face unclear or No face kept, the app's own info icon, no box) and a manager's ⋯ (MenuButton rowAction: Add as sample where it can be one, Not <name>, Move to…) end that words line, never over the face, so the tip and the menu open below the tile (2026-12-02). An edited tile is put back in place, or leaves the grid once it no longer names the person; a Recent sightings row likewise leaves a filtered list it no longer matches. Don't: the ⋯ at the face's corner, its menu over the tile, or the (i) as a boxed blue square.",
    draw: () => <FaceTileSpecimen />,
  },
  {
    id: 'refused-add',
    title: 'Face recognition: an Add Bullseye would refuse',
    rule: "Every Identify, Move to… and Add as sample on one face follows Bullseye's own check of that face (its sample check): where it would refuse, the Add is disabled and the reason is said before any press (Too small: 70 px, needs 80), in the picker's confirm and on the row. Bullseye's questions still come after a press: a face that looks like someone else, one split off from the person earlier, and one said not to be them (You said this is not <name>. Add anyway?), each asked once with Back and Add anyway. A Move of a face that is the person's own sample says Also removes it from <name>'s samples. Don't: an enabled Add that only brings back a refusal.",
    draw: () => <RefusedAddSpecimen />,
  },
  {
    id: 'face-merge',
    title: 'Face recognition: merging two people',
    rule: 'A person\'s card has Merge into… in its "…" menu beside the name, for a faces manager. It opens a compact Modal: a Select of the other people the manager is shown, each with their samples so two of the same name are told apart, then a muted line that names both people with their samples and says what happens: the person merged in goes, the one kept keeps their name and gets the samples of both, every list either was on, and the sightings, reviews and saved filters of the one merged in; how many samples are dropped, only when the two together hold more than 20; and that it cannot be undone. Merge is destructive, busy on itself while Bullseye answers, closes the dialog on success and marks a refusal on itself (a manager who may not watch every camera of either person\'s data is refused).',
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
    id: 'list-card',
    title: "A list's card",
    rule: "A list that notifies through its own filter (a face list, a plate list) is one ListCard: its name, how many are on it, Notify me as a switch that saves at once, who is on it, and the one way to add. Everything else waits behind the \u22ef (Open its filter first, the list's own commands, then Delete after a hairline, which asks). A value that follows Bullseye's setting is not said, only the list's own. Empty, an EmptyState says so with the add button, and the count goes. A card is as high as what it holds.",
    draw: () => (
      <DoDont
        good={{
          example: <ListCardSpecimen />,
          why: 'who is on the list, whether it tells me, and one thing to do; the rare commands wait behind one button.',
        }}
        bad={{
          example: <LooseListCard />,
          why: 'four links and a red Delete compete with Add a person, a default is said as if it were news, whether the list tells me is on another screen, and the card is stretched to its neighbour.',
        }}
      />
    ),
  },
  {
    id: 'face-list-break',
    title: "Face recognition: a list's break between pushes",
    rule: "A face list's card says its break between pushes about one person on one camera in words when the list has its own (5 min, or none), and nothing while it follows Bullseye's setting. Change break, in the card's menu, opens a short Modal with a DurationField (a number and its unit, the empty field's placeholder \"Bullseye's setting\"), Cancel and Save. Save is busy on itself, closes the dialog on success and marks a refusal on itself; nothing is written under the card. Empty follows faces.list_cooldown; 0 is no break; a day at most.",
    draw: () => (
      <DoDont
        good={{
          example: <BreakSpecimen broken={false} />,
          why: 'a DurationField whose empty value says what it follows, and the card says the break in words once the list has its own.',
        }}
        bad={{
          example: <BreakSpecimen broken />,
          why: 'a bare seconds number with a fixed "s" and no way to follow the setting, and a status line under the card after Save (save state lives on the button).',
        }}
      />
    ),
  },
];
