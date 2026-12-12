import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { ApiError, createClass, createLesson, deleteLesson, exportUrl, importLesson, listClasses, listLessons, startClass, updateLesson } from './api.ts'
import ConfirmDialog, { type Confirm } from './ConfirmDialog.tsx'
import { SelectField } from './fields.tsx'
import Globe, { type Health, type Line, type MapPoint, type Marker } from './Globe.tsx'
import Inspector, { type MapMode } from './Inspector.tsx'
import { EMPTY_ID, MAX_GCS, newLesson, type Lesson } from './lesson.ts'
import type { TrainingClass } from './live.ts'
import './App.css'

const errorsOf = (e: unknown) => (e instanceof ApiError ? e.errors : [String(e)])

type Props = { health: Health | null; hostError: boolean; onStarted: (classId: string) => void
  onDebrief: (classId: string) => void }

export default function App({ health, hostError, onStarted, onDebrief }: Props) {
  const [past, setPast] = useState<TrainingClass[]>([])
  const [gcsCount, setGcsCount] = useState('1')
  const [starting, setStarting] = useState(false)
  const [lessons, setLessons] = useState<Lesson[]>([])
  const [draft, setDraft] = useState<Lesson | null>(null)
  const [dirty, setDirty] = useState(false)
  const [opened, setOpened] = useState(0) // changes whenever another lesson is opened
  const [mode, setMode] = useState<MapMode>(null)
  const [errors, setErrors] = useState<string[]>([])
  const [busy, setBusy] = useState(false)
  const [confirm, setConfirm] = useState<Confirm | null>(null)
  const file = useRef<HTMLInputElement>(null)

  const open = useCallback((lesson: Lesson | null, unsaved = false) => {
    setDraft(lesson)
    setDirty(unsaved)
    setMode(null)
    setErrors([])
    setOpened((n) => n + 1)
  }, [])

  useEffect(() => {
    listLessons().then(setLessons, (e) => setErrors(errorsOf(e)))
    // Classes that were started; one that never ran has nothing to replay.
    listClasses().then(
      (all) => setPast(all.filter((c) => c.state !== 'Created' && c.startedUtc)),
      (e) => setErrors(errorsOf(e)),
    )
  }, [])

  /** Runs `then` now, or after the user agrees to lose unsaved changes. */
  const leaving = (then: () => void) => {
    if (dirty) setConfirm({ title: 'Discard unsaved changes?', action: 'Discard Changes', run: then })
    else then()
  }

  const run = async (work: () => Promise<void>) => {
    setBusy(true)
    setErrors([])
    try {
      await work()
    } catch (e) {
      setErrors(errorsOf(e))
    } finally {
      setBusy(false)
    }
  }

  const save = () => {
    if (!draft || !dirty || busy) return
    const sent = draft
    void run(async () => {
      const saved = sent.id === EMPTY_ID ? await createLesson(sent) : await updateLesson(sent)
      setLessons(await listLessons())
      // Keep anything typed, or another lesson opened, while the request was in flight.
      setDraft((now) => {
        if (now === sent) {
          setDirty(false)
          return saved
        }
        return now && now.id === sent.id ? { ...now, id: saved.id } : now
      })
    })
  }

  const remove = () => {
    if (!draft) return
    const { id, name } = draft
    setConfirm({
      title: `Delete “${name}”? This can’t be undone.`,
      action: 'Delete Lesson',
      run: () =>
        void run(async () => {
          if (id !== EMPTY_ID) await deleteLesson(id)
          open(null)
          setLessons(await listLessons())
        }),
    })
  }

  const importFile = (f: File) =>
    void run(async () => {
      const lesson = await importLesson(await f.text())
      setLessons(await listLessons())
      open(lesson)
    })

  const start = () => {
    if (!draft) return
    const id = draft.id
    setStarting(true)
    void run(async () => {
      try {
        const cls = await createClass(id, Number(gcsCount))
        await startClass(cls.id)
        onStarted(cls.id)
      } finally {
        setStarting(false)
      }
    })
  }

  const edit = (lesson: Lesson) => {
    setDraft(lesson)
    setDirty(true)
  }

  const pick = (p: MapPoint) => {
    if (!draft || !mode) return
    if (mode.type === 'home') {
      edit({ ...draft, home: { ...draft.home, lat: p.lat, lon: p.lon, altMslM: p.altMslM ?? draft.home.altMslM } })
      setMode(null)
    } else {
      edit({
        ...draft,
        cgfEntities: draft.cgfEntities.map((e) =>
          e.id === mode.entityId ? { ...e, path: [...e.path, { lat: p.lat, lon: p.lon }] } : e,
        ),
      })
    }
  }

  const saveRef = useRef(save)
  useEffect(() => {
    saveRef.current = save
  })
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') {
        e.preventDefault()
        saveRef.current()
      } else if (e.key === 'Escape') setMode(null)
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [])

  useEffect(() => {
    if (!dirty) return
    const warn = (e: BeforeUnloadEvent) => e.preventDefault()
    window.addEventListener('beforeunload', warn)
    return () => window.removeEventListener('beforeunload', warn)
  }, [dirty])

  const drawing = mode?.type === 'path' ? draft?.cgfEntities.find((e) => e.id === mode.entityId) : undefined
  const drawingId = drawing?.id
  const home = draft?.home
  const entities = draft?.cgfEntities

  const markers = useMemo<Marker[]>(() => {
    const list: Marker[] = []
    if (home) list.push({ id: 'home', lat: home.lat, lon: home.lon, text: `Home · ${home.name}`, color: 'white', size: 12, labelBelow: true })
    for (const e of entities ?? [])
      e.path.forEach((p, i) =>
        list.push({
          id: `${e.id}/${i}`,
          lat: p.lat,
          lon: p.lon,
          text: i === 0 ? e.name : '',
          color: e.id === drawingId ? 'yellow' : 'orange',
          size: i === 0 ? 11 : 7,
        }),
      )
    return list
  }, [home, entities, drawingId])
  const lines = useMemo<Line[]>(
    () => (entities ?? []).map((e) => ({ id: e.id, points: e.path, color: e.id === drawingId ? 'yellow' : 'orange' })),
    [entities, drawingId],
  )

  return (
    <div className="app">
      <nav className="sidebar" aria-label="Lessons">
        <h1>Lessons</h1>
        <ul>
          {lessons.map((l) => (
            <li key={l.id}>
              <button type="button" aria-current={draft?.id === l.id} onClick={() => leaving(() => open(l))}>
                {l.name}
              </button>
            </li>
          ))}
        </ul>
        {lessons.length === 0 && <p className="hint">No saved lessons yet.</p>}
        {past.length > 0 && (
          <>
            <h2>Past Classes</h2>
            <ul>
              {past.map((c) => (
                <li key={c.id}>
                  <button type="button" onClick={() => leaving(() => onDebrief(c.id))}>
                    {c.lesson.name}
                    <span className="when">{new Date(c.startedUtc!).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' })}</span>
                  </button>
                </li>
              ))}
            </ul>
          </>
        )}
        <div className="buttons">
          <button type="button" className="prominent" onClick={() => leaving(() => open(newLesson(), true))}>
            New Lesson
          </button>
          <button type="button" onClick={() => leaving(() => file.current?.click())}>
            Import…
          </button>
          <input
            ref={file}
            type="file"
            accept=".json,application/json"
            hidden
            onChange={(e) => {
              const f = e.target.files?.[0]
              e.target.value = ''
              if (f) importFile(f)
            }}
          />
        </div>
        <p className="status">
          {health
            ? `Host connected · terrain ${health.terrain ? 'local' : 'none'} · imagery ${health.imagery ? 'local' : 'none'}`
            : 'Connecting to host…'}
        </p>
      </nav>

      <main className="map">
        <Globe
          health={health}
          viewKey={String(opened)}
          center={home ?? { lat: 32.4113, lon: -111.2183 }}
          markers={markers}
          lines={lines}
          groundM={home?.altMslM ?? 0}
          onPick={mode ? pick : null}
        />
        {mode && (
          <div className="banner" role="status">
            <span>
              {mode.type === 'home' ? 'Click the map to set home.' : `Click the map to add points to ${drawing?.name || 'the route'}.`}
            </span>
            <button type="button" onClick={() => setMode(null)}>
              {mode.type === 'home' ? 'Cancel' : 'Done'}
            </button>
          </div>
        )}
      </main>

      <aside className="inspector" aria-label="Lesson editor">
        {draft && (
          <header className="toolbar">
            <div className="state">
              <h1>{draft.name || 'Untitled lesson'}</h1>
              <span className="hint" role="status">{dirty ? 'Unsaved changes' : 'Saved'}</span>
            </div>
            {draft.id !== EMPTY_ID && !dirty && (
              <a className="button" href={exportUrl(draft.id)} download>
                Export
              </a>
            )}
            <button type="button" className={dirty ? 'prominent' : undefined} onClick={save} disabled={!dirty || busy}>
              Save
            </button>
          </header>
        )}
        {(hostError || errors.length > 0) && (
          <div className="errors" role="alert">
            <ul>
              {hostError && <li>Cannot reach the host. Check that it is running.</li>}
              {errors.map((e, i) => (
                <li key={i}>{e}</li>
              ))}
            </ul>
          </div>
        )}
        {draft ? (
          <Inspector key={opened} lesson={draft} onChange={edit} mode={mode} onMode={setMode}>
            <button type="button" className="destructive" onClick={remove} disabled={busy}>
              Delete Lesson
            </button>
          </Inspector>
        ) : (
          <p className="empty">Select a lesson, or create a new one.</p>
        )}
        {draft && (
          <footer className="start">
            {(dirty || starting) && (
              <p className="hint" role="status">
                {starting ? 'Starting the simulators can take up to 30 seconds.' : 'Save the lesson to start a class.'}
              </p>
            )}
            <div className="start-controls">
              <label>
                GCS
                <SelectField
                  value={gcsCount}
                  options={Object.fromEntries(Array.from({ length: MAX_GCS }, (_, i) => [String(i + 1), String(i + 1)]))}
                  onChange={setGcsCount}
                />
              </label>
              <button type="button" className="prominent" onClick={start} disabled={dirty || busy || draft.id === EMPTY_ID}>
                {starting ? 'Starting…' : 'Start Class'}
              </button>
            </div>
          </footer>
        )}
      </aside>

      <ConfirmDialog confirm={confirm} onClose={() => setConfirm(null)} />
    </div>
  )
}
