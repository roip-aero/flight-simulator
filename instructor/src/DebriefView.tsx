import { useEffect, useMemo, useState } from 'react'
import * as api from './api.ts'
import Globe, { type Health, type Line, type Marker } from './Globe.tsx'
import { formatClock } from './lesson.ts'
import { eventText, gcsColor, groundSpeedOf, modeName, type TrainingClass } from './live.ts'
import { countUntil, duration, groupBy, sampleAt, type Recording } from './replay.ts'

const SPEEDS = [1, 2, 5, 10, 30]
const TICK_MS = 100

type Props = { health: Health | null; classId: string; onClose: () => void }

export default function DebriefView({ health, classId, onClose }: Props) {
  const [cls, setClass] = useState<TrainingClass | null>(null)
  const [recording, setRecording] = useState<Recording | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [t, setT] = useState(0)
  const [playing, setPlaying] = useState(false)
  const [speed, setSpeed] = useState(5)

  useEffect(() => {
    Promise.all([api.getClass(classId), api.getRecording(classId)]).then(
      ([c, r]) => {
        setClass(c)
        setRecording(r)
      },
      (e) => setError(e instanceof api.ApiError ? e.errors.join(' ') : String(e)),
    )
  }, [classId])

  const end = recording ? duration(recording) : 0
  const uavs = useMemo(() => [...groupBy(recording?.samples ?? [], (s) => s.gcsNumber)].sort(([a], [b]) => a - b), [recording])
  const entities = useMemo(() => [...groupBy(recording?.entities ?? [], (s) => s.entityId)], [recording])

  useEffect(() => {
    if (!playing) return
    let last = performance.now()
    const timer = setInterval(() => {
      const now = performance.now()
      const step = ((now - last) / 1000) * speed
      last = now
      setT((was) => Math.min(end, was + step))
    }, TICK_MS)
    return () => clearInterval(timer)
  }, [playing, speed, end])
  if (playing && t >= end) setPlaying(false)

  const togglePlay = () => {
    if (!playing && t >= end) setT(0)
    setPlaying(!playing)
  }

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      // Buttons, inputs and selects already use the space bar.
      if (e.key !== ' ' || (e.target as HTMLElement).closest('button, input, select')) return
      e.preventDefault()
      document.getElementById('play')?.click()
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [])

  const home = cls?.lesson.home
  const markers: Marker[] = []
  if (home) markers.push({ id: 'home', lat: home.lat, lon: home.lon, text: `Home · ${home.name}`, color: 'white', size: 10, labelBelow: true })
  for (const [id, series] of entities) {
    const s = sampleAt(series, t)
    if (s) markers.push({ id, lat: s.latitudeDeg, lon: s.longitudeDeg, text: s.name, color: 'orange', size: 11 })
  }
  const now = uavs.map(([n, series]) => [n, sampleAt(series, t)] as const)
  for (const [n, s] of now)
    if (s)
      markers.push({ id: `uav${n}`, lat: s.latitudeDeg, lon: s.longitudeDeg, altM: s.altitudeMslM, text: `GCS ${n}`, color: gcsColor(n), size: 14 })

  // A track only gets a new array (and is only redrawn) when the replay passes another sample.
  const passed = uavs.map(([, series]) => countUntil(series, t)).join()
  const lines = useMemo<Line[]>(() => {
    const counts = passed.split(',').map(Number)
    return [
      ...(cls?.lesson.cgfEntities.map((e) => ({ id: e.id, points: e.path, color: 'yellow' as const })) ?? []),
      ...uavs.map(([n, series], i) => ({
        id: `track${n}`,
        points: series.slice(0, counts[i]).map((s) => ({ lat: s.latitudeDeg, lon: s.longitudeDeg, altM: s.altitudeMslM })),
        color: gcsColor(n),
      })),
    ]
  }, [cls, uavs, passed])

  const events = recording?.events ?? []

  return (
    <div className="app">
      <nav className="sidebar" aria-label="Event timeline">
        <h1>Debrief</h1>
        <ul className="events">
          {events.map((e, i) => (
            <li key={i} className={e.elapsedSeconds > t ? 'future' : undefined}>
              <button type="button" onClick={() => setT(e.elapsedSeconds)}>
                <span className="time">{formatClock(e.elapsedSeconds)}</span>
                <span>{eventText(e)}</span>
              </button>
            </li>
          ))}
        </ul>
        <button type="button" onClick={onClose}>
          Back to Lessons
        </button>
      </nav>

      <div className="replay">
        <main className="map">
          <Globe
            health={health}
            viewKey={cls ? cls.id : 'loading'}
            center={home ?? { lat: 32.4113, lon: -111.2183 }}
            markers={markers}
            lines={lines}
            groundM={home?.altMslM ?? 0}
          />
        </main>
        <div className="timeline">
          <button id="play" type="button" className="prominent" disabled={end === 0} onClick={togglePlay}>
            {playing ? 'Pause' : 'Play'}
          </button>
          <span className="time">
            {formatClock(t)} / {formatClock(end)}
          </span>
          <div className="scrubber">
            <div className="ticks" aria-hidden="true">
              {end > 0 &&
                events.map((e, i) => (
                  <span
                    key={i}
                    className={e.kind.startsWith('malfunction') ? 'tick failure' : 'tick'}
                    style={{ left: `${(e.elapsedSeconds / end) * 100}%` }}
                    title={`${formatClock(e.elapsedSeconds)} ${eventText(e)}`}
                  />
                ))}
            </div>
            <input
              type="range"
              aria-label="Replay position"
              aria-valuetext={formatClock(t)}
              min={0}
              max={end}
              step="any"
              value={t}
              onChange={(e) => setT(Number(e.target.value))}
            />
          </div>
          <select aria-label="Replay speed" value={speed} onChange={(e) => setSpeed(Number(e.target.value))}>
            {SPEEDS.map((s) => (
              <option key={s} value={s}>
                {s}×
              </option>
            ))}
          </select>
        </div>
      </div>

      <aside className="inspector" aria-label="State at this moment">
        <header className="toolbar">
          <span className="state">{cls ? cls.lesson.name : 'Loading…'}</span>
        </header>
        {error && (
          <div className="errors" role="alert">
            {error}
          </div>
        )}
        <div className="inspector-body">
          {cls?.startedUtc && <p className="hint">Flown {new Date(cls.startedUtc).toLocaleString()}</p>}
          {recording && end === 0 && <p className="hint">Nothing was recorded for this class.</p>}
          {now.map(([n, s]) => (
            <section key={n} aria-label={`GCS ${n}`}>
              <h2>
                <span className={`swatch ${gcsColor(n)}`} aria-hidden="true" /> GCS {n}
              </h2>
              {s ? (
                <>
                  <p className="readout">
                    <span>
                      {s.armed ? 'Armed' : 'Disarmed'} · {modeName(s.mode)}
                    </span>
                    <span>{s.linkDropped ? 'Datalink lost' : 'Datalink up'}</span>
                  </p>
                  <p className="readout">
                    <span>Altitude</span>
                    <span>{Math.round(s.altitudeMslM)} m AMSL</span>
                  </p>
                  <p className="readout">
                    <span>Speed · heading</span>
                    <span>
                      {Math.round(groundSpeedOf(uavs.find(([g]) => g === n)![1], t))} m/s · {Math.round(s.headingDeg)}°
                    </span>
                  </p>
                  <p className="readout">
                    <span>Battery</span>
                    <span>{s.batteryVolts === null ? 'Unknown' : `${s.batteryVolts.toFixed(1)} V`}</span>
                  </p>
                </>
              ) : (
                <p className="hint">Not recorded yet at this time.</p>
              )}
            </section>
          ))}
        </div>
      </aside>
    </div>
  )
}
