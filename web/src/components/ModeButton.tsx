import { DoorOpen, House, type LucideIcon } from 'lucide-react';
import { useCallback, useEffect, useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../api/context';
import { usePermissions } from '../api/permissions';
import type { ModeHold, ModesView } from '../api/types';
import { PHONE_QUERY } from '../breakpoints';
import { describeError } from '../screens/errors';
import { useDismiss } from '../screens/useDismiss';
import { useModes } from '../screens/useModes';
import { boxFormat, formatClock } from '../time/boxTime';
import { BottomSheet } from './BottomSheet';
import { Button } from './Button';
import { ErrorBlock } from './ErrorBlock';
import { Icon } from './Icon';
import styles from './ModeButton.module.css';
import { Popover } from './Popover';
import { RadioGroup } from './Radio';
import { SegmentedControl } from './SegmentedControl';
import { useMediaQuery } from './useMediaQuery';

/** The modes there are to switch to, in the order offered. */
const MODES = ['home', 'away'] as const;
type Mode = (typeof MODES)[number];

const ICONS: Record<Mode, LucideIcon> = { home: House, away: DoorOpen };

const asMode = (id: string): Mode => (id === 'away' ? 'away' : 'home');

/** "18:00", or "Tue 18:00" for a time on another day than today (on the server's clock). */
function whenText(iso: string, now = Date.now()): string {
  const zone = boxFormat()?.zone;
  const day = (at: number) =>
    new Intl.DateTimeFormat('en-US', {
      ...(zone ? { timeZone: zone } : {}),
      weekday: 'short',
      year: 'numeric',
      month: 'numeric',
      day: 'numeric',
    }).format(at);
  const at = Date.parse(iso);
  const clock = formatClock(at);
  if (day(at) === day(now)) return clock;
  const weekday = new Intl.DateTimeFormat('en-US', {
    ...(zone ? { timeZone: zone } : {}),
    weekday: 'short',
  }).format(at);
  return `${weekday} ${clock}`;
}

/** A mode's name in the app's words: "Home", "Away". */
export function useModeName(): (id: string) => string {
  const { t } = useTranslation('core');
  return useCallback(
    (id: string) => (asMode(id) === 'away' ? t('modes.away') : t('modes.home')),
    [t],
  );
}

/** The mode's name and why it is on: "Away, switched by Anna, until 18:00". */
export function useModeStateText(): (view: ModesView) => string {
  const { t } = useTranslation('core');
  const modeName = useModeName();
  return useCallback(
    (view: ModesView) => {
      const mode = modeName(view.active.mode);
      const name = view.manual?.by?.name;
      switch (view.active.reason) {
        case 'manual_until': {
          const time = whenText(view.active.until ?? view.nextChange ?? new Date().toISOString());
          return name === undefined
            ? t('modes.switchedUntilNoName', { mode, time })
            : t('modes.switchedUntil', { mode, name, time });
        }
        case 'manual_held':
          return name === undefined
            ? t('modes.switchedHeldNoName', { mode })
            : t('modes.switchedHeld', { mode, name });
        case 'manual_no_scheduled_change':
          return name === undefined
            ? t('modes.switchedNoName', { mode })
            : t('modes.switched', { mode, name });
        default:
          return t('modes.bySchedule', { mode });
      }
    },
    [t, modeName],
  );
}

export interface ModePanelProps {
  view: ModesView;
  /** The user holds `switchMode`: without it, the state line only. */
  canSwitch: boolean;
  /** Switches; resolves on success (the popup then closes), rejects with the server's refusal. */
  onSwitch: (mode: Mode, hold: ModeHold) => Promise<void>;
  /** Back to the schedule, likewise. */
  onBack: () => Promise<void>;
}

/**
 * What the mode button opens: the state line, then for a user who may switch, Home | Away, how
 * long, the switch (busy until Bullseye answers) and, while a switch holds, Back to the schedule.
 * A refusal stays in the panel as an `ErrorBlock`, and the button reads Try again.
 */
export function ModePanel({ view, canSwitch, onSwitch, onBack }: ModePanelProps) {
  const { t } = useTranslation('core');
  const stateText = useModeStateText();
  const modeName = useModeName();
  const active = asMode(view.active.mode);
  const [chosen, setChosen] = useState<Mode>(active === 'home' ? 'away' : 'home');
  const [hold, setHold] = useState<ModeHold>('schedule');
  const [busy, setBusy] = useState<'switch' | 'back' | null>(null);
  const [failure, setFailure] = useState<{
    which: 'switch' | 'back';
    title: string;
    detail: string;
  } | null>(null);
  const howLongId = useId();
  const body = useRef<HTMLDivElement>(null);

  // The focus starts in Home | Away (on the chosen mode), or on the panel for a user who only reads.
  // A popover is hidden until it is placed, and a hidden control takes no focus: it is asked again
  // on the next frames until it holds it.
  useEffect(() => {
    let frame = 0;
    let tries = 0;
    const place = () => {
      const root = body.current;
      if (!root) return;
      const target = root.querySelector<HTMLElement>('input[type="radio"]:checked') ?? root;
      target.focus();
      if (document.activeElement !== target && ++tries < 30) {
        frame = window.requestAnimationFrame(place);
      }
    };
    place();
    return () => {
      window.cancelAnimationFrame(frame);
    };
  }, []);

  const run = (which: 'switch' | 'back', title: string, act: () => Promise<void>) => {
    if (busy !== null) return;
    setBusy(which);
    setFailure(null);
    act().then(
      () => {
        setBusy(null);
      },
      (error: unknown) => {
        const said = describeError(error);
        setBusy(null);
        setFailure({ which, title, detail: said.detail ?? said.title });
      },
    );
  };

  const next = view.nextChange;
  return (
    <div ref={body} tabIndex={-1} className={styles.panel}>
      <p className={styles.state}>{stateText(view)}</p>
      {canSwitch && (
        <>
          <SegmentedControl
            label={t('modes.choose')}
            fill
            value={chosen}
            onChange={(value) => {
              setChosen(value);
              setFailure(null);
            }}
            options={MODES.map((mode) => ({
              value: mode,
              label: (
                <span className={styles.option}>
                  <Icon icon={ICONS[mode]} size="sm" />
                  {modeName(mode)}
                </span>
              ),
            }))}
          />
          {/* With no change ahead, "until the schedule changes" would hold for good: no choice to make. */}
          {next !== null && (
            <div className={styles.field}>
              <span id={howLongId} className={styles.label}>
                {t('modes.howLong')}
              </span>
              <RadioGroup
                label={t('modes.howLong')}
                labelledBy={howLongId}
                value={hold}
                onChange={setHold}
                options={[
                  {
                    value: 'schedule',
                    label: t('modes.untilSchedule', { time: whenText(next) }),
                  },
                  { value: 'indefinite', label: t('modes.untilChanged') },
                ]}
              />
            </div>
          )}
          {failure !== null && <ErrorBlock title={failure.title} detail={failure.detail} />}
          <div className={styles.actions}>
            <Button
              variant="primary"
              busy={busy === 'switch'}
              onClick={() => {
                run('switch', t('modes.notSwitched'), () =>
                  onSwitch(chosen, next === null ? 'schedule' : hold),
                );
              }}
            >
              {failure?.which === 'switch'
                ? t('modes.tryAgain')
                : t('modes.switchTo', { mode: modeName(chosen) })}
            </Button>
            {view.manual !== null && (
              <Button
                variant="link"
                busy={busy === 'back'}
                onClick={() => {
                  run('back', t('modes.notBack'), onBack);
                }}
              >
                {t('modes.backToSchedule')}
              </Button>
            )}
          </div>
        </>
      )}
    </div>
  );
}

export interface ModeButtonViewProps extends ModePanelProps {
  /** A phone: the icon alone and a bottom sheet; wider, the icon and the name and a popover. */
  phone: boolean;
}

/**
 * The top bar's mode button, drawn from an answer (the design-system page draws it with no
 * server): a borderless button with the mode's icon and name (the icon alone on a phone, a 44 px
 * target), its tooltip the reason. It is never drawn as a status: no dot, no warning tone.
 */
export function ModeButtonView({ view, phone, ...panel }: ModeButtonViewProps) {
  const { t } = useTranslation('core');
  const stateText = useModeStateText();
  const panelId = useId();
  const root = useRef<HTMLSpanElement>(null);
  const [trigger, setTrigger] = useState<HTMLButtonElement | null>(null);
  const [open, setOpen] = useState(false);
  const close = useCallback(
    (byKeyboard: boolean) => {
      setOpen(false);
      if (byKeyboard) trigger?.focus();
    },
    [trigger],
  );
  useDismiss(open && !phone, root, close);

  const modeName = useModeName();
  const mode = asMode(view.active.mode);
  const name = modeName(mode);
  // The popup closes once Bullseye has taken the change; a refusal keeps it open.
  const content = (
    <ModePanel
      view={view}
      canSwitch={panel.canSwitch}
      onSwitch={async (to, hold) => {
        await panel.onSwitch(to, hold);
        close(true);
      }}
      onBack={async () => {
        await panel.onBack();
        close(true);
      }}
    />
  );

  return (
    <span ref={root} className={styles.root}>
      <button
        ref={setTrigger}
        type="button"
        className={styles.button}
        aria-label={t('modes.button', { mode: name })}
        title={stateText(view)}
        aria-expanded={open}
        aria-controls={open ? panelId : undefined}
        aria-haspopup="dialog"
        onClick={() => {
          setOpen((was) => !was);
        }}
      >
        <Icon icon={ICONS[mode]} size="sm" />
        {!phone && <span className={styles.name}>{name}</span>}
      </button>
      {open && phone && (
        <BottomSheet
          title={t('modes.title')}
          onClose={() => {
            close(true);
          }}
        >
          {content}
        </BottomSheet>
      )}
      {open && !phone && (
        <Popover
          anchor={trigger}
          id={panelId}
          placement="bottom-end"
          role="dialog"
          aria-label={t('modes.title')}
          className={styles.popover}
          onTabOut={() => {
            close(true);
          }}
        >
          <h2 className={styles.title}>{t('modes.title')}</h2>
          {content}
        </Popover>
      )}
    </span>
  );
}

/**
 * The top bar's mode button (Home and Away), before the health indicator. Everyone sees the mode;
 * a user with `switchMode` switches it from the popup. Nothing is drawn until Bullseye has said
 * which mode is on.
 */
export function ModeButton() {
  const api = useApi();
  const { data, apply } = useModes();
  const { has } = usePermissions();
  const phone = useMediaQuery(PHONE_QUERY);
  if (data === null) return null;
  return (
    <ModeButtonView
      view={data}
      phone={phone}
      canSwitch={has('switchMode')}
      onSwitch={async (mode, hold) => {
        apply(await api.switchMode(mode, hold));
      }}
      onBack={async () => {
        apply(await api.backToSchedule());
      }}
    />
  );
}
