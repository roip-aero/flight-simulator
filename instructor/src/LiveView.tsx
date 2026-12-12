import { useEffect, useMemo, useRef, useState } from 'react'
import { HubConnectionBuilder, HubConnectionState } from '@microsoft/signalr'
import * as api from './api.ts'
import ConfirmDialog, { type Confirm } from './ConfirmDialog.tsx'
import { NumberField, OptionalNumberField, Row, SelectField } from './fields.tsx'
import GcsCard from './GcsCard.tsx'
import Globe, { type Health, type Line, type Marker } from './Globe.tsx'
import { MALFUNCTIONS, formatClock, type Lesson, type MalfunctionKind, type Weather } from './lesson.ts'
import {
  appendTrack,
  eventText,
  gcsColor,
  groundSpeed,
  hasPosition,
  type ActiveMalfunction,
  type ClassLive,
  type GcsLive,
  type LiveUpdate,
  type Point,
  type RuntimeEvent,
} from './live.ts'

type Props = { health: Health | null; classId: string; onEnded: () => void }

export default function LiveView({ health, classId, onEnded }: Props) {
  const [lesson, setLesson] = useState<Lesson | null>(null)
  const [live, setLive] = useState<ClassLive | null>(null)
  const [events, setEvents] = useState<RuntimeEvent[]>([])
  const [tracks, setTracks] = useState<Record<number, Point[]>>({})
  const [connected, setConnected] = useState(false)
  const [errors, setErrors] = useState<string[]>([])
  const [busy, setBusy] = useState(false)
  const [confirm, setConfirm] = useState<Confirm | null>(null)
  const [focus, setFocus] = useState<{ key: string; lat: number; lon: number } | null>(null)

  const ended = useRef(onEnded)
  useEffect(() => {
    ended.current = onEnded
  })

  useEffect(() => {
    let cancelled = false
    const apply = (next: ClassLive) => {
      setLive(next)
      setTracks((all) => {
        let changed = false
        const out = { ...all }
        for (const g of next.gcs) {
          const t = g.telemetry
          const before = all[g.gcsNumber] ?? []
          const after = appendTrack(before, { lat: t.latitudeDeg, lon: t.longitudeDeg, altM: t.altitudeMslM })
          if (after !== before) {
            out[g.gcsNumber] = after
            changed = true
          }
        }
        return changed ? out : all
      })
    }

    const hub = new HubConnectionBuilder().withUrl('/hubs/class').withAutomaticReconnect().build()
    hub.on('live', (u: LiveUpdate) => {
      if (u.live.classId !== classId) return
      apply(u.live)
      setEvents(u.events)
    })
    hub.on('ended', (id: string) => {
      if (id === classId) ended.current()
    })
    hub.onreconnecting(() => setConnected(false))
    hub.onreconnected(() => setConnected(true))
    hub.onclose(() => setConnected(false))

    void (async () => {
      try {
        const cls = await api.getClass(classId)
        const past = await api.getTracks(classId)
        if (cancelled) return
        setLesson(cls.lesson)
        setTracks(past)
        await hub.start()
        if (cancelled) return void hub.stop()
        setConnected(true)
      } catch (e) {
        if (!cancelled) setErrors(errorsOf(e))
      }
    })()

    return () => {
      cancelled = true
      if (hub.state !== HubConnectionState.Connecting) void hub.stop()
    }
  }, [classId])

  const run = async (work: () => Promise<unknown>) => {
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

  const markers = useMemo<Marker[]>(() => {
    if (!lesson || !live) return []
    const list: Marker[] = [
      { id: 'home', lat: lesson.home.lat, lon: lesson.home.lon, text: `Home · ${lesson.home.name}`, color: 'white', size: 10, labelBelow: true },
    ]
    for (const e of live.entities)
      list.push({ id: e.id, lat: e.latitudeDeg, lon: e.longitudeDeg, text: e.name, color: 'orange', size: 11 })
    for (const g of live.gcs) {
      const t = g.telemetry
      if (hasPosition(t.latitudeDeg, t.longitudeDeg))
        list.push({
          id: `uav${g.gcsNumber}`,
          lat: t.latitudeDeg,
          lon: t.longitudeDeg,
          altM: t.altitudeMslM,
          text: `UAV ${g.gcsNumber}`,
          color: gcsColor(g.gcsNumber),
          size: 14,
          stack: g.gcsNumber - 1,
        })
    }
    return list
  }, [lesson, live])

  const lines = useMemo<Line[]>(
    () => [
      ...(lesson?.cgfEntities.map((e) => ({ id: e.id, points: e.path, color: 'yellow' as const })) ?? []),
      ...Object.entries(tracks).map(([n, points]) => ({ id: `track${n}`, points, color: gcsColor(Number(n)) })),
    ],
    [lesson, tracks],
  )

  const running = live?.state === 'Running'
  const home = { lat: lesson?.home.lat ?? 32.4113, lon: lesson?.home.lon ?? -111.2183 }

  return (
    <div className="app">
      <nav className="sidebar" aria-label="Event log">
        <h1>Events</h1>
        <ul className="events log">
          {[...events].reverse().map((e, i) => (
            <li key={events.length - i} className={e.kind === 'malfunction-on' ? 'failure' : undefined}>
              <span className="time">{formatClock(e.elapsedSeconds)}</span>
              <span>{eventText(e)}</span>
            </li>
          ))}
        </ul>
        <p className="status" role="status">
          {connected ? 'Live feed connected' : 'Live feed not connected'}
        </p>
      </nav>

      <main className="map">
        <Globe
          health={health}
          viewKey={focus?.key ?? (lesson ? 'home' : 'loading')}
          center={focus ?? home}
          markers={markers}
          lines={lines}
          groundM={lesson?.home.altMslM ?? 0}
        />
        {live && (!connected || live.state === 'Paused') && (
          <div className="banner" role="status">
            <strong>{connected ? 'Class paused' : 'Live feed lost. The values shown are out of date.'}</strong>
          </div>
        )}
      </main>

      <aside className="inspector" aria-label="Class controls">
        <header className="toolbar">
          <span className="state">
            <strong className="time clock">T+ {formatClock(live?.elapsedSeconds ?? 0)}</strong>
            {live && <span className={live.state === 'Paused' ? 'chip warning' : 'chip ok'}>{live.state}</span>}
          </span>
          {live?.state === 'Paused' ? (
            <button type="button" className="prominent" disabled={busy} onClick={() => void run(() => api.resumeClass(classId))}>
              Resume
            </button>
          ) : (
            <button type="button" disabled={busy || !running} onClick={() => void run(() => api.pauseClass(classId))}>
              Pause
            </button>
          )}
          <button
            type="button"
            className="destructive"
            disabled={busy}
            onClick={() =>
              setConfirm({
                title: 'End this class? The simulators stop and it can’t be resumed.',
                action: 'End Class',
                run: () =>
                  void run(async () => {
                    await api.endClass(classId)
                    ended.current()
                  }),
              })
            }
          >
            End Class
          </button>
        </header>
        {errors.length > 0 && (
          <div className="errors" role="alert">
            <ul>
              {errors.map((e, i) => (
                <li key={i}>{e}</li>
              ))}
            </ul>
          </div>
        )}
        <div className="inspector-body">
          {!live && <p className="hint">Connecting to the live feed…</p>}
          {live?.gcs.map((g) => (
            <GcsPanel
              key={g.gcsNumber}
              gcs={g}
              active={live.activeMalfunctions.filter((m) => m.gcsNumber === g.gcsNumber)}
              manual={lesson?.malfunctions.filter((m) => m.gcsNumber === g.gcsNumber && m.atSeconds === null) ?? []}
              disabled={busy || !running}
              onInject={(kind, motor, duration) => void run(() => api.inject(classId, g.gcsNumber, kind, motor, duration))}
              onClear={(id) => void run(() => api.clearMalfunction(classId, id))}
              onFind={() =>
                setFocus({ key: `find ${Date.now()}`, lat: g.telemetry.latitudeDeg, lon: g.telemetry.longitudeDeg })
              }
            />
          ))}

          {live && live.entities.length > 0 && (
            <section aria-labelledby="h-entities">
              <h2 id="h-entities">Ground Entities</h2>
              {live.entities.map((e) => (
                <p key={e.id} className="readout">
                  <span>{e.name}</span>
                  <span>{e.status === 'Moving' && running ? `Moving · ${Math.round(e.speedMps)} m/s` : e.status}</span>
                </p>
              ))}
            </section>
          )}

          {live && <WeatherPanel current={live.weather} disabled={busy || !running} onApply={(w) => void run(() => api.setWeather(classId, w))} />}
        </div>
      </aside>

      <ConfirmDialog confirm={confirm} onClose={() => setConfirm(null)} />
    </div>
  )
}

const errorsOf = (e: unknown) => (e instanceof api.ApiError ? e.errors : [String(e)])

const label = (kind: MalfunctionKind, motor: number | null) => (motor ? `${MALFUNCTIONS[kind]} ${motor}` : MALFUNCTIONS[kind])

function GcsPanel(props: {
  gcs: GcsLive
  active: ActiveMalfunction[]
  manual: Lesson['malfunctions']
  disabled: boolean
  onInject: (kind: MalfunctionKind, motorIndex: number | null, durationSeconds: number | null) => void
  onClear: (activeId: string) => void
  onFind: () => void
}) {
  const [kind, setKind] = useState<MalfunctionKind>('GpsLoss')
  const [motor, setMotor] = useState('1')
  const [duration, setDuration] = useState<number | null>(null)
  const { gcsNumber, telemetry: t, linkDropped } = props.gcs
  const positioned = hasPosition(t.latitudeDeg, t.longitudeDeg)

  return (
    <GcsCard
      gcsNumber={gcsNumber}
      status={{ armed: t.armed, mode: t.customMode, linkDropped }}
      alert={linkDropped || props.active.length > 0}
      action={
        <button type="button" disabled={!positioned} aria-label={`Center map on UAV ${gcsNumber}`} onClick={props.onFind}>
          Center Map
        </button>
      }
      stats={[
        { label: 'Height above home', value: positioned ? String(Math.round(t.relativeAltitudeM)) : '–', unit: 'm' },
        { label: 'Altitude', value: positioned ? String(Math.round(t.altitudeMslM)) : '–', unit: 'm AMSL' },
        { label: 'Ground speed', value: positioned ? String(Math.round(groundSpeed(t))) : '–', unit: 'm/s' },
        { label: 'Heading', value: positioned ? `${Math.round(t.headingDeg)}°` : '–' },
        { label: 'Battery', value: t.batteryVolts === null ? '–' : t.batteryVolts.toFixed(1), unit: 'V' },
      ]}
    >
      {!positioned && <p className="hint">Waiting for a position fix.</p>}

      {props.active.map((m) => (
        <div key={m.id} className="active">
          <span>
            {label(m.kind, m.motorIndex)} since {formatClock(m.sinceSeconds)}
          </span>
          <button type="button" disabled={props.disabled} onClick={() => props.onClear(m.id)}>
            Clear
          </button>
        </div>
      ))}

      {props.manual.length > 0 && (
        <div className="buttons">
          {props.manual.map((m) => (
            <button
              key={m.id}
              type="button"
              disabled={props.disabled}
              onClick={() => props.onInject(m.kind, m.motorIndex, m.durationSeconds)}
            >
              Inject {label(m.kind, m.motorIndex)}
            </button>
          ))}
        </div>
      )}

      <details>
        <summary>Inject another failure</summary>
        <Row label="Failure">
        <SelectField value={kind} options={MALFUNCTIONS} onChange={setKind} />
      </Row>
      {kind === 'CameraFailure' && <p className="hint">Turns the payload video black. Shows once the IG is connected.</p>}
      {kind === 'VtolMotorFailure' && (
        <Row label="Motor">
          <SelectField value={motor} options={{ '1': 'Motor 1', '2': 'Motor 2', '3': 'Motor 3', '4': 'Motor 4' }} onChange={setMotor} />
        </Row>
      )}
      <Row label="Lasts (s)">
        <OptionalNumberField value={duration} placeholder="Until cleared" onChange={setDuration} />
      </Row>
      <button
        type="button"
        disabled={props.disabled}
        onClick={() => props.onInject(kind, kind === 'VtolMotorFailure' ? Number(motor) : null, duration)}
      >
        Inject Failure
      </button>
      </details>
    </GcsCard>
  )
}

/** Edits a copy of the weather; nothing changes in the class until Apply. */
function WeatherPanel({ current, disabled, onApply }: { current: Weather; disabled: boolean; onApply: (w: Weather) => void }) {
  const [draft, setDraft] = useState<Weather | null>(null)
  const w = draft ?? current
  const set = (patch: Partial<Weather>) => setDraft({ ...w, ...patch })
  return (
    <section aria-labelledby="h-weather">
      <h2 id="h-weather">Weather</h2>
      <Row label="Wind speed (m/s)">
        <NumberField value={w.windSpeedMps} onChange={(windSpeedMps) => set({ windSpeedMps })} />
      </Row>
      <Row label="Wind from (°)">
        <NumberField value={w.windDirFromDeg} onChange={(windDirFromDeg) => set({ windDirFromDeg })} />
      </Row>
      <Row label="Turbulence (0–10)">
        <NumberField value={w.windTurbulence} onChange={(windTurbulence) => set({ windTurbulence })} />
      </Row>
      <Row label="Cloud cover (%)">
        <NumberField value={w.cloudCoverPct} onChange={(cloudCoverPct) => set({ cloudCoverPct })} />
      </Row>
      <Row label="Visibility (m)">
        <NumberField value={w.visibilityM} onChange={(visibilityM) => set({ visibilityM })} />
      </Row>
      <Row label="Precipitation">
        <SelectField value={w.precipitation} options={{ None: 'None', Rain: 'Rain' }} onChange={(precipitation) => set({ precipitation })} />
      </Row>
      <p className="hint">Wind reaches the simulators now. The rest shows once the IG is connected.</p>
      <div className="buttons">
        <button
          type="button"
          className="prominent"
          disabled={disabled || draft === null}
          onClick={() => {
            onApply(w)
            setDraft(null)
          }}
        >
          Apply Weather
        </button>
        <button type="button" disabled={draft === null} onClick={() => setDraft(null)}>
          Revert
        </button>
      </div>
    </section>
  )
}
