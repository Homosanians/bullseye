import {
  createContext,
  useContext,
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  useSyncExternalStore,
  type ReactNode,
} from 'react';
import { useApi } from '../../api/context';
import { settingDefault } from '../../api/settingDefaults';
import { SaveBar, type SettingPlace } from './SectionForm';
import { ownsPath, useSettingsScope, type SettingsScope } from './useSettingsScope';

/*
 * Each camera's own settings layer on a page of the global settings, saved with the page's one
 * Save bar (a setting in a table joins the screen's Save bar). The Intelligence
 * page's camera table and Settings › Modules' camera lists both use it.
 */

const CameraScopes = createContext<ReadonlyMap<string, SettingsScope>>(new Map());

/** The settings layer of one camera on this page; undefined until its layer is drawn. */
export const useCameraScope = (camera: string) => useContext(CameraScopes).get(camera);

/** Every camera's layer on this page, by camera id. */
export const useCameraScopes = () => useContext(CameraScopes);

/** Whether a camera holds its own value of a setting, with its unsaved edit: a draft, or a stored camera value. */
export const ownAtCamera = (camera: SettingsScope, path: string) => {
  const edit = camera.draft[path];
  return edit ? !edit.inherit : camera.stored(path)?.source === 'camera';
};

/** The layers as they were last drawn, by camera id: each camera's layer writes its own, the page reads them all. */
interface LayerStore {
  read: () => ReadonlyMap<string, SettingsScope>;
  subscribe: (onChange: () => void) => () => void;
  put: (camera: string, scope: SettingsScope) => void;
  remove: (camera: string) => void;
}

function createLayerStore(): LayerStore {
  let layers: ReadonlyMap<string, SettingsScope> = new Map();
  const listeners = new Set<() => void>();
  const become = (next: ReadonlyMap<string, SettingsScope>) => {
    layers = next;
    for (const listener of listeners) listener();
  };
  return {
    read: () => layers,
    subscribe: (onChange) => {
      listeners.add(onChange);
      return () => {
        listeners.delete(onChange);
      };
    },
    put: (camera, scope) => {
      become(new Map(layers).set(camera, scope));
    },
    remove: (camera) => {
      const next = new Map(layers);
      next.delete(camera);
      become(next);
    },
  };
}

/** One camera's layer. It draws nothing: it stands beside the page, so a camera more moves nothing in it. */
function CameraLayer({
  camera,
  global,
  ownPaths,
  onSaved,
  store,
}: {
  camera: string;
  global: SettingsScope;
  ownPaths: readonly string[];
  onSaved?: () => void;
  store: LayerStore;
}) {
  const api = useApi();
  const scope = useSettingsScope({
    layer: 'camera',
    load: () => api.getCameraSettings(camera),
    update: (request) => api.updateCameraSettings(camera, request),
    ownPaths,
    inheritedValue: (path) => {
      const value = global.stored(path);
      return value === undefined ? settingDefault(path) : value.value;
    },
    inheritedSettled: (path) => global.draft[path] === undefined,
    // The page's one Save bar saves the global layer with this one.
    inheritedChanging: (path) => global.changed([path]).length > 0,
    onSaved,
  });
  // Before the browser paints, so a field typed in never shows the value before the key.
  useLayoutEffect(() => {
    store.put(camera, scope);
  }, [store, camera, scope]);
  useLayoutEffect(
    () => () => {
      store.remove(camera);
    },
    [store, camera],
  );
  return null;
}

/** Gives the page the layers, in the order of `cameras`: the Save bar counts, saves and names them in it. */
function LayersContext({
  cameras,
  store,
  children,
}: {
  cameras: readonly string[];
  store: LayerStore;
  children: ReactNode;
}) {
  const layers = useSyncExternalStore(store.subscribe, store.read);
  const value = useMemo(
    () =>
      new Map(
        cameras.flatMap((camera) => {
          const scope = layers.get(camera);
          return scope === undefined ? [] : [[camera, scope] as const];
        }),
      ),
    [cameras, layers],
  );
  return <CameraScopes value={value}>{children}</CameraScopes>;
}

/**
 * Each camera's layer for everything under it. `ownPaths` are the paths the page edits per camera.
 * The layers stand beside the page, never around it: the cameras come after the page is drawn, and
 * a layer around it would draw it anew, dropping the focus and what is typed. Only `LayersContext`
 * reads the store: a layer is new each time it is drawn, so one that heard its own writes would
 * never stop.
 */
export function CameraScopesProvider({
  cameras,
  global,
  ownPaths,
  onSaved,
  children,
}: {
  cameras: readonly string[];
  global: SettingsScope;
  ownPaths: readonly string[];
  onSaved?: () => void;
  children: ReactNode;
}) {
  const [store] = useState(createLayerStore);
  return (
    <>
      {cameras.map((camera) => (
        <CameraLayer
          key={camera}
          camera={camera}
          global={global}
          ownPaths={ownPaths}
          onSaved={onSaved}
          store={store}
        />
      ))}
      <LayersContext cameras={cameras} store={store}>
        {children}
      </LayersContext>
    </>
  );
}

/**
 * The page's one Save bar: the global layer and every camera's own layer under the provider,
 * counted, saved and discarded together. It tells the page how many camera changes it holds, for
 * the warning on leaving.
 */
export function LayersSaveBar({
  scope,
  names,
  places,
  ownPaths,
  onDirty,
  hidden,
  variant = 'page',
}: {
  scope: SettingsScope;
  names: ReadonlyMap<string, string>;
  places: Readonly<Record<string, SettingPlace>>;
  /** The global paths the page draws: a refusal of another is listed as a link to its page. */
  ownPaths: readonly string[];
  onDirty?: (count: number) => void;
  /** While a settings search shows: the page stays, its edits kept, and the area's bar shows. */
  hidden: boolean;
  /** `panel`: in a side panel's footer (a modal panel on a phone, over the page's own bar). */
  variant?: 'page' | 'panel';
}) {
  const cameras = [...useContext(CameraScopes).entries()].map(([id, camera]) => ({
    scope: camera,
    name: names.get(id) ?? id,
  }));
  const count = cameras.reduce((sum, camera) => sum + camera.scope.changed().length, 0);
  const report = useRef(onDirty);
  useEffect(() => {
    report.current = onDirty;
  });
  useEffect(() => {
    report.current?.(count);
  }, [count]);
  useEffect(
    () => () => {
      report.current?.(0);
    },
    [],
  );
  if (scope.settings === null || hidden) return null;
  return (
    <SaveBar
      scope={scope}
      names={names}
      places={places}
      isHere={(path) => ownsPath(ownPaths, path)}
      alsoSaves={cameras}
      variant={variant}
    />
  );
}
