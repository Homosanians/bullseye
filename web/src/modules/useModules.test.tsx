import { act, cleanup, renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, expect, test } from 'vitest';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { PLATES_MODULE } from '../api/mockPhase1f';
import type { ModuleInfo } from '../api/types';
import { agreeToDownload, settingsSaved, useModules } from './useModules';

/*
 * The module list after a save: read again, never left on an answer older than the save, and the
 * one place where a save the admin was shown the size of starts a download.
 */

afterEach(cleanup);

const plates = (state: ModuleInfo['state']): ModuleInfo => ({
  ...PLATES_MODULE,
  on: state !== 'off',
  onCameras: [],
  state,
  modelDownload: { size: 100, done: 0, models: 2, running: false, failed: null },
});

/** A client whose module reads are answered by hand, oldest first. */
function slowClient() {
  const reads: ((modules: ModuleInfo[]) => void)[] = [];
  const started: string[] = [];
  const api = {
    listModules: () => new Promise<ModuleInfo[]>((resolve) => reads.push(resolve)),
    downloadModuleModels: (id: string) => {
      started.push(id);
      return Promise.resolve();
    },
  } as unknown as ApiClient;
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>{children}</ApiContext>
  );
  const { result } = renderHook(() => useModules(), { wrapper });
  const answer = async (at: number, state: ModuleInfo['state']) => {
    await waitFor(() => {
      expect(reads.length).toBeGreaterThan(at);
    });
    await act(async () => {
      reads[at]?.([plates(state)]);
      await Promise.resolve();
    });
  };
  return { reads, started, answer, state: () => result.current[0]?.state };
}

test('a save while the modules are being read reads them once more, so its answer is not lost', async () => {
  const { answer, state, reads } = slowClient();
  await answer(0, 'off');
  settingsSaved([PLATES_MODULE.switch]);
  settingsSaved([PLATES_MODULE.switch]);
  // The first read left before the second save: it says off, and is not the last word.
  await answer(1, 'off');
  await answer(2, 'needs_models');
  await waitFor(() => {
    expect(state()).toBe('needs_models');
  });
  expect(reads).toHaveLength(3);
});

test('an agreed save starts its download once, only when the server says the module is on', async () => {
  const { answer, started } = slowClient();
  await answer(0, 'off');
  const withdraw = agreeToDownload(PLATES_MODULE.switch);
  settingsSaved([PLATES_MODULE.switch]);
  settingsSaved([PLATES_MODULE.switch]);
  withdraw();
  await answer(1, 'off');
  expect(started).toEqual([]);
  await answer(2, 'needs_models');
  expect(started).toEqual(['plates']);
  await answer(3, 'needs_models');
  expect(started).toEqual(['plates']);
});

test('a save whose size was not on screen starts nothing', async () => {
  const { answer, started } = slowClient();
  await answer(0, 'off');
  agreeToDownload(PLATES_MODULE.switch)();
  settingsSaved([PLATES_MODULE.switch]);
  await answer(1, 'needs_models');
  expect(started).toEqual([]);
});
