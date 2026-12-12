import assert from 'node:assert/strict'
import { test } from 'node:test'
import { countUntil, duration, groupBy, sampleAt, type Recording } from '../src/replay.ts'

const at = (elapsedSeconds: number, latitudeDeg: number) => ({ elapsedSeconds, latitudeDeg, longitudeDeg: -111, altitudeMslM: 600, mode: elapsedSeconds })

test('counts samples up to a time, including one exactly on it', () => {
  const series = [at(1, 0), at(2, 0), at(3, 0)]
  assert.equal(countUntil(series, 0.5), 0)
  assert.equal(countUntil(series, 2), 2)
  assert.equal(countUntil(series, 9), 3)
  assert.equal(countUntil([], 9), 0)
})

test('position is interpolated between samples, the rest comes from the earlier one', () => {
  const series = [at(10, 32), at(12, 33)]
  assert.equal(sampleAt(series, 9), undefined)
  const half = sampleAt(series, 11)!
  assert.equal(half.latitudeDeg, 32.5)
  assert.equal(half.mode, 10)
  assert.equal(sampleAt(series, 20)!.latitudeDeg, 33)
})

test('the replay lasts until the last event or sample', () => {
  const r = { events: [{ elapsedSeconds: 90 }], samples: [{ elapsedSeconds: 89.5 }], entities: [] } as unknown as Recording
  assert.equal(duration(r), 90)
  assert.equal(duration({ events: [], samples: [], entities: [] } as unknown as Recording), 0)
})

test('groups keep their order', () => {
  assert.deepEqual([...groupBy([3, 1, 4, 5], (n) => n % 2)], [[1, [3, 1, 5]], [0, [4]]])
})
