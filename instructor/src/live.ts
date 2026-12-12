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
export type TrainingClass = {
  id: string
  lesson: Lesson
  gcs: { number: number }[]
  state: ClassState
  createdUtc: string
  startedUtc: string | null
}
export type Point = { lat: number; lon: number; altM: number }

const GCS_COLORS = ['cyan', 'magenta', 'lime'] as const
export const gcsColor = (gcsNumber: number) => GCS_COLORS[(gcsNumber - 1) % GCS_COLORS.length]

/** Ground speed from recorded positions (the recording holds no velocity): over the two seconds up to `t`. */
export function groundSpeedOf(series: { elapsedSeconds: number; latitudeDeg: number; longitudeDeg: number }[], t: number): number {
  let b: (typeof series)[number] | undefined
  for (let i = series.length - 1; i >= 0; i--) {
    const s = series[i]
    if (s.elapsedSeconds > t) continue
    b ??= s
    if (b.elapsedSeconds - s.elapsedSeconds >= 2) {
      const north = (b.latitudeDeg - s.latitudeDeg) * 111_320
      const east = (b.longitudeDeg - s.longitudeDeg) * 111_320 * Math.cos((b.latitudeDeg * Math.PI) / 180)
      return Math.hypot(north, east) / (b.elapsedSeconds - s.elapsedSeconds)
    }
  }
  return 0
}

// ArduPlane flight mode numbers.
const MODES: Record<number, string> = {
  0: 'Manual', 1: 'Circle', 2: 'Stabilize', 3: 'Training', 4: 'Acro', 5: 'FBWA', 6: 'FBWB', 7: 'Cruise',
  8: 'Autotune', 10: 'Auto', 11: 'RTL', 12: 'Loiter', 13: 'Takeoff', 15: 'Guided', 17: 'QStabilize',
  18: 'QHover', 19: 'QLoiter', 20: 'QLand', 21: 'QRTL', 22: 'QAutotune', 23: 'QAcro', 25: 'Loiter to QLand',
}
export const modeName = (mode: number) => MODES[mode] ?? `Mode ${mode}`

/** An event as a line in the instructor's log. */
export function eventText(e: RuntimeEvent): string {
  const detail = e.detail.replace(/^[A-Z][A-Za-z]+/, (kind) => MALFUNCTIONS[kind as MalfunctionKind] ?? kind)
  const who = e.gcsNumber === null ? '' : `GCS ${e.gcsNumber}: `
  if (e.kind.startsWith('cgf-')) return `${who}${detail} ${e.kind.slice(4).replaceAll('-', ' ')}`
  if (e.kind === 'malfunction-on') return `${who}${detail}`
  if (e.kind === 'malfunction-off') return `${who}Ended: ${detail}`
  if (e.kind === 'malfunction-skipped') return `${who}Skipped: ${detail}`
  const what = e.kind === 'weather' ? 'weather changed' : e.kind.replaceAll('-', ' ')
  return `${who}${what[0].toUpperCase()}${what.slice(1)}${detail && ` · ${detail}`}`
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
