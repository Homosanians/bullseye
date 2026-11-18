import { render, screen } from '@testing-library/react';
import { expect, test, vi } from 'vitest';
import type { ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import type { SmartSearchObject } from '../../api/types';
import type { ReadPlace } from '../searchFilters';
import { READ } from './reads';

const OBJECT: SmartSearchObject = {
  attributes: [
    {
      attribute: 'upper_color',
      value: 'red',
      confidence: 0.9,
      word: 'strong',
      model: 'm',
      modelVersion: '1',
    },
    {
      attribute: 'upper_color',
      value: 'blue',
      confidence: 0.6,
      word: 'good',
      model: 'm',
      modelVersion: '1',
    },
    {
      attribute: 'lower_color',
      value: 'black',
      confidence: 0.3,
      word: null,
      model: 'm',
      modelVersion: '1',
    },
    {
      attribute: 'direction',
      value: 'left',
      confidence: 1,
      word: 'strong',
      model: 'box_path',
      modelVersion: '1',
    },
  ],
  vector: { model: 'm', modelVersion: '1' },
};

function draw(place: ReadPlace, label: string | null = 'person') {
  const getSmartSearchObject = vi.fn(() => Promise.resolve(OBJECT));
  const api = { getSmartSearchObject } as unknown as ApiClient;
  render(
    <ApiContext.Provider value={api}>
      <READ.Read
        objectId="o-1"
        label={label}
        source="server_analytics"
        kind="person"
        cameraName="Gate"
        place={place}
      />
    </ApiContext.Provider>,
  );
  return getSmartSearchObject;
}

test("the event's details say what was read, in the module's words, each attribute once", async () => {
  draw('details');
  expect(await screen.findByText('Red, strong')).toBeInTheDocument();
  expect(screen.getByText('Top colour')).toBeInTheDocument();
  // The way it went comes from its path: no "how sure". A value under the bar is not said.
  expect(screen.getByText('To the left')).toBeInTheDocument();
  expect(screen.queryByText(/Blue/)).toBeNull();
  expect(screen.queryByText('Bottom colour')).toBeNull();
});

test('nothing is asked for a feed row, or for a track it does not describe', () => {
  expect(draw('feed')).not.toHaveBeenCalled();
  expect(draw('details', 'animal')).not.toHaveBeenCalled();
});

test('it owns no event: the detection stays the one item of its track', () => {
  expect(READ.owns('server_analytics', 'appearance')).toBe(false);
});
