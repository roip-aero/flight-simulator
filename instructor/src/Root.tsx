import { useEffect, useState } from 'react'
import { liveClasses } from './api.ts'
import App from './App.tsx'
import type { Health } from './Globe.tsx'
import LiveView from './LiveView.tsx'
import './App.css'

/** Shows the live class while one is running, and the lesson editor otherwise. */
export default function Root() {
  const [health, setHealth] = useState<Health | null>(null)
  const [hostError, setHostError] = useState(false)
  // undefined until the host has said whether a class is already running (the page may have been reloaded).
  const [classId, setClassId] = useState<string | null | undefined>(undefined)

  useEffect(() => {
    fetch('/api/health')
      .then((r) => r.json())
      .then(setHealth)
      .catch(() => setHostError(true))
    liveClasses().then(
      (live) => setClassId(live[0]?.classId ?? null),
      () => setClassId(null),
    )
  }, [])

  if (classId === undefined) return <p className="empty">Connecting to host…</p>
  return classId ? (
    <LiveView health={health} classId={classId} onEnded={() => setClassId(null)} />
  ) : (
    <App health={health} hostError={hostError} onStarted={setClassId} />
  )
}
