export function ratio(value: number, total: number): number {
  const raw = total > 0 ? value / total : 0
  return Math.round(Math.min(1, Math.max(0, raw)) * 10000) / 10000
}

export function pixel(value: number): number {
  return Math.round(value)
}
