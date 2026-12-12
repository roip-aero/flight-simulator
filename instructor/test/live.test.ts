import assert from 'node:assert/strict'
import { test } from 'node:test'
import { appendTrack, eventText, groundSpeed, hasPosition, modeName, type Point, type Telemetry } from '../src/live.ts'

test('mode numbers are named, unknown ones still shown', () => {
  assert.equal(modeName(21), 'QRTL')
  assert.equal(modeName(99), 'Mode 99')
})

test('events read as plain words', () => {
  const e = { utc: '', elapsedSeconds: 0, gcsNumber: null }
  assert.equal(eventText({ ...e, kind: 'cgf-moving', detail: 'Truck 1' }), 'entity moving · Truck 1')
  assert.equal(
    eventText({ ...e, gcsNumber: 1, kind: 'malfunction-on', detail: 'DatalinkLoss (injected)' }),
    'GCS 1: malfunction on · Datalink loss (injected)',
  )
  assert.equal(eventText({ ...e, kind: 'class-paused', detail: '' }), 'class paused')
})

test('ground speed ignores climb', () => {
  assert.equal(groundSpeed({ velocityNorthMps: 3, velocityEastMps: 4, velocityDownMps: 9 } as Telemetry), 5)
})

test('a track skips missing positions and standing still', () => {
  const start: Point = { lat: 32.41, lon: -111.21, altM: 619 }
  let track = appendTrack([], { lat: 0, lon: 0, altM: 0 })
  assert.equal(track.length, 0)
  assert.equal(hasPosition(0, 0), false)
  track = appendTrack(track, start)
  assert.equal(appendTrack(track, { ...start, lat: 32.41001 }), track)
  assert.equal(appendTrack(track, { ...start, altM: 650 }).length, 2) // climbing straight up counts
  assert.equal(appendTrack(track, { ...start, lat: 32.411 }).length, 2)
})

test('a very long track is thinned and keeps its start', () => {
  let track: Point[] = []
  for (let i = 0; i < 5000; i++) track = appendTrack(track, { lat: 32 + i * 0.0001, lon: -111, altM: 700 })
  assert.ok(track.length <= 4000)
  assert.equal(track[0].lat, 32)
  assert.equal(track.at(-1)!.lat, 32 + 4999 * 0.0001)
})
