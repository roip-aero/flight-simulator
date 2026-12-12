import assert from 'node:assert/strict'
import { test } from 'node:test'
import { formatClock, fromLocalInput, newLesson, parseClock, toLocalInput, uuid } from '../src/lesson.ts'

test('class clock round-trips and rejects junk', () => {
  assert.equal(formatClock(360), '06:00')
  assert.equal(parseClock('06:00'), 360)
  assert.equal(parseClock('1:5'), 65)
  assert.equal(parseClock('2'), 120)
  assert.equal(parseClock('1:75'), null)
  assert.equal(parseClock('soon'), null)
  assert.equal(parseClock(''), null)
})

test('sim time is edited as Marana local time (UTC-7)', () => {
  assert.equal(toLocalInput('2026-09-01T17:00:00Z'), '2026-09-01T10:00')
  assert.equal(fromLocalInput('2026-09-01T20:30'), '2026-09-02T03:30:00.000Z')
  assert.equal(fromLocalInput(''), null)
})

test('a new lesson starts at KAVQ at 10:00 local', () => {
  const l = newLesson(new Date('2026-12-12T12:00:00Z'))
  assert.equal(l.home.name, 'KAVQ')
  assert.equal(toLocalInput(l.simTimeUtc), '2026-12-12T10:00')
})

test('ids are version 4 uuids', () => {
  assert.match(uuid(), /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/)
  assert.notEqual(uuid(), uuid())
})
