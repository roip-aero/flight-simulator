import type { Lesson } from './lesson.ts'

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
