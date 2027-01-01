import { Cloud, Smartphone, type LucideIcon } from 'lucide-react';
import { useId, useState, type ReactNode, type Ref } from 'react';
import { useTranslation } from 'react-i18next';
import { usePermissions } from '../../api/permissions';
import { TalkSettingsPanel } from '../../audio/talk/TalkSettingsPanel';
import { setVolume, useVolume } from '../../audio/volume';
import { pickerOptions } from '../../feed/FeedPicker';
import { useFilters } from '../../filters/useFilters';
import { Icon } from '../../components/Icon';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import { segmentedKind, SettingGroup, SettingRow } from '../../components/SettingRow';
import { Slider } from '../../components/Slider';
import { Switch } from '../../components/Switch';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { chooseTheme, useTheme, useThemeSaveFailure, type ThemeChoice } from '../../theme';
import type { ScreenProps } from '../areas';
import { useKeepSubOpen } from '../keepSubOpen';
import { EVENTS_OPEN_INFO, KEEP_SUB_OPEN_INFO } from '../liveOptions';
import { COLUMNS_CHOICES, parseColumnsChoice } from '../live/layout';
import { parseTimelineEvents, useLivePrefs } from '../live/livePrefs';
import { DeliveryCards } from '../settings/DeliveryCards';
import {
  MyEmailRow,
  PushThisDeviceCard,
  YourDevicesCard,
  YourDevicesList,
  usePushDevices,
  type PushDevices,
} from '../settings/NotificationsSection';
import { useTalkSettings } from '../../audio/talk/talkSettings';
import { readStep, STEPS, writeStep, type StepId } from '../stepping';
import { asksThisDevice } from './preferencesAddress';
import styles from './preferences.module.css';
import { useLanding } from './useLanding';

/*
 * Preferences, opened from the avatar menu (More on a phone): what follows one
 * person. Account is saved to the account on the server (the theme and language, and how notices
 * reach them); This device is kept by this browser alone. Every control applies when it changes:
 * the page has no Save. Settings holds only what changes Bullseye for everyone.
 */

/** A section: its icon and heading, then the one caption that says where its rows are kept. */
function Section({
  icon,
  title,
  caption,
  heading,
  children,
}: {
  icon: LucideIcon;
  title: string;
  caption: string;
  /** The heading, where an address of the page can land (`useLanding`). */
  heading?: Ref<HTMLHeadingElement>;
  children: ReactNode;
}) {
  const id = useId();
  return (
    <section aria-labelledby={id} className={styles.section}>
      <div className={styles.sectionHead}>
        <h2
          id={id}
          ref={heading}
          tabIndex={heading == null ? undefined : -1}
          className={styles.sectionTitle}
        >
          <Icon icon={icon} size="sm" />
          {title}
        </h2>
        <p className={styles.caption}>{caption}</p>
      </div>
      {children}
    </section>
  );
}

/** Theme and Language. The language waits for translations: its row is there, and off. */
function AppearanceCard() {
  const { t } = useTranslation('core');
  const { choice } = useTheme();
  // A refused save is tried again; after that the control is marked (README rule 23).
  const failure = useThemeSaveFailure();
  const themes: { value: ThemeChoice; label: string }[] = [
    { value: 'system', label: t('themeMenu.system') },
    { value: 'light', label: t('themeMenu.light') },
    { value: 'dark', label: t('themeMenu.dark') },
  ];
  const english = t('preferences.english');
  return (
    <SettingGroup title={t('preferences.appearance')}>
      <SettingRow
        label={t('preferences.theme')}
        labelFor="group"
        info={t('themeMenu.settingsInfo')}
        kind="choice"
        summary={themes.find((one) => one.value === choice)?.label ?? choice}
        saveFailure={failure}
      >
        <SegmentedControl
          label={t('preferences.theme')}
          options={themes}
          value={choice}
          saveFailure={failure}
          onChange={chooseTheme}
        />
      </SettingRow>
      <SettingRow
        label={t('preferences.language')}
        info={t('preferences.languageInfo')}
        note={t('preferences.languageLater')}
        kind="choice"
        summary={english}
      >
        {(ids) => (
          <Select
            id={ids.controlId}
            label={t('preferences.language')}
            hideLabel
            describedBy={ids.describedBy}
            disabled
            value="en"
            options={[{ value: 'en', label: english }]}
            onChange={() => undefined}
          />
        )}
      </SettingRow>
    </SettingGroup>
  );
}

/** Your devices as one row of the Notifications card on a phone, its list in a sheet (mockup). */
function YourDevicesRow({ push }: { push: PushDevices }) {
  const { t } = useTranslation('core');
  return (
    <SettingRow
      kind="choice"
      label={t('preferences.yourDevices')}
      labelFor="group"
      summary={String(push.devices?.length ?? 0)}
    >
      <YourDevicesList push={push} />
    </SettingRow>
  );
}

/**
 * Talk. On a phone one row with what shapes the voice now ("AI noise removal"), the whole panel in
 * its sheet (mockup); wider, the panel's rows in a card.
 */
function TalkCard({ phone }: { phone: boolean }) {
  const { t } = useTranslation('core');
  const settings = useTalkSettings();
  if (!phone) {
    return (
      <SettingGroup title={t('preferences.talk')}>
        <TalkSettingsPanel layout="rows" />
      </SettingGroup>
    );
  }
  const summary = settings.aiNoiseRemoval
    ? t('preferences.talkAi')
    : settings.noiseSuppression
      ? t('preferences.talkNoise')
      : t('preferences.talkPlain');
  return (
    <SettingGroup>
      <SettingRow kind="choice" label={t('preferences.talk')} labelFor="group" summary={summary}>
        <TalkSettingsPanel layout="rows" />
      </SettingRow>
    </SettingGroup>
  );
}

/** How loud a camera's sound plays here: the speaker slider's level, kept by this browser. */
function SoundCard() {
  const { t } = useTranslation('core');
  const volume = useVolume();
  const percent = Math.round(volume * 100);
  return (
    <SettingGroup title={t('preferences.sound')}>
      <SettingRow
        kind="slider"
        summary={`${String(percent)}%`}
        label={t('preferences.volume')}
        labelFor="group"
      >
        <Slider
          label={t('preferences.volume')}
          layout="inline"
          min={0}
          max={100}
          step={5}
          value={percent}
          formatValue={(value) => `${String(value)}%`}
          onChange={(value) => {
            setVolume(value / 100);
          }}
        />
      </SettingRow>
    </SettingGroup>
  );
}

/**
 * The live view's own rows of this browser, the same as the View options popover's "This browser"
 * rows (both read one store). A phone held upright has one column and no side cameras: it shows its
 * own two rows instead.
 */
function LiveViewCard() {
  const { t } = useTranslation('core');
  const phone = useMediaQuery(PHONE_QUERY);
  const [prefs, setPrefs] = useLivePrefs();
  const [keep, setKeep] = useKeepSubOpen();
  const filters = useFilters();
  const columns = COLUMNS_CHOICES.map((choice) => ({
    value: String(choice),
    label: choice === 'auto' ? t('preferences.columnsAuto') : String(choice),
  }));
  const thumbs = [
    { value: 'left', label: t('preferences.left') },
    { value: 'bottom', label: t('preferences.bottom') },
  ];
  const events = [
    { value: 'off', label: t('preferences.timelineOff') },
    ...pickerOptions(filters.lists, prefs.events === 'off' ? 'detections' : prefs.events),
  ];
  return (
    <SettingGroup title={t('preferences.liveView')}>
      {!phone && (
        <SettingRow
          label={t('preferences.columns')}
          labelFor="group"
          {...segmentedKind(columns, String(prefs.columns))}
        >
          <SegmentedControl
            label={t('preferences.columns')}
            options={columns}
            value={String(prefs.columns)}
            onChange={(next) => {
              setPrefs({ columns: parseColumnsChoice(next) });
            }}
          />
        </SettingRow>
      )}
      {!phone && (
        <SettingRow
          label={t('preferences.otherCameras')}
          labelFor="group"
          {...segmentedKind(thumbs, prefs.thumbs)}
        >
          <SegmentedControl
            label={t('preferences.otherCameras')}
            options={thumbs}
            value={prefs.thumbs}
            onChange={(next) => {
              setPrefs({ thumbs: next === 'bottom' ? 'bottom' : 'left' });
            }}
          />
        </SettingRow>
      )}
      {phone && (
        <SettingRow label={t('preferences.gridTimeline')} labelFor="group">
          <Switch
            label={t('preferences.gridTimeline')}
            hideLabel
            checked={prefs.gridTimeline}
            onChange={(checked) => {
              setPrefs({ gridTimeline: checked });
            }}
          />
        </SettingRow>
      )}
      {phone && (
        <SettingRow label={t('preferences.cameraStrip')} labelFor="group">
          <Switch
            label={t('preferences.cameraStrip')}
            hideLabel
            checked={prefs.otherStrip}
            onChange={(checked) => {
              setPrefs({ otherStrip: checked });
            }}
          />
        </SettingRow>
      )}
      <SettingRow
        label={t('preferences.timelineEvents')}
        kind="choice"
        summary={events.find((one) => one.value === prefs.events)?.label ?? ''}
      >
        {(ids) => (
          <Select
            id={ids.controlId}
            label={t('preferences.timelineEvents')}
            hideLabel
            describedBy={ids.describedBy}
            value={prefs.events}
            options={events}
            onChange={(event) => {
              ids.closeSheet?.();
              setPrefs({ events: parseTimelineEvents(event.target.value) });
            }}
          />
        )}
      </SettingRow>
      <SettingRow
        label={t('preferences.eventsOpenCamera')}
        labelFor="group"
        info={EVENTS_OPEN_INFO}
      >
        <Switch
          label={t('preferences.eventsOpenCamera')}
          hideLabel
          checked={prefs.eventsOpenCamera}
          onChange={(checked) => {
            setPrefs({ eventsOpenCamera: checked });
          }}
        />
      </SettingRow>
      <SettingRow label={t('preferences.keepStreams')} labelFor="group" info={KEEP_SUB_OPEN_INFO}>
        <Switch label={t('preferences.keepStreams')} hideLabel checked={keep} onChange={setKeep} />
      </SettingRow>
    </SettingGroup>
  );
}

/** How far the step buttons of playback move, the same choice as the buttons' own menu. */
function PlaybackCard() {
  const { t } = useTranslation('core');
  const [step, setStep] = useState<StepId>(readStep);
  const options = STEPS.map((each) => ({ value: each.id, label: each.label }));
  return (
    <SettingGroup title={t('preferences.playback')}>
      <SettingRow
        label={t('preferences.stepSize')}
        kind="choice"
        summary={options.find((one) => one.value === step)?.label ?? ''}
      >
        {(ids) => (
          <Select
            id={ids.controlId}
            label={t('preferences.stepSize')}
            hideLabel
            describedBy={ids.describedBy}
            value={step}
            options={options}
            onChange={(event) => {
              const chosen = STEPS.find((each) => each.id === event.target.value);
              if (!chosen) return;
              ids.closeSheet?.();
              writeStep(chosen.id);
              setStep(chosen.id);
            }}
          />
        )}
      </SettingRow>
    </SettingGroup>
  );
}

/** `#/preferences`; `#/preferences/device` opens it at This device, where push is set up. */
export function Preferences({ path = '' }: Partial<ScreenProps>) {
  const { t } = useTranslation('core');
  const permissions = usePermissions();
  // One state for push: this browser's row (This device) and the person's devices (Account).
  const push = usePushDevices();
  const phone = useMediaQuery(PHONE_QUERY);
  const { box, content, heading } = useLanding(asksThisDevice(path));
  return (
    <div ref={box} className={styles.page}>
      <div ref={content} className={styles.content}>
        <h2 className={styles.title}>{t('preferences.title')}</h2>
        <Section
          icon={Cloud}
          title={t('preferences.account')}
          caption={t('preferences.accountCaption')}
        >
          <AppearanceCard />
          <DeliveryCards
            email={<MyEmailRow />}
            info={t('preferences.whatNotifies')}
            after={phone ? <YourDevicesRow push={push} /> : undefined}
          />
          {!phone && <YourDevicesCard push={push} />}
        </Section>
        <Section
          icon={Smartphone}
          title={t('preferences.device')}
          caption={t('preferences.deviceCaption')}
          heading={heading}
        >
          <PushThisDeviceCard push={push} />
          {permissions.has('talk') && <TalkCard phone={phone} />}
          <SoundCard />
          <LiveViewCard />
          <PlaybackCard />
        </Section>
      </div>
    </div>
  );
}
