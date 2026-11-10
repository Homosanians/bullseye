import { useTranslation } from 'react-i18next';
import { ToggleChip } from '../../components/ToggleChip';
import { REPLAY_LAYERS, layerWords, type ReplayLayers } from './replayLayers';
import styles from './replayOverlay.module.css';

/** The overlay's layers as a wrap of chips, one per layer, each on or off (the panel hosts it, 9b). */
export function ReplayLayerChips({
  layers,
  onChange,
}: {
  layers: ReplayLayers;
  onChange: (layers: ReplayLayers) => void;
}) {
  const { t } = useTranslation('core');
  return (
    <div className={styles.chips} role="group" aria-label={t('analysisReplay.layer.all')}>
      {REPLAY_LAYERS.map((layer) => (
        <ToggleChip
          key={layer}
          pressed={layers[layer]}
          onPress={() => {
            onChange({ ...layers, [layer]: !layers[layer] });
          }}
        >
          {layerWords(t, layer)}
        </ToggleChip>
      ))}
    </div>
  );
}
