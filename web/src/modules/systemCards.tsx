import type { ComponentType, JSX } from 'react';
import { ModuleGate } from './ModuleGate';

/*
 * What a module adds to the System page: each module's folder may have a `systemCard.tsx`
 * exporting `SystemCard`, drawn after the core's cards while the module is on. The
 * core names no module: the page asks here, and the cards are found by file, so adding one adds
 * no import to the core. The card decides who sees it (an administrator, say) and what it asks.
 */

export interface SystemCardProps {
  /** The cameras the page shows, by id and name. */
  cameras: readonly { id: string; name: string }[];
}

export type SystemCardComponent = ComponentType<SystemCardProps>;

interface CardFile {
  SystemCard?: SystemCardComponent;
}

/** The cards of the folders that export one, by folder name, in folder order; a deeper file is no module's. */
export function cardsFrom(
  files: Readonly<Record<string, CardFile>>,
): readonly (readonly [string, SystemCardComponent])[] {
  return Object.entries(files)
    .toSorted(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))
    .flatMap(([file, { SystemCard }]) => {
      const id = /^\.\/([^/]+)\/systemCard\.tsx$/.exec(file)?.[1];
      return id && SystemCard ? [[id, SystemCard] as const] : [];
    });
}

const CARDS = cardsFrom(import.meta.glob<CardFile>('./*/systemCard.tsx', { eager: true }));

/** The modules' cards on the System page, each only while its module is on. */
export function SystemCardSlots({ cameras }: SystemCardProps): JSX.Element {
  return (
    <>
      {CARDS.map(([id, Card]) => (
        <ModuleGate key={id} module={id}>
          <Card cameras={cameras} />
        </ModuleGate>
      ))}
    </>
  );
}
