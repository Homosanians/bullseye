import { ListChecks } from 'lucide-react';
import { useMemo, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import type { PtzPreset } from '../../api/types';
import { Icon } from '../../components/Icon';
import { StageMenuButton } from '../StageMenuButton';
import { actionText } from './PtzPanel';
import styles from './ptz.module.css';
import type { PtzControl } from './usePtz';

/** The menu lists this many presets; more are behind "All presets…". */
export const MENU_PRESETS = 20;
export const ALL_PRESETS_LABEL = 'All presets…';
const ALL = '\u0000all';
const NONE = '\u0000none';

/**
 * The Presets button of the overlay. A click shows or hides the presets window, as it always did. Resting the pointer
 * on it (or Enter or Up from the keyboard) opens a short menu above it with the camera's presets: one pick goes there,
 * with the lease and the permission of any other move. The presets are read from the camera each time the menu opens.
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
  const [presets, setPresets] = useState<PtzPreset[] | null>(null);
  /** The newest reading wins. */
  const reading = useRef(0);
  const going = useRef(false);

  const read = () => {
    reading.current += 1;
    const mine = reading.current;
    setPresets(null);
    api.listPtzPresets(deviceId).then(
      (answer) => {
        if (mine === reading.current) setPresets(answer.presets);
      },
      () => {
        if (mine === reading.current) setPresets([]);
      },
    );
  };

  const options = useMemo(() => {
    if (presets === null) return [{ value: NONE, label: 'Reading presets…' }];
    // A preset the camera no longer has cannot be gone to.
    const usable = presets.filter((preset) => !preset.missing);
    const listed = usable.slice(0, MENU_PRESETS).map((preset) => ({
      value: preset.key,
      label: preset.name,
    }));
    if (usable.length > MENU_PRESETS || usable.length === 0) {
      return [...listed, { value: ALL, label: ALL_PRESETS_LABEL }];
    }
    return listed;
  }, [presets]);

  const choose = (value: string) => {
    if (value === NONE) return;
    if (value === ALL) {
      onOpenPanel();
      return;
    }
    const preset = presets?.find((each) => each.key === value);
    if (!preset || blocked || going.current) return;
    going.current = true;
    api.goToPtzPreset(deviceId, preset.key).then(
      (result) => {
        going.current = false;
        setNotice(result.ok && result.verified ? null : actionText(result, preset.name));
      },
      (error: unknown) => {
        going.current = false;
        fail(error);
      },
    );
  };

  return (
    <StageMenuButton
      className={styles.ptzPresetsButton}
      label="Presets"
      title="Presets: click shows or hides the list; rest the pointer or press Up for a short menu"
      menuLabel="Presets"
      options={options}
      value=""
      plain
      toggled={panelOpen}
      longPress={false}
      enterOpens
      onOpen={read}
      onChoose={choose}
      onPress={onTogglePanel}
    >
      <Icon icon={ListChecks} />
      <span>Presets</span>
    </StageMenuButton>
  );
}
