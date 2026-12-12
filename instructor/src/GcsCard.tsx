import type { ReactNode } from 'react'
import { gcsColor, modeName } from './live.ts'

export type Stat = { label: string; value: string; unit?: string }

/** One trainee position: who it is, its state at a glance, then the numbers. The map uses the same colour. */
export default function GcsCard(props: {
  gcsNumber: number
  status?: { armed: boolean; mode: number; linkDropped: boolean }
  alert?: boolean
  action?: ReactNode
  stats?: Stat[]
  children?: ReactNode
}) {
  const { gcsNumber, status } = props
  const id = `h-gcs${gcsNumber}`
  return (
    <section className={`gcs ${gcsColor(gcsNumber)}${props.alert ? ' alert' : ''}`} aria-labelledby={id}>
      <header>
        <h2 id={id}>GCS {gcsNumber}</h2>
        {props.action}
      </header>
      {status && (
        <div className="chips">
          <span className={status.linkDropped ? 'chip lost' : 'chip ok'}>{status.linkDropped ? '⚠ Datalink lost' : 'Datalink up'}</span>
          <span className="chip">{status.armed ? 'Armed' : 'Disarmed'}</span>
          <span className="chip">{modeName(status.mode)}</span>
        </div>
      )}
      {props.stats && (
        <dl className="stats">
          {props.stats.map((s) => (
            <div key={s.label}>
              <dt>{s.label}</dt>
              <dd>
                {s.value} {s.unit && <small>{s.unit}</small>}
              </dd>
            </div>
          ))}
        </dl>
      )}
      {props.children}
    </section>
  )
}
