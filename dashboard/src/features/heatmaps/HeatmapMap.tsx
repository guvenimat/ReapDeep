import { useEffect, useRef } from 'react'
import type { HeatmapResponse, HeatmapViewport } from '../../api/types'
import { canvasHeight, heatmapCells, viewportWidth } from './draw'

export function pageUrl(baseUrl: string, pathname: string): string {
  if (!baseUrl || !pathname) return ''
  try {
    const base = baseUrl.endsWith('/') ? baseUrl : baseUrl + '/'
    const url = new URL(pathname, base)
    return url.protocol === 'http:' || url.protocol === 'https:' ? url.toString() : ''
  } catch {
    return ''
  }
}

export function HeatmapMap({ data, pathname, baseUrl, viewport, showPage }: {
  data: HeatmapResponse
  pathname: string
  baseUrl: string
  viewport: HeatmapViewport
  showPage: boolean
}) {
  const canvas = useRef<HTMLCanvasElement>(null)
  const width = viewportWidth(viewport)
  const height = canvasHeight(data.max_y)
  const bins = Math.max(1, Math.ceil(height / 20))
  const src = pageUrl(baseUrl, pathname)

  useEffect(() => {
    const element = canvas.current
    if (!element) return
    element.width = 50
    element.height = bins
    const ctx = element.getContext('2d')
    if (!ctx) return
    ctx.clearRect(0, 0, element.width, element.height)
    for (const cell of heatmapCells(data.points, element.width)) {
      ctx.fillStyle = `rgba(239, 68, 68, ${cell.alpha})`
      ctx.fillRect(cell.x, cell.y / 20, cell.width, 1)
    }
  }, [data.points, bins])

  return (
    <div className="heatmap-frame-wrap" style={{ width, height }}>
      {showPage && src && (
        <iframe data-testid="heatmap-frame" title={`Heatmap for ${pathname}`} src={src}
          sandbox="allow-scripts" referrerPolicy="no-referrer" />
      )}
      <canvas data-testid="heatmap-canvas" ref={canvas} className="heatmap-canvas" aria-label="Click density" />
    </div>
  )
}
