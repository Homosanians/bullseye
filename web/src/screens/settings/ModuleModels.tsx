import type { TFunction } from 'i18next';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { ModuleInfo, ModuleModelDownload } from '../../api/types';
import { Button } from '../../components/Button';
import { useSaveFailures } from '../../components/saveFailure';
import { MODULES_CHANGED } from '../../modules/useModules';
import { MODEL_LIBRARY_FAST_MS, modelReason } from './ModelLibrary';

/*
 * The models a module still needs, at its switch: what saving the switch downloads, and the
 * download itself. Every start names the size on screen, and the server takes no other.
 */

/**
 * What an edit of a module's switch says of its models: on for a module that is off, the size its
 * card shows from then on (`SettingsScope` keeps it with the edit); nothing otherwise.
 */
export function downloadsWith(module: ModuleInfo, on: boolean): { downloads?: number } {
  const download = module.modelDownload;
  return on && !module.on && download && !download.running ? { downloads: download.size } : {};
}

/**
 * Reads the modules again every second while the models of one shown here come, and once more after
 * that: the read that says it ended may be from the moment between a model's arrival and its place
 * in the library. Called by what stays on screen when the download ends.
 */
export function useDownloadProgress(modules: readonly ModuleInfo[]) {
  const running = modules.some((module) => module.modelDownload?.running === true);
  const ran = useRef(false);
  useEffect(() => {
    if (!running && !ran.current) return undefined;
    ran.current = true;
    const timer = setInterval(() => {
      if (document.visibilityState === 'hidden') return;
      window.dispatchEvent(new Event(MODULES_CHANGED));
      if (running) return;
      ran.current = false;
      clearInterval(timer);
    }, MODEL_LIBRARY_FAST_MS);
    return () => {
      clearInterval(timer);
    };
  }, [running]);
}

/** Why the last download failed, in one sentence. The address is the catalogue's, so nothing here blames a link. */
export function downloadFailureWords(t: TFunction, reason: string): string {
  switch (reason) {
    case 'NoSpace':
      return t('modelLibrary.reasonNoSpace');
    case 'HashDiffers':
    case 'TooLarge':
      return t('modelLibrary.reasonHashDiffers');
    case 'CutOff':
      return t('modelLibrary.reasonCutOff');
    default:
      return t('tier2.modules.downloadNoAnswer');
  }
}

/** The download's own actions, the foot of the switch's card: Download with its size, or the figure and Stop. */
export function ModuleDownloadActions({
  module,
  download,
  size,
}: {
  module: ModuleInfo;
  download: ModuleModelDownload;
  size: string;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const failures = useSaveFailures();
  const [busy, setBusy] = useState(false);
  const act = (label: string, send: () => Promise<void>) => {
    setBusy(true);
    send()
      .catch((error: unknown) => {
        failures.fail('download', label, modelReason(t, error));
      })
      .finally(() => {
        setBusy(false);
        window.dispatchEvent(new Event(MODULES_CHANGED));
      });
  };
  const percent = download.size === 0 ? 0 : Math.floor((download.done * 100) / download.size);
  const start = t('tier2.modules.downloadModels', { size });

  return (
    <>
      {failures.announcer}
      {download.running ? (
        <>
          {/* The figure on the button, as in the model library: named in full. */}
          <Button disabled aria-busy aria-label={t('modelLibrary.downloadingFigure', { percent })}>
            {t('modelLibrary.installingFigure', { percent })}
          </Button>
          <Button
            variant="text"
            busy={busy}
            saveFailure={failures.of('download')}
            onClick={() => {
              act(t('modelLibrary.stop'), () => api.stopModuleModels(module.id));
            }}
          >
            {t('modelLibrary.stop')}
          </Button>
        </>
      ) : (
        <Button
          busy={busy}
          saveFailure={failures.of('download')}
          onClick={() => {
            act(start, () => api.downloadModuleModels(module.id, download.size));
          }}
        >
          {start}
        </Button>
      )}
    </>
  );
}
