import { act, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, test } from 'vitest';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { BoxTime } from '../api/types';
import { BoxTimeProvider, setBoxFormat, useBoxTime } from './boxTime';

const time = (zone: string): BoxTime => ({
  zone,
  clockFormat: '24h',
  dateFormat: 'dmy',
  now: '2026-10-13T15:05:00Z',
  ntp: { server: '', state: 'ok', offsetMs: 0, answeredAt: null },
});

afterEach(() => {
  setBoxFormat(null);
});

function Controls() {
  const box = useBoxTime();
  return (
    <>
      <p data-testid="zone">{box.time?.zone ?? 'none'}</p>
      <button
        onClick={() => {
          box.refresh();
        }}
      >
        refresh
      </button>
      <button
        onClick={() => {
          box.apply({ zone: 'Asia/Tokyo' });
        }}
      >
        apply
      </button>
    </>
  );
}

test('a saved change is applied at once and the server is asked again', async () => {
  const answers: ((value: BoxTime) => void)[] = [];
  let asked = 0;
  const api = {
    getBoxTime: () => {
      asked += 1;
      return new Promise<BoxTime>((resolve) => answers.push(resolve));
    },
  } as unknown as ApiClient;
  render(
    <ApiContext value={api}>
      <BoxTimeProvider>
        <Controls />
      </BoxTimeProvider>
    </ApiContext>,
  );
  await act(() => {
    answers[0]?.(time('Europe/Berlin'));
    return Promise.resolve();
  });
  expect(screen.getByTestId('zone')).toHaveTextContent('Europe/Berlin');

  act(() => {
    screen.getByText('apply').click();
  });
  expect(screen.getByTestId('zone')).toHaveTextContent('Asia/Tokyo');
  expect(asked).toBe(2);
});

test('an answer to a request sent before a save does not undo the save', async () => {
  const answers: ((value: BoxTime) => void)[] = [];
  const api = {
    getBoxTime: () => new Promise<BoxTime>((resolve) => answers.push(resolve)),
  } as unknown as ApiClient;
  render(
    <ApiContext value={api}>
      <BoxTimeProvider>
        <Controls />
      </BoxTimeProvider>
    </ApiContext>,
  );
  await act(() => {
    answers[0]?.(time('Europe/Berlin'));
    return Promise.resolve();
  });
  // A refresh goes out, then the user saves a new zone, then the old answer arrives.
  act(() => {
    screen.getByText('refresh').click();
  });
  act(() => {
    screen.getByText('apply').click();
  });
  await act(() => {
    answers[1]?.(time('Europe/Berlin'));
    return Promise.resolve();
  });
  expect(screen.getByTestId('zone')).toHaveTextContent('Asia/Tokyo');
  // The request sent after the save is the one that counts.
  await act(() => {
    answers[2]?.(time('Asia/Tokyo'));
    return Promise.resolve();
  });
  await waitFor(() => {
    expect(screen.getByTestId('zone')).toHaveTextContent('Asia/Tokyo');
  });
});
