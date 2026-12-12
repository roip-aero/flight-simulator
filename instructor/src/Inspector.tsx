import type { ReactNode } from 'react'
import { ClockField, NumberField, OptionalNumberField, Row, SelectField } from './fields.tsx'
import {
  MALFUNCTIONS,
  MAX_GCS,
  formatClock,
  fromLocalInput,
  parseClock,
  toLocalInput,
  uuid,
  type CgfEntity,
  type Lesson,
  type Malfunction,
  type MalfunctionKind,
} from './lesson.ts'

/** What the next click on the map does. */
export type MapMode = { type: 'home' } | { type: 'path'; entityId: string } | null

type Props = {
  lesson: Lesson
  onChange: (lesson: Lesson) => void
  mode: MapMode
  onMode: (mode: MapMode) => void
  /** Actions on the whole lesson, shown after its last section. */
  children?: ReactNode
}

const gcsOptions: Record<string, string> = Object.fromEntries(
  Array.from({ length: MAX_GCS }, (_, i) => [String(i + 1), `GCS ${i + 1}`]),
)

export default function Inspector({ lesson, onChange, mode, onMode, children }: Props) {
  const set = (patch: Partial<Lesson>) => onChange({ ...lesson, ...patch })
  const home = (patch: Partial<Lesson['home']>) => set({ home: { ...lesson.home, ...patch } })
  const weather = (patch: Partial<Lesson['weather']>) => set({ weather: { ...lesson.weather, ...patch } })
  const malfunction = (id: string, patch: Partial<Malfunction>) =>
    set({ malfunctions: lesson.malfunctions.map((m) => (m.id === id ? { ...m, ...patch } : m)) })
  const entity = (id: string, patch: Partial<CgfEntity>) =>
    set({ cgfEntities: lesson.cgfEntities.map((e) => (e.id === id ? { ...e, ...patch } : e)) })

  const addMalfunction = () =>
    set({
      malfunctions: [
        ...lesson.malfunctions,
        { id: uuid(), gcsNumber: 1, kind: 'GpsLoss', atSeconds: 360, durationSeconds: null, motorIndex: null },
      ],
    })

  const addEntity = () => {
    const id = uuid()
    set({
      cgfEntities: [
        ...lesson.cgfEntities,
        {
          id,
          name: `Truck ${lesson.cgfEntities.length + 1}`,
          model: 'Truck',
          path: [],
          speedMps: 12,
          trigger: { kind: 'AtTime', atSeconds: 0, rangeKm: 2, gcsNumber: null },
        },
      ],
    })
    onMode({ type: 'path', entityId: id })
  }

  return (
    <div className="inspector-body">
      <section aria-labelledby="h-lesson">
        <h2 id="h-lesson">Lesson</h2>
        <Row label="Name">
          <input type="text" value={lesson.name} onChange={(e) => set({ name: e.target.value })} />
        </Row>
        <Row label="Time of day">
          <input
            type="datetime-local"
            value={toLocalInput(lesson.simTimeUtc)}
            onChange={(e) => {
              const utc = fromLocalInput(e.target.value)
              if (utc) set({ simTimeUtc: utc })
            }}
          />
        </Row>
        <p className="hint">Local time at Marana (UTC−7).</p>
      </section>

      <section aria-labelledby="h-home">
        <h2 id="h-home">Home</h2>
        <Row label="Name">
          <input type="text" value={lesson.home.name} onChange={(e) => home({ name: e.target.value })} />
        </Row>
        <Row label="Latitude">
          <NumberField value={lesson.home.lat} onChange={(lat) => home({ lat })} />
        </Row>
        <Row label="Longitude">
          <NumberField value={lesson.home.lon} onChange={(lon) => home({ lon })} />
        </Row>
        <Row label="Altitude (m AMSL)">
          <NumberField value={lesson.home.altMslM} onChange={(altMslM) => home({ altMslM })} />
        </Row>
        <Row label="Heading (° true)">
          <NumberField value={lesson.home.headingDeg} onChange={(headingDeg) => home({ headingDeg })} />
        </Row>
        <button type="button" aria-pressed={mode?.type === 'home'} onClick={() => onMode(mode?.type === 'home' ? null : { type: 'home' })}>
          Set on Map
        </button>
      </section>

      <section aria-labelledby="h-weather">
        <h2 id="h-weather">Weather</h2>
        <Row label="Wind speed (m/s)">
          <NumberField value={lesson.weather.windSpeedMps} onChange={(windSpeedMps) => weather({ windSpeedMps })} />
        </Row>
        <Row label="Wind from (°)">
          <NumberField value={lesson.weather.windDirFromDeg} onChange={(windDirFromDeg) => weather({ windDirFromDeg })} />
        </Row>
        <Row label="Turbulence (0–10)">
          <NumberField value={lesson.weather.windTurbulence} onChange={(windTurbulence) => weather({ windTurbulence })} />
        </Row>
        <Row label="Cloud cover (%)">
          <NumberField value={lesson.weather.cloudCoverPct} onChange={(cloudCoverPct) => weather({ cloudCoverPct })} />
        </Row>
        <Row label="Cloud base (m)">
          <NumberField value={lesson.weather.cloudBaseM} onChange={(cloudBaseM) => weather({ cloudBaseM })} />
        </Row>
        <Row label="Visibility (m)">
          <NumberField value={lesson.weather.visibilityM} onChange={(visibilityM) => weather({ visibilityM })} />
        </Row>
        <Row label="Precipitation">
          <SelectField
            value={lesson.weather.precipitation}
            options={{ None: 'None', Rain: 'Rain' }}
            onChange={(precipitation) => weather({ precipitation })}
          />
        </Row>
      </section>

      <section aria-labelledby="h-malf">
        <h2 id="h-malf">Malfunctions</h2>
        {lesson.malfunctions.length === 0 && <p className="hint">None yet. Add one to schedule it or to inject it live.</p>}
        {lesson.malfunctions.map((m) => (
          <fieldset key={m.id} className="card">
            <legend>{MALFUNCTIONS[m.kind]}</legend>
            <Row label="Failure">
              <SelectField<MalfunctionKind>
                value={m.kind}
                options={MALFUNCTIONS}
                onChange={(kind) => malfunction(m.id, { kind, motorIndex: kind === 'VtolMotorFailure' ? 1 : null })}
              />
            </Row>
            {m.kind === 'CameraFailure' && <p className="hint">Turns the payload video black. Shows once the IG is connected.</p>}
            {m.kind === 'VtolMotorFailure' && (
              <Row label="Motor">
                <SelectField
                  value={String(m.motorIndex ?? 1)}
                  options={{ '1': 'Motor 1', '2': 'Motor 2', '3': 'Motor 3', '4': 'Motor 4' }}
                  onChange={(v) => malfunction(m.id, { motorIndex: Number(v) })}
                />
              </Row>
            )}
            <Row label="GCS">
              <SelectField value={String(m.gcsNumber)} options={gcsOptions} onChange={(v) => malfunction(m.id, { gcsNumber: Number(v) })} />
            </Row>
            <Row label="Starts">
              <SelectField
                value={m.atSeconds === null ? 'manual' : 'scheduled'}
                options={{ scheduled: 'At a set time', manual: 'When I inject it' }}
                onChange={(v) => malfunction(m.id, { atSeconds: v === 'manual' ? null : 360 })}
              />
            </Row>
            {m.atSeconds !== null && (
              <Row label="At (mm:ss)">
                <ClockField
                  value={m.atSeconds}
                  format={formatClock}
                  parse={parseClock}
                  onChange={(atSeconds) => malfunction(m.id, { atSeconds })}
                />
              </Row>
            )}
            <Row label="Lasts (s)">
              <OptionalNumberField
                value={m.durationSeconds}
                placeholder="Until cleared"
                onChange={(durationSeconds) => malfunction(m.id, { durationSeconds })}
              />
            </Row>
            <button
              type="button"
              className="destructive"
              onClick={() => set({ malfunctions: lesson.malfunctions.filter((x) => x.id !== m.id) })}
            >
              Remove Malfunction
            </button>
          </fieldset>
        ))}
        <button type="button" onClick={addMalfunction}>
          Add Malfunction
        </button>
      </section>

      <section aria-labelledby="h-cgf">
        <h2 id="h-cgf">Ground Entities</h2>
        {lesson.cgfEntities.length === 0 && <p className="hint">None yet. Add a truck, car or person and draw its route.</p>}
        {lesson.cgfEntities.map((e) => {
          const drawing = mode?.type === 'path' && mode.entityId === e.id
          return (
            <fieldset key={e.id} className="card">
              <legend>{e.name || 'Unnamed entity'}</legend>
              <Row label="Name">
                <input type="text" value={e.name} onChange={(ev) => entity(e.id, { name: ev.target.value })} />
              </Row>
              <Row label="Model">
                <SelectField
                  value={e.model}
                  options={{ Truck: 'Truck', Car: 'Car', Person: 'Person' }}
                  onChange={(model) => entity(e.id, { model })}
                />
              </Row>
              <Row label="Speed (m/s)">
                <NumberField value={e.speedMps} onChange={(speedMps) => entity(e.id, { speedMps })} />
              </Row>
              <Row label="Starts">
                <SelectField
                  value={e.trigger.kind}
                  options={{ AtTime: 'At a set time', UavWithinRange: 'When a UAV is near' }}
                  onChange={(kind) => entity(e.id, { trigger: { ...e.trigger, kind, rangeKm: e.trigger.rangeKm || 2 } })}
                />
              </Row>
              {e.trigger.kind === 'AtTime' ? (
                <Row label="At (mm:ss)">
                  <ClockField
                    value={e.trigger.atSeconds}
                    format={formatClock}
                    parse={parseClock}
                    onChange={(atSeconds) => entity(e.id, { trigger: { ...e.trigger, atSeconds } })}
                  />
                </Row>
              ) : (
                <>
                  <Row label="Within (km)">
                    <NumberField value={e.trigger.rangeKm} onChange={(rangeKm) => entity(e.id, { trigger: { ...e.trigger, rangeKm } })} />
                  </Row>
                  <Row label="Of">
                    <SelectField
                      value={String(e.trigger.gcsNumber ?? '')}
                      options={{ '': 'Any GCS', ...gcsOptions }}
                      onChange={(v) => entity(e.id, { trigger: { ...e.trigger, gcsNumber: v ? Number(v) : null } })}
                    />
                  </Row>
                </>
              )}
              <p className="hint">
                Route: {e.path.length === 0 ? 'no points yet' : `${e.path.length} point${e.path.length === 1 ? '' : 's'}`}
              </p>
              <div className="buttons">
                <button type="button" aria-pressed={drawing} onClick={() => onMode(drawing ? null : { type: 'path', entityId: e.id })}>
                  {drawing ? 'Finish Route' : 'Draw Route'}
                </button>
                <button type="button" disabled={e.path.length === 0} onClick={() => entity(e.id, { path: e.path.slice(0, -1) })}>
                  Remove Last Point
                </button>
                <button
                  type="button"
                  className="destructive"
                  onClick={() => {
                    set({ cgfEntities: lesson.cgfEntities.filter((x) => x.id !== e.id) })
                    if (drawing) onMode(null)
                  }}
                >
                  Remove Entity
                </button>
              </div>
            </fieldset>
          )
        })}
        <button type="button" onClick={addEntity}>
          Add Entity
        </button>
      </section>
      {children}
    </div>
  )
}
