import { describe, expect, it } from 'vitest'
import { formatBytes } from '../features/recordings/Recordings'

describe('recording formatting', () => {
  it('formats bytes', () => {
    expect(formatBytes(512)).toBe('512 B')
    expect(formatBytes(1536)).toBe('1.5 KB')
    expect(formatBytes(2 * 1024 * 1024)).toBe('2 MB')
  })
})
