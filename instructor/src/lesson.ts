// Lesson model (mirrors host/UavTrainer.Lessons/Model.cs) and the pure helpers the editor needs.

export type Precipitation = 'None' | 'Rain'
export type MalfunctionKind =
  | 'PusherFailure'
  | 'VtolMotorFailure'
  | 'GpsLoss'
  | 'LowBattery'
  | 'DatalinkLoss'
  | 'CameraFailure'
export type CgfModel = 'Truck' | 'Car' | 'Person'
export type CgfTriggerKind = 'AtTime' | 'UavWithinRange'

export type GeoPoint = { lat: number; lon: number }
export type Home = { name: string; lat: number; lon: number; altMslM: number; headingDeg: number }
export type Weather = {
  windSpeedMps: number
  windDirFromDeg: number
  windTurbulence: number
  cloudCoverPct: number
  cloudBaseM: number
  visibilityM: number
  precipitation: Precipitation
}
export type Malfunction = {
  id: string
  gcsNumber: number
  kind: MalfunctionKind
  atSeconds: number | null // null: manual only, the instructor injects it live
  durationSeconds: number | null
  motorIndex: number | null
}
export type CgfTrigger = { kind: CgfTriggerKind; atSeconds: number; rangeKm: number; gcsNumber: number | null }
export type CgfEntity = {
  id: string
  name: string
  model: CgfModel
  path: GeoPoint[]
  speedMps: number
  trigger: CgfTrigger
}
export type Lesson = {
  id: string
  name: string
  home: Home
  simTimeUtc: string
  weather: Weather
  cgfEntities: CgfEntity[]
  malfunctions: Malfunction[]
  waypoints: { lat: number; lon: number; altAglM: number }[]
}

export const MAX_GCS = 3
export const EMPTY_ID = '00000000-0000-0000-0000-000000000000'

export const MALFUNCTIONS: Record<MalfunctionKind, string> = {
  GpsLoss: 'GPS loss',
  PusherFailure: 'Pusher motor failure',
  VtolMotorFailure: 'VTOL motor failure',
  LowBattery: 'Low battery',
  DatalinkLoss: 'Datalink loss',
  CameraFailure: 'Camera failure',
}

// Works on plain http from another PC too, unlike crypto.randomUUID.
export function uuid(): string {
  const b = crypto.getRandomValues(new Uint8Array(16))
  b[6] = (b[6] & 0x0f) | 0x40
  b[8] = (b[8] & 0x3f) | 0x80
  const h = [...b].map((x) => x.toString(16).padStart(2, '0')).join('')
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`
}

// Marana, AZ is UTC-7 all year (no daylight saving).
const LOCAL_OFFSET_MS = -7 * 3600_000

/** "YYYY-MM-DDTHH:mm" at Marana, for a datetime-local input. */
export function toLocalInput(utcIso: string): string {
  return new Date(Date.parse(utcIso) + LOCAL_OFFSET_MS).toISOString().slice(0, 16)
}

export function fromLocalInput(local: string): string | null {
  // Date.parse reads ":00Z" as the year 2000, so check the shape first.
  const t = /^\d{4}-\d\d-\d\dT\d\d:\d\d$/.test(local) ? Date.parse(`${local}:00Z`) : NaN
  return Number.isNaN(t) ? null : new Date(t - LOCAL_OFFSET_MS).toISOString()
}

/** Seconds into the class as "mm:ss". */
export function formatClock(seconds: number): string {
  const s = Math.round(seconds)
  return `${String(Math.floor(s / 60)).padStart(2, '0')}:${String(s % 60).padStart(2, '0')}`
}

/** Accepts "mm:ss" or a number of minutes. */
export function parseClock(text: string): number | null {
  const t = text.trim()
  const m = /^(\d+):([0-5]?\d)$/.exec(t)
  if (m) return Number(m[1]) * 60 + Number(m[2])
  return /^\d+(\.\d+)?$/.test(t) ? Math.round(Number(t) * 60) : null
}

export function newLesson(now = new Date()): Lesson {
  return {
    id: EMPTY_ID,
    name: 'Untitled lesson',
    home: { name: 'KAVQ', lat: 32.4113, lon: -111.2183, altMslM: 619, headingDeg: 120 },
    simTimeUtc: fromLocalInput(`${now.toISOString().slice(0, 10)}T10:00`)!,
    weather: {
      windSpeedMps: 0,
      windDirFromDeg: 0,
      windTurbulence: 0,
      cloudCoverPct: 0,
      cloudBaseM: 3000,
      visibilityM: 20000,
      precipitation: 'None',
    },
    cgfEntities: [],
    malfunctions: [],
    waypoints: [],
  }
}
