import type { HeatmapPoint, HeatmapViewport } from '../../api/types'

export const HEATMAP_BINS = 50
export const HEATMAP_Y_BIN = 20
export const HEATMAP_MAX_Y = 20_000

export function viewportWidth(viewport: HeatmapViewport): number {
  if (viewport === 'tablet') return 820
  if (viewport === 'mobile') return 390
  return 1280
}

export function canvasHeight(maxY: number): number {
  return Math.min(Math.max(0, maxY) + 400, HEATMAP_MAX_Y)
}

export interface HeatmapCell {
  x: number
  y: number
  width: number
  height: number
  alpha: number
}

export function heatmapCells(points: HeatmapPoint[], width: number): HeatmapCell[] {
  const max = Math.max(1, ...points.map((point) => point.count))
  const cellWidth = width / HEATMAP_BINS
  return points.map((point) => ({
    x: Math.min(HEATMAP_BINS - 1, Math.max(0, point.x)) * cellWidth,
    y: Math.max(0, point.y) * HEATMAP_Y_BIN,
    width: cellWidth,
    height: HEATMAP_Y_BIN,
    alpha: Math.max(0.08, Math.min(0.8, (point.count / max) * 0.8)),
  }))
}
