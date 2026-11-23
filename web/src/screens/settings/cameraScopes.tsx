import { createContext, useContext, useEffect, useMemo, useRef, type ReactNode } from 'react';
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

/** The settings layer of one camera on this page; undefined until its provider is drawn. */
export const useCameraScope = (camera: string) => useContext(CameraScopes).get(camera);

/** Every camera's layer on this page, by camera id. */
export const useCameraScopes = () => useContext(CameraScopes);

/** Whether a camera holds its own value of a setting, with its unsaved edit: a draft, or a stored camera value. */
export const ownAtCamera = (camera: SettingsScope, path: string) => {
  const edit = camera.draft[path];
  return edit ? !edit.inherit : camera.stored(path)?.source === 'camera';
};

function CameraScope({
  camera,
  global,
  ownPaths,
  onSaved,
  children,
}: {
  camera: string;
  global: SettingsScope;
  ownPaths: readonly string[];
  onSaved?: () => void;
  children: ReactNode;
}) {
  const api = useApi();
  const parent = useContext(CameraScopes);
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
  const value = useMemo(() => new Map(parent).set(camera, scope), [parent, camera, scope]);
  return <CameraScopes value={value}>{children}</CameraScopes>;
}

/** Each camera's layer for everything under it. `ownPaths` are the paths the page edits per camera. */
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
  const [first, ...rest] = cameras;
  if (first === undefined) return children;
  return (
    <CameraScope key={first} camera={first} global={global} ownPaths={ownPaths} onSaved={onSaved}>
      <CameraScopesProvider cameras={rest} global={global} ownPaths={ownPaths} onSaved={onSaved}>
        {children}
      </CameraScopesProvider>
    </CameraScope>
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
