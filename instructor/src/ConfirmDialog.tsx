export type Confirm = { title: string; action: string; run: () => void }

export default function ConfirmDialog({ confirm, onClose }: { confirm: Confirm | null; onClose: () => void }) {
  if (!confirm) return null
  return (
    <dialog
      ref={(d) => {
        if (d && !d.open) d.showModal()
      }}
      onClose={onClose}
    >
      <p>{confirm.title}</p>
      <div className="buttons">
        <button type="button" autoFocus onClick={onClose}>
          Cancel
        </button>
        <button
          type="button"
          className="destructive"
          onClick={() => {
            onClose()
            confirm.run()
          }}
        >
          {confirm.action}
        </button>
      </div>
    </dialog>
  )
}
