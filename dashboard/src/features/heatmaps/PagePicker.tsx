import { useMemo, useState } from 'react'
import type { HeatmapPage } from '../../api/types'

export function PagePicker({ pages, value, onChange }: {
  pages: HeatmapPage[]
  value: string
  onChange: (value: string) => void
}) {
  const [open, setOpen] = useState(false)
  const options = useMemo(() => {
    const query = value.toLowerCase()
    return pages.filter((page) => page.pathname.toLowerCase().includes(query)).slice(0, 12)
  }, [pages, value])

  return (
    <div className="page-picker">
      <label htmlFor="heatmap-page">Page</label>
      <div className="page-picker-row">
        <input
          id="heatmap-page"
          value={value}
          placeholder="/pricing"
          autoComplete="off"
          onChange={(event) => { onChange(event.target.value); setOpen(true) }}
          onFocus={() => setOpen(true)}
          onBlur={() => window.setTimeout(() => setOpen(false), 120)}
        />
        <button type="button" aria-label="Show pages" onClick={() => setOpen((current) => !current)}>▾</button>
      </div>
      {open && options.length > 0 && (
        <ul className="page-picker-list">
          {options.map((page) => (
            <li key={page.pathname}>
              <button type="button" onMouseDown={(event) => event.preventDefault()}
                onClick={() => { onChange(page.pathname); setOpen(false) }}>
                <span className="truncate">{page.pathname}</span>
                <span className="muted">{page.clicks}</span>
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}
