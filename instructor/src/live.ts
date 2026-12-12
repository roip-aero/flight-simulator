// What the host reports about a running class (mirrors host/UavTrainer.Runtime) and the pure helpers for showing it.
import { MALFUNCTIONS, type CgfModel, type Lesson, type MalfunctionKind, type Weather } from './lesson.ts'

export type ClassState = 'Created' | 'Running' | 'Paused' | 'Ended'

export type Telemetry = {
  customMode: number
  armed: boolean
  latitudeDeg: number
  longitudeDeg: number
  altitudeMslM: number
  relativeAltitudeM: number
  velocityNorthMps: number
  velocityEastMps: number
  velocityDownMps: number
  headingDeg: number
  batteryVolts: number | null
}
export type GcsLive = { gcsNumber: number; telemetry: Telemetry; linkDropped: boolean }
export type ActiveMalfunction = {
  id: string
  gcsNumber: number
  kind: MalfunctionKind
  motorIndex: number | null
  sinceSeconds: number
  scheduled: boolean
  expiresAtSeconds: number | null
}
export type EntityState = {
  id: string
  name: string
  model: CgfModel
  latitudeDeg: number
  longitudeDeg: number
  altitudeMslM: number
  headingDeg: number
  speedMps: number
  status: 'Waiting' | 'Moving' | 'Arrived'
}
export type ClassLive = {
  classId: string
  state: ClassState
  elapsedSeconds: number
  gcs: GcsLive[]
  activeMalfunctions: ActiveMalfunction[]
  weather: Weather
  entities: EntityState[]
}
export type RuntimeEvent = { utc: string; elapsedSeconds: number; kind: string; gcsNumber: number | null; detail: string }
export type LiveUpdate = { live: ClassLive; events: RuntimeEvent[] }
export type TrainingClass = { id: string; lesson: Lesson; gcs: { number: number }[]; state: ClassState }
export type Point = { lat: number; lon: number; altM: number }

// ArduPlane flight mode numbers.
const MODES: Record<number, string> = {
  0: 'Manual', 1: 'Circle', 2: 'Stabilize', 3: 'Training', 4: 'Acro', 5: 'FBWA', 6: 'FBWB', 7: 'Cruise',
  8: 'Autotune', 10: 'Auto', 11: 'RTL', 12: 'Loiter', 13: 'Takeoff', 15: 'Guided', 17: 'QStabilize',
  18: 'QHover', 19: 'QLoiter', 20: 'QLand', 21: 'QRTL', 22: 'QAutotune', 23: 'QAcro', 25: 'Loiter to QLand',
}
export const modeName = (mode: number) => MODES[mode] ?? `Mode ${mode}`

/** An event as a line in the instructor's log. */
export function eventText(e: RuntimeEvent): string {
  const what = e.kind.replace(/^cgf-/, 'entity ').replaceAll('-', ' ')
  const detail = e.detail.replace(/^[A-Z][A-Za-z]+/, (kind) => MALFUNCTIONS[kind as MalfunctionKind] ?? kind)
  return `${e.gcsNumber === null ? '' : `GCS ${e.gcsNumber}: `}${what}${detail && ` · ${detail}`}`
}

/** False until SITL's estimator has a position; before that it reports 0, 0. */
export const hasPosition = (lat: number, lon: number) => Math.abs(lat) > 0.01 || Math.abs(lon) > 0.01

export const groundSpeed = (t: Telemetry) => Math.hypot(t.velocityNorthMps, t.velocityEastMps)

const MIN_STEP_DEG = 0.00003 // about 3 m
const MAX_POINTS = 4000

/** Adds a point to a track, returning the same array when the UAV has hardly moved. */
export function appendTrack(track: Point[], p: Point): Point[] {
  // SITL reports altitude 0 until its estimator has one.
  if (!hasPosition(p.lat, p.lon) || p.altM === 0) return track
  const last = track.at(-1)
  if (last && Math.abs(last.lat - p.lat) < MIN_STEP_DEG && Math.abs(last.lon - p.lon) < MIN_STEP_DEG && Math.abs(last.altM - p.altM) < 3)
    return track
  const next = [...track, p]
  // Thin the older half instead of losing where the flight started.
  return next.length > MAX_POINTS ? next.filter((_, i) => i > MAX_POINTS / 2 || i % 2 === 0) : next
}
