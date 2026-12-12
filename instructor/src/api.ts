import type { Lesson, MalfunctionKind, Weather } from './lesson.ts'
import type { ClassLive, RuntimeEvent, TrainingClass, Point } from './live.ts'
import type { Recording } from './replay.ts'

/** Errors from the host, one per problem, ready to show. */
export class ApiError extends Error {
  errors: string[]
  constructor(errors: string[]) {
    super(errors.join(' '))
    this.errors = errors
  }
}

async function request<T>(url: string, init?: RequestInit): Promise<T> {
  let res: Response
  try {
    res = await fetch(url, init)
  } catch {
    throw new ApiError(['Cannot reach the host. Check that it is running.'])
  }
  if (!res.ok) {
    const body = await res.json().catch(() => null)
    throw new ApiError(body?.errors instanceof Array ? body.errors : [`The host returned ${res.status} ${res.statusText}.`])
  }
  return (res.status === 204 ? undefined : await res.json()) as T
}

const json = (method: string, body: string): RequestInit => ({
  method,
  headers: { 'Content-Type': 'application/json' },
  body,
})

export const listLessons = () => request<Lesson[]>('/api/lessons')
export const createLesson = (l: Lesson) => request<Lesson>('/api/lessons', json('POST', JSON.stringify(l)))
export const updateLesson = (l: Lesson) => request<Lesson>(`/api/lessons/${l.id}`, json('PUT', JSON.stringify(l)))
export const deleteLesson = (id: string) => request<void>(`/api/lessons/${id}`, { method: 'DELETE' })
export const importLesson = (fileText: string) => request<Lesson>('/api/lessons/import', json('POST', fileText))
export const exportUrl = (id: string) => `/api/lessons/${id}/export`

export const createClass = (lessonId: string, gcsCount: number) =>
  request<TrainingClass>('/api/classes', json('POST', JSON.stringify({ lessonId, gcsCount })))
export const getClass = (id: string) => request<TrainingClass>(`/api/classes/${id}`)
export const liveClasses = () => request<ClassLive[]>('/api/live')
export const startClass = (id: string) => request<ClassLive>(`/api/classes/${id}/start`, { method: 'POST' })
export const pauseClass = (id: string) => request<ClassLive>(`/api/classes/${id}/pause`, { method: 'POST' })
export const resumeClass = (id: string) => request<ClassLive>(`/api/classes/${id}/resume`, { method: 'POST' })
export const endClass = (id: string) => request<TrainingClass>(`/api/classes/${id}/end`, { method: 'POST' })
export const getLive = (id: string) => request<ClassLive>(`/api/classes/${id}/live`)
export const getEvents = (id: string) => request<RuntimeEvent[]>(`/api/classes/${id}/events`)
export const listClasses = () => request<TrainingClass[]>('/api/classes')
export const getRecording = (id: string) => request<Recording>(`/api/classes/${id}/recording`)
export const getTracks = (id: string) =>
  getRecording(id).then((r) => {
    const tracks: Record<number, Point[]> = {}
    for (const s of r.samples) (tracks[s.gcsNumber] ??= []).push({ lat: s.latitudeDeg, lon: s.longitudeDeg, altM: s.altitudeMslM })
    return tracks
  })
export const inject = (id: string, gcsNumber: number, kind: MalfunctionKind, motorIndex: number | null, durationSeconds: number | null) =>
  request<unknown>(`/api/classes/${id}/malfunctions`, json('POST', JSON.stringify({ gcsNumber, kind, motorIndex, durationSeconds })))
export const clearMalfunction = (id: string, activeId: string) =>
  request<void>(`/api/classes/${id}/malfunctions/${activeId}`, { method: 'DELETE' })
export const setWeather = (id: string, weather: Weather) =>
  request<ClassLive>(`/api/classes/${id}/weather`, json('PUT', JSON.stringify(weather)))
