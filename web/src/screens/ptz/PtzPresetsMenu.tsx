import { ListChecks } from 'lucide-react';
import { useMemo, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import type { PtzPreset } from '../../api/types';
import { Icon } from '../../components/Icon';
import type { ListMenuOption } from '../../components/ListMenu';
import styles from '../screens.module.css';
import { StageMenuButton } from '../StageMenuButton';
import { actionText } from './PtzPanel';
import { readCachedPresets, writeCachedPresets } from './presetCache';
import { BUSY_NOTICE, type PtzControl } from './usePtz';

/** The menu lists this many presets; more are behind "All presets…". */
export const MENU_PRESETS = 20;
export const ALL_PRESETS_LABEL = 'All presets…';
const ALL = '\u0000all';
const BLOCKED = '\u0000blocked';

/**
 * The Presets button of the stage bar (before the pause button). A click shows or hides the presets window, as it always did. Resting the pointer
 * on it (or Enter or Up from the keyboard) opens a short menu above it with the camera's presets: one pick goes there,
 * with the lease and the permission of any other move. The cached list shows at once and is read from the camera again, in the background, each time the menu opens.
 * On a touch screen the button only taps.
 */
export function PtzPresetsMenu({
  control,
  panelOpen,
  onTogglePanel,
  onOpenPanel,
}: {
  control: PtzControl;
  panelOpen: boolean;
  onTogglePanel: () => void;
  onOpenPanel: () => void;
}) {
  const api = useApi();
  const { deviceId, blocked, fail, setNotice } = control;
  const [presets, setPresets] = useState<PtzPreset[] | null>(() => readCachedPresets(deviceId));
  /** The newest reading wins. */
  const reading = useRef(0);
  const [going, setGoing] = useState(false);

  const read = () => {
    reading.current += 1;
    const mine = reading.current;
    // Stale while revalidate: what was read last is shown at once, with no spinner, and replaced when the camera answers.
    const cached = readCachedPresets(deviceId);
    if (cached !== null) setPresets(cached);
    else setPresets(null);
    api.listPtzPresets(deviceId).then(
      (answer) => {
        if (mine !== reading.current) return;
        setPresets(answer.presets);
        writeCachedPresets(deviceId, answer.presets);
      },
      () => {
        if (mine === reading.current && cached === null) setPresets([]);
      },
    );
  };

  const options = useMemo(() => {
    // A first read (no cache) lists only the way to the window, never a loading row (README rule 24).
    if (presets === null) return [{ value: ALL, label: ALL_PRESETS_LABEL }];
    // A preset the camera no longer has cannot be gone to. While the camera is held by someone else, or a go is on its
    // way, the rows are shown off and the reason is the first row: a pick would otherwise only close the menu.
    const off = blocked || going;
    const usable = presets.filter((preset) => !preset.missing);
    // Slot first, then the name, as in the window; a position has no slot, and keeps the column empty when others have one.
    const slots = usable.some((preset) => preset.token !== null);
    const listed: ListMenuOption[] = usable.slice(0, MENU_PRESETS).map((preset) => ({
      value: preset.key,
      label: preset.name,
      ...(slots ? { lead: preset.token ?? '' } : {}),
      disabled: off,
    }));
    if (usable.length > MENU_PRESETS || usable.length === 0) {
      listed.push({ value: ALL, label: ALL_PRESETS_LABEL });
    }
    if (blocked) listed.unshift({ value: BLOCKED, label: BUSY_NOTICE, disabled: true });
    return listed;
  }, [presets, blocked, going]);

  const choose = (value: string) => {
    if (value === BLOCKED) return;
    if (value === ALL) {
      onOpenPanel();
      return;
    }
    const preset = presets?.find((each) => each.key === value);
    if (!preset || blocked || going) return;
    setGoing(true);
    api.goToPtzPreset(deviceId, preset.key).then(
      (result) => {
        setGoing(false);
        setNotice(result.ok && result.verified ? null : actionText(result, preset.name));
        // A camera with no way home is position unknown once moved: Live says so with the capabilities read again.
        if (control.caps?.noWayHome === true) control.reload();
      },
      (error: unknown) => {
        setGoing(false);
        fail(error);
      },
    );
  };

  return (
    <StageMenuButton
      label="Presets"
      title="Presets: click shows or hides the list; rest the pointer or press Up for a short menu"
      menuLabel="Presets"
      options={options}
      value=""
      plain
      icon
      alignToRoom
      menuClassName={styles.presetMenu}
      toggled={panelOpen}
      longPress={false}
      enterOpens
      onOpen={read}
      onChoose={choose}
      onPress={onTogglePanel}
    >
      <Icon icon={ListChecks} />
    </StageMenuButton>
  );
}
