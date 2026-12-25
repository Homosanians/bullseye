import type { TFunction } from 'i18next';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { ModuleInfo, ModuleModelDownload } from '../../api/types';
import { Button } from '../../components/Button';
import { useSaveFailures } from '../../components/saveFailure';
import { SettingNote } from '../../components/SettingRow';
import { agreeToDownload, MODULES_CHANGED } from '../../modules/useModules';
import { MODEL_LIBRARY_FAST_MS, modelReason } from './ModelLibrary';

/*
 * The models a module still needs, at its switch: what saving the switch downloads, and the
 * download itself. Nothing here starts one that the admin was not shown the size of.
 */

/**
 * Under an unsaved On of a module without its models: what saving it downloads. While this stands,
 * saving that switch agrees to the download it names; it is taken back when this goes (the switch
 * put back, the page left), so no download starts whose size was not on screen.
 */
export function SaveDownloadsNote({
  module,
  download,
  size,
}: {
  module: ModuleInfo;
  download: ModuleModelDownload;
  size: string;
}) {
  const { t } = useTranslation('core');
  const path = module.switch;
  useEffect(() => agreeToDownload(path), [path]);
  return (
    <SettingNote>{t('tier2.modules.saveDownloads', { count: download.models, size })}</SettingNote>
  );
}

/** Reads the modules again every second while the models of one shown here come. */
export function useDownloadProgress(modules: readonly ModuleInfo[]) {
  const running = modules.some((module) => module.modelDownload?.running === true);
  useEffect(() => {
    if (!running) return undefined;
    const timer = setInterval(() => {
      if (document.visibilityState !== 'hidden') window.dispatchEvent(new Event(MODULES_CHANGED));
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
  useDownloadProgress([module]);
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
            act(start, () => api.downloadModuleModels(module.id));
          }}
        >
          {start}
        </Button>
      )}
    </>
  );
}
