import { afterEach, describe, expect, it, vi } from 'vitest'
import { ApiError, api } from '../api/client'

describe('API errors', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('carry the status, message, code and field of the response', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(JSON.stringify({ error: 'name is required (at most 100 characters)', code: 'validation.required', field: 'name' }), { status: 400 })))
    const err = await api.me().catch((e: unknown) => e)
    expect(err).toBeInstanceOf(ApiError)
    expect(err).toMatchObject({ status: 400, message: 'name is required (at most 100 characters)', code: 'validation.required', field: 'name' })
  })

  it('fall back to the status when the body is not JSON', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response('gateway down', { status: 502 })))
    const err = await api.me().catch((e: unknown) => e)
    expect(err).toMatchObject({ status: 502, message: 'HTTP 502', code: undefined })
  })
})
