import { useCallback, useEffect, useRef, useState } from 'react'
import { ApiError, createLesson, deleteLesson, exportUrl, importLesson, listLessons, updateLesson } from './api.ts'
import Globe, { type Health, type MapPoint } from './Globe.tsx'
import Inspector, { type MapMode } from './Inspector.tsx'
import { EMPTY_ID, newLesson, type Lesson } from './lesson.ts'
import './App.css'

const errorsOf = (e: unknown) => (e instanceof ApiError ? e.errors : [String(e)])

type Confirm = { title: string; action: string; run: () => void }

export default function App() {
  const [health, setHealth] = useState<Health | null>(null)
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
    fetch('/api/health')
      .then((r) => r.json())
      .then(setHealth)
      .catch(() => setErrors(['Cannot reach the host. Check that it is running.']))
    listLessons().then(setLessons, (e) => setErrors(errorsOf(e)))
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
          lessonKey={opened}
          home={draft?.home ?? null}
          entities={draft?.cgfEntities ?? []}
          activeEntity={drawing?.id ?? null}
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
            <span className="state">{dirty ? 'Unsaved changes' : 'Saved'}</span>
            {draft.id !== EMPTY_ID && !dirty && (
              <a className="button" href={exportUrl(draft.id)} download>
                Export
              </a>
            )}
            <button type="button" className="destructive" onClick={remove} disabled={busy}>
              Delete
            </button>
            <button type="button" className="prominent" onClick={save} disabled={!dirty || busy}>
              Save
            </button>
          </header>
        )}
        {errors.length > 0 && (
          <div className="errors" role="alert">
            <ul>
              {errors.map((e, i) => (
                <li key={i}>{e}</li>
              ))}
            </ul>
          </div>
        )}
        {draft ? (
          <Inspector key={opened} lesson={draft} onChange={edit} mode={mode} onMode={setMode} />
        ) : (
          <p className="empty">Select a lesson, or create a new one.</p>
        )}
      </aside>

      {confirm && (
        <dialog
          ref={(d) => {
            if (d && !d.open) d.showModal()
          }}
          onClose={() => setConfirm(null)}
        >
          <p>{confirm.title}</p>
          <div className="buttons">
            <button type="button" autoFocus onClick={() => setConfirm(null)}>
              Cancel
            </button>
            <button
              type="button"
              className="destructive"
              onClick={() => {
                setConfirm(null)
                confirm.run()
              }}
            >
              {confirm.action}
            </button>
          </div>
        </dialog>
      )}
    </div>
  )
}
