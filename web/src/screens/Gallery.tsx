import {
  Bell,
  Car,
  Cctv,
  File,
  FlaskConical,
  Pencil,
  PersonStanding,
  Plus,
  SlidersHorizontal,
} from 'lucide-react';
import { useRef, useState } from 'react';
import { Badge } from '../components/Badge';
import { Breadcrumb } from '../components/Breadcrumb';
import { Button } from '../components/Button';
import { Card } from '../components/Card';
import { Checkbox } from '../components/Checkbox';
import { Icon } from '../components/Icon';
import { DatePicker, DatePickerPopover } from '../components/DatePicker';
import { Chip, ChipField } from '../components/Chip';
import { Modal, ModalActions } from '../components/Modal';
import { RadioGroup } from '../components/Radio';
import { SearchField } from '../components/SearchField';
import { SegmentedControl } from '../components/SegmentedControl';
import { ListMenu } from '../components/ListMenu';
import { Select } from '../components/Select';
import { Skeleton, SkeletonGroup } from '../components/Skeleton';
import { cx } from '../components/cx';
import { Slider } from '../components/Slider';
import { StatusDot } from '../components/StatusDot';
import { TextInput } from '../components/TextInput';
import { TileTabs } from '../components/TileTabs';
import { Toast, ToastRow } from '../components/Toast';
import { areaHref } from './areas';
import { SettingsGallery } from './SettingsGallery';
import adoptStyles from './adopt.module.css';
import logStyles from './logs.module.css';
import styles from './screens.module.css';

/**
 * Every base component on one page, at `#/gallery`. A development page: it is how
 * a component is looked at next to design-system/index.html, and where the
 * e2e dimension check measures the components no screen uses yet.
 */
export function Gallery({ path = '' }: { path?: string }) {
  if (path === 'settings') return <SettingsGallery />;
  return <BaseGallery />;
}

function BaseGallery() {
  const [trigger, setTrigger] = useState('person');
  const [schedule, setSchedule] = useState('always');
  const [range, setRange] = useState('1d');
  const [scope, setScope] = useState('all');
  const [confidence, setConfidence] = useState(60);
  const [receivers, setReceivers] = useState(['Ada', 'Lin']);
  const [modalOpen, setModalOpen] = useState(false);
  const [wideOpen, setWideOpen] = useState(false);

  return (
    <div className={styles.page}>
      <Breadcrumb
        items={[{ label: 'Devices', href: areaHref('devices') }, { label: 'Components' }]}
      />
      <p style={{ marginTop: 'var(--space-2)' }}>
        <a href={`${areaHref('gallery')}/settings`}>Settings components</a>
      </p>
      <div className={styles.gallery} style={{ marginTop: 'var(--space-4)' }}>
        <Card title="Buttons" icon={SlidersHorizontal}>
          <div className={styles.row}>
            <Button variant="primary">Create</Button>
            <Button variant="primary" disabled>
              Proceed
            </Button>
            <Button>Cancel</Button>
            <Button variant="text">Cancel</Button>
            {/* Text links: no underline until pointed at or focused from the keyboard. */}
            <Button variant="link">Open in timeline</Button>
            <Button variant="linkDanger">Remove</Button>
            {/* Icon alone: a square, with its name and tooltip. */}
            <Button variant="primary" icon aria-label="Add" title="Add">
              <Icon icon={Plus} size="sm" />
            </Button>
            <Button variant="text" icon aria-label="Rename" title="Rename">
              <Icon icon={Pencil} size="sm" />
            </Button>
            <Button
              onClick={() => {
                setModalOpen(true);
              }}
            >
              Open modal
            </Button>
            <Button
              onClick={() => {
                setWideOpen(true);
              }}
            >
              Open wide modal
            </Button>
          </div>
        </Card>

        <Card title="Fields" icon={SlidersHorizontal}>
          <div className={styles.stack}>
            <SearchField />
            <TextInput label="Name" defaultValue="Gate" className={styles.stretch} />
            <TextInput
              label="Address"
              variant="outline"
              defaultValue="192.168.1"
              error="Enter a complete address"
              className={styles.stretch}
            />
            <Select
              label="Tag"
              options={[
                { value: 'outdoor', label: 'Outdoor' },
                { value: 'indoor', label: 'Indoor' },
              ]}
            />
            <Select
              label="Site"
              variant="filled"
              options={[{ value: 'all', label: 'All sites' }]}
            />
          </div>
        </Card>

        <Card title="Select, open" icon={SlidersHorizontal}>
          <div className={styles.selectDemo}>
            <Select
              label="Stream"
              defaultOpen
              defaultValue="third"
              options={[
                { value: 'main', label: 'Main stream (3840×2160)' },
                { value: 'sub', label: 'Sub stream (640×360)' },
                { value: 'third', label: 'Third stream (1280×720)' },
                { value: 'fourth', label: 'Fourth stream (not offered)', disabled: true },
                { value: 'fifth', label: 'Fifth stream (320×180)' },
              ]}
            />
          </div>
        </Card>

        <Card title="List menu, above" icon={SlidersHorizontal}>
          <div className={styles.menuDemo}>
            <span className={styles.menuDemoAnchor}>
              <Button>Playback speed, 2×</Button>
              <ListMenu
                label="Playback speed"
                value="2"
                options={[
                  { value: '0.5', label: '0.5×' },
                  { value: '1', label: '1×' },
                  { value: '2', label: '2×' },
                  { value: '4', label: '4×' },
                ]}
                onChoose={() => undefined}
                onClose={() => undefined}
              />
            </span>
          </div>
        </Card>

        <Card title="Choices" icon={SlidersHorizontal} focused>
          <div className={styles.stack}>
            <Checkbox label="Person" defaultChecked />
            <Checkbox label="Vehicle" />
            <RadioGroup
              label="Cameras"
              options={[
                { value: 'all', label: 'All' },
                { value: 'custom', label: 'Custom' },
              ]}
              value={scope}
              onChange={setScope}
            />
            <SegmentedControl
              label="Range"
              options={[
                { value: '1d', label: '1D' },
                { value: '1w', label: '1W' },
                { value: '1m', label: '1M' },
              ]}
              value={range}
              onChange={setRange}
            />
            <SegmentedControl
              label="Schedule"
              options={[
                { value: 'always', label: 'Always' },
                { value: 'predefined', label: 'Predefined' },
                { value: 'custom', label: 'Custom' },
              ]}
              value={schedule}
              onChange={setSchedule}
            />
          </div>
        </Card>

        <Card title="Trigger" icon={Bell}>
          <div className={styles.stack}>
            <TileTabs
              label="Trigger source"
              className={styles.stretch}
              tabs={[
                { value: 'person', label: 'Person', icon: PersonStanding },
                { value: 'vehicle', label: 'Vehicle', icon: Car },
                { value: 'camera', label: 'Camera', icon: Cctv },
              ]}
              value={trigger}
              onChange={setTrigger}
            />
            <Slider
              label="Match confidence"
              value={confidence}
              onChange={setConfidence}
              formatValue={(value) => `${value}%`}
              className={styles.stretch}
            />
          </div>
        </Card>

        <Card title="Marks" icon={SlidersHorizontal}>
          <div className={styles.stack}>
            <div className={styles.row}>
              <Badge icon={FlaskConical}>Labs</Badge>
              <Badge variant="subtle">New</Badge>
              <StatusDot label="Online" />
              <StatusDot tone="warning" label="Warning" />
              <StatusDot tone="info" label="Connecting" />
              <StatusDot tone="neutral" label="Unreachable" />
              <StatusDot tone="danger" label="Needs attention" />
            </div>
            <ChipField className={styles.stretch}>
              {receivers.map((name) => (
                <Chip
                  key={name}
                  label={name}
                  avatar
                  onRemove={() => {
                    setReceivers((list) => list.filter((entry) => entry !== name));
                  }}
                />
              ))}
            </ChipField>
          </div>
        </Card>

        <DatePickerCard />

        <Card title="Skeleton" icon={SlidersHorizontal}>
          <SkeletonGroup label="The example">
            <div className={styles.stack}>
              <div className={cx(styles.row, styles.stretch)}>
                <Skeleton shape="block" width={96} height={54} />
                <span className={logStyles.logSkeletonText}>
                  <Skeleton width="60%" />
                  <Skeleton width="40%" />
                </span>
              </div>
              <Skeleton shape="round" width={32} height={18} />
            </div>
          </SkeletonGroup>
        </Card>

        <Toast title="1 clip exported">
          <ToastRow icon={File} done>
            Yard_May-14.zip
          </ToastRow>
        </Toast>
      </div>

      {wideOpen && (
        <Modal
          title="Wide example"
          size="wide"
          onClose={() => {
            setWideOpen(false);
          }}
        >
          <p className={adoptStyles.intro}>
            A modal for a picture: --size-modal-wide, 720 px at most and never wider than the
            screen.
          </p>
        </Modal>
      )}

      {modalOpen && (
        <Modal
          title="Example"
          onClose={() => {
            setModalOpen(false);
          }}
        >
          <p className={adoptStyles.intro}>A modal with the scrim over the whole viewport.</p>
          <ModalActions>
            <Button
              block
              onClick={() => {
                setModalOpen(false);
              }}
            >
              Cancel
            </Button>
            <Button
              variant="primary"
              block
              onClick={() => {
                setModalOpen(false);
              }}
            >
              Done
            </Button>
          </ModalActions>
        </Modal>
      )}
    </div>
  );
}

/** The date picker, in the page and opened from a button. */
function DatePickerCard() {
  const today = new Date().toISOString().slice(0, 10);
  const [day, setDay] = useState<string | null>(null);
  const [open, setOpen] = useState(false);
  const button = useRef<HTMLSpanElement>(null);
  return (
    <Card title="Date picker" icon={SlidersHorizontal}>
      <div className={styles.stack}>
        <DatePicker
          value={day}
          today={today}
          onPick={setDay}
          onClear={
            day === null
              ? undefined
              : () => {
                  setDay(null);
                }
          }
        />
        <div className={styles.row}>
          <span ref={button}>
            <Button
              onClick={() => {
                setOpen(true);
              }}
            >
              Choose a day
            </Button>
          </span>
          <span>{day ?? 'No day'}</span>
        </div>
      </div>
      {open && (
        <DatePickerPopover
          anchor={button}
          value={day}
          today={today}
          onPick={(value) => {
            setDay(value);
            setOpen(false);
          }}
          onClear={() => {
            setDay(null);
            setOpen(false);
          }}
          onClose={() => {
            setOpen(false);
          }}
        />
      )}
    </Card>
  );
}
