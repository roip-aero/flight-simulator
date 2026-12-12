// A recorded class (mirrors host/UavTrainer.Runtime/RecordingStore.cs) and the pure helpers that replay it.
import type { CgfModel } from './lesson.ts'
import type { RuntimeEvent } from './live.ts'

export type TrackSample = {
  elapsedSeconds: number
  gcsNumber: number
  latitudeDeg: number
  longitudeDeg: number
  altitudeMslM: number
  headingDeg: number
  mode: number
  armed: boolean
  batteryVolts: number | null
  linkDropped: boolean
}
export type EntitySample = {
  elapsedSeconds: number
  entityId: string
  name: string
  model: CgfModel
  latitudeDeg: number
  longitudeDeg: number
  altitudeMslM: number
  headingDeg: number
  speedMps: number
}
export type Recording = { classId: string; events: RuntimeEvent[]; samples: TrackSample[]; entities: EntitySample[] }

export function groupBy<T, K>(items: T[], key: (item: T) => K): Map<K, T[]> {
  const groups = new Map<K, T[]>()
  for (const item of items) {
    const k = key(item)
    const group = groups.get(k)
    if (group) group.push(item)
    else groups.set(k, [item])
  }
  return groups
}

/** Where the last recorded thing happened, in class seconds. */
export function duration(r: Recording): number {
  return Math.max(0, r.events.at(-1)?.elapsedSeconds ?? 0, r.samples.at(-1)?.elapsedSeconds ?? 0, r.entities.at(-1)?.elapsedSeconds ?? 0)
}

/** How many samples of a time-ordered series are at or before `t`. */
export function countUntil(series: { elapsedSeconds: number }[], t: number): number {
  let low = 0
  let high = series.length
  while (low < high) {
    const mid = (low + high) >> 1
    if (series[mid].elapsedSeconds <= t) low = mid + 1
    else high = mid
  }
  return low
}

type Positioned = { elapsedSeconds: number; latitudeDeg: number; longitudeDeg: number; altitudeMslM: number }

/**
 * The state at time `t`: the last sample at or before it, with the position moved toward the next one so
 * that replay is smooth between samples. Undefined before the first sample.
 */
export function sampleAt<T extends Positioned>(series: T[], t: number): T | undefined {
  const n = countUntil(series, t)
  if (n === 0) return undefined
  const a = series[n - 1]
  const b = series[n]
  if (!b) return a
  const f = (t - a.elapsedSeconds) / (b.elapsedSeconds - a.elapsedSeconds)
  const mix = (from: number, to: number) => from + (to - from) * f
  return {
    ...a,
    latitudeDeg: mix(a.latitudeDeg, b.latitudeDeg),
    longitudeDeg: mix(a.longitudeDeg, b.longitudeDeg),
    altitudeMslM: mix(a.altitudeMslM, b.altitudeMslM),
  }
}
