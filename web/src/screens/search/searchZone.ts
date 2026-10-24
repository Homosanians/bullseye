import { browserZone } from '../zoneClock';

/**
 * The zone the Search screen tells its days in. The browser's until the box's zone is wired in
 * (Task 10 switches this one function); every day boundary of the screen goes through it.
 */
export function searchZone(): string {
  return browserZone();
}
