import { describe, expect, it } from 'vitest'
import { canvasHeight, heatmapCells, viewportWidth } from '../features/heatmaps/draw'

describe('heatmap drawing', () => {
  it('maps viewport widths', () => {
    expect(viewportWidth('desktop')).toBe(1280)
    expect(viewportWidth('tablet')).toBe(820)
    expect(viewportWidth('mobile')).toBe(390)
    expect(viewportWidth('all')).toBe(1280)
  })

  it('uses 50 x bins and 20 px y bins', () => {
    const cells = heatmapCells([{ x: 49, y: 3, count: 4 }], 1000)
    expect(cells[0]).toMatchObject({ x: 980, y: 60, width: 20, height: 20 })
  })

  it('clamps negative and oversized bins', () => {
    const cells = heatmapCells([{ x: -2, y: -1, count: 1 }, { x: 80, y: 1000, count: 1 }], 500)
    expect(cells[0].x).toBe(0)
    expect(cells[1].x).toBe(490)
    expect(cells[1].y).toBe(20000)
  })

  it('uses the maximum count for alpha', () => {
    const cells = heatmapCells([{ x: 0, y: 0, count: 1 }, { x: 1, y: 0, count: 10 }], 500)
    expect(cells[0].alpha).toBeCloseTo(0.08)
    expect(cells[1].alpha).toBeCloseTo(0.8)
  })

  it('caps the canvas height', () => {
    expect(canvasHeight(0)).toBe(400)
    expect(canvasHeight(21000)).toBe(20000)
  })
})
