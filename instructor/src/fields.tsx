import { useState, type ReactNode } from 'react'

export function Row({ label, children }: { label: string; children: ReactNode }) {
  return (
    <label className="row">
      <span>{label}</span>
      {children}
    </label>
  )
}

/**
 * A text input that keeps what the user is typing and only reports values that parse,
 * so a half-typed "-" or an empty box never becomes 0 in the lesson.
 */
function DraftInput<T>(props: {
  value: T
  format: (v: T) => string
  parse: (text: string) => T | undefined
  onChange: (v: T) => void
  inputMode?: 'decimal' | 'text'
  placeholder?: string
}) {
  const [draft, setDraft] = useState<string | null>(null)
  const invalid = draft !== null && props.parse(draft) === undefined
  return (
    <input
      type="text"
      inputMode={props.inputMode}
      placeholder={props.placeholder}
      aria-invalid={invalid}
      value={draft ?? props.format(props.value)}
      onChange={(e) => {
        setDraft(e.target.value)
        const v = props.parse(e.target.value)
        if (v !== undefined) props.onChange(v)
      }}
      onBlur={() => setDraft(null)}
    />
  )
}

const number = (text: string) => {
  const n = Number(text)
  return text.trim() === '' || !Number.isFinite(n) ? undefined : n
}

export function NumberField({ value, onChange }: { value: number; onChange: (v: number) => void }) {
  return <DraftInput value={value} format={String} parse={number} onChange={onChange} inputMode="decimal" />
}

export function OptionalNumberField(props: { value: number | null; onChange: (v: number | null) => void; placeholder: string }) {
  return (
    <DraftInput<number | null>
      value={props.value}
      format={(v) => (v === null ? '' : String(v))}
      parse={(t) => (t.trim() === '' ? null : number(t))}
      onChange={props.onChange}
      inputMode="decimal"
      placeholder={props.placeholder}
    />
  )
}

export function ClockField(props: {
  value: number
  format: (s: number) => string
  parse: (t: string) => number | null
  onChange: (v: number) => void
}) {
  return (
    <DraftInput value={props.value} format={props.format} parse={(t) => props.parse(t) ?? undefined} onChange={props.onChange} />
  )
}

export function SelectField<T extends string>(props: { value: T; options: Record<T, string>; onChange: (v: T) => void }) {
  return (
    <select value={props.value} onChange={(e) => props.onChange(e.target.value as T)}>
      {Object.entries<string>(props.options).map(([value, label]) => (
        <option key={value} value={value}>
          {label}
        </option>
      ))}
    </select>
  )
}
