import { useEffect, useState } from 'react'
import { liveClasses } from './api.ts'
import App from './App.tsx'
import DebriefView from './DebriefView.tsx'
import type { Health } from './Globe.tsx'
import LiveView from './LiveView.tsx'
import './App.css'

/** Shows the live class while one is running, a past class being debriefed, or the lesson editor. */
export default function Root() {
  const [health, setHealth] = useState<Health | null>(null)
  const [hostError, setHostError] = useState(false)
  // undefined until the host has said whether a class is already running (the page may have been reloaded).
  const [classId, setClassId] = useState<string | null | undefined>(undefined)

  const [debrief, setDebrief] = useState<string | null>(null)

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
  if (classId)
    return (
      <LiveView
        health={health}
        classId={classId}
        onEnded={() => {
          // Straight into the debrief of the class that just ended.
          setDebrief(classId)
          setClassId(null)
        }}
      />
    )
  return debrief ? (
    <DebriefView health={health} classId={debrief} onClose={() => setDebrief(null)} />
  ) : (
    <App health={health} hostError={hostError} onStarted={setClassId} onDebrief={setDebrief} />
  )
}
