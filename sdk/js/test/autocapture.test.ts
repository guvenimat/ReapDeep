import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ReapDeep } from '../src/index'
import { enableAutocapture } from '../src/autocapture'

type Sent = { event: string; properties: Record<string, unknown> }

let fetchMock: ReturnType<typeof vi.fn>
let disable: (() => void) | undefined

const client = () => new ReapDeep('pk_test', { apiHost: 'http://ingest.local/', autoPageview: false })

const sent = (): Sent[] => fetchMock.mock.calls
  .filter((call) => call[1]?.body)
  .flatMap((call) => (JSON.parse(call[1].body) as { batch: Sent[] }).batch)

function click(el: Element, x = 10, y = 10): void {
  const event = new MouseEvent('click', { bubbles: true, cancelable: true, clientX: x, clientY: y })
  Object.defineProperty(event, 'pageX', { value: x })
  Object.defineProperty(event, 'pageY', { value: y })
  el.dispatchEvent(event)
}

async function flush(rd: ReapDeep): Promise<Sent[]> {
  await rd.flush()
  return sent()
}

beforeEach(() => {
  vi.useFakeTimers()
  vi.setSystemTime(1_000)
  localStorage.clear()
  document.body.innerHTML = ''
  history.replaceState(null, '', '/products')
  Object.defineProperty(window, 'innerWidth', { configurable: true, value: 1280 })
  Object.defineProperty(window, 'innerHeight', { configurable: true, value: 800 })
  Object.defineProperty(document.documentElement, 'scrollWidth', { configurable: true, value: 1000 })
  Object.defineProperty(document.documentElement, 'scrollHeight', { configurable: true, value: 3000 })
  fetchMock = vi.fn().mockResolvedValue({ ok: true, status: 202 })
  vi.stubGlobal('fetch', fetchMock)
})

afterEach(() => {
  disable?.()
  disable = undefined
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('autocapture', () => {
  it('emits a click with an anchored selector and an element chain', async () => {
    document.body.innerHTML = '<div data-rd-name="card"><button id="buy" class="primary">Buy now</button></div>'
    const rd = client()
    disable = enableAutocapture(rd)
    click(document.querySelector('button')!)
    const events = await flush(rd)
    expect(events).toHaveLength(1)
    expect(events[0]).toMatchObject({
      event: '$autocapture',
      properties: {
        $event_type: 'click',
        $el_tag: 'button',
        $el_id: 'buy',
        $el_text: 'Buy now',
        $el_selector: '[data-rd-name="card"] > button:nth-of-type(1)',
      },
    })
    expect(events[0].properties.$el_chain).toContain('button#buy.primary')
  })

  it('falls back to a tag and nth-of-type path', async () => {
    document.body.innerHTML = '<div><section><button>Go</button></section></div>'
    const rd = client()
    disable = enableAutocapture(rd)
    click(document.querySelector('button')!)
    const [event] = await flush(rd)
    expect(event.properties.$el_selector).toContain('button:nth-of-type(1)')
    expect(event.properties.$el_selector).toContain(' > ')
    expect(event.properties.$el_selector).not.toContain('data-rd-name')
  })

  it('anchors on an id', async () => {
    document.body.innerHTML = '<button id="buy">Buy</button>'
    const rd = client()
    disable = enableAutocapture(rd)
    click(document.querySelector('button')!)
    const [event] = await flush(rd)
    expect(event.properties.$el_selector).toBe('#buy')
  })

  it('masks email-like and long digit text and truncates text at 100', async () => {
    document.body.innerHTML = '<button id="a">buy@example.com</button><button id="b">1234567</button><button id="c">' + 'x'.repeat(120) + '</button>'
    const rd = client()
    disable = enableAutocapture(rd)
    click(document.querySelector('#a')!)
    click(document.querySelector('#b')!)
    click(document.querySelector('#c')!)
    const events = await flush(rd)
    expect(events[0].properties.$el_text).toBeUndefined()
    expect(events[1].properties.$el_text).toBeUndefined()
    expect(events[2].properties.$el_text).toHaveLength(100)
  })

  it('never captures a typed value and omits text for form controls', async () => {
    document.body.innerHTML = '<input id="email" value="secret@example.com">'
    const rd = client()
    disable = enableAutocapture(rd)
    click(document.querySelector('input')!)
    const [event] = await flush(rd)
    expect(event.properties.$el_text).toBeUndefined()
    expect(JSON.stringify(event.properties)).not.toContain('secret@example.com')
  })

  it('ignores password inputs and rd-no-capture ancestors', async () => {
    document.body.innerHTML = '<input id="password" type="password" value="hunter2"><div class="rd-no-capture"><button id="hidden">Hidden</button></div>'
    const rd = client()
    disable = enableAutocapture(rd)
    click(document.querySelector('#password')!)
    click(document.querySelector('#hidden')!)
    expect(await flush(rd)).toEqual([])
  })

  it('captures submit and change without field values', async () => {
    document.body.innerHTML = '<form><input name="email" value="secret@example.com"></form>'
    const rd = client()
    disable = enableAutocapture(rd)
    const form = document.querySelector('form')!
    const input = form.querySelector('input')!
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
    input.dispatchEvent(new Event('change', { bubbles: true }))
    const events = await flush(rd)
    expect(events.map((event) => event.properties.$event_type)).toEqual(['submit', 'change'])
    expect(JSON.stringify(events)).not.toContain('secret@example.com')
  })

  it('strips query strings and hashes from link href', async () => {
    document.body.innerHTML = '<a id="cart" href="https://shop.example/cart?coupon=SECRET#top">Cart</a>'
    const rd = client()
    disable = enableAutocapture(rd)
    click(document.querySelector('a')!)
    const [event] = await flush(rd)
    expect(event.properties.$el_href).toBe('https://shop.example/cart')
    expect(JSON.stringify(event.properties)).not.toContain('SECRET')
  })

  it('emits exactly one rageclick for a burst', async () => {
    document.body.innerHTML = '<button id="buy">Buy</button>'
    const rd = client()
    disable = enableAutocapture(rd)
    const button = document.querySelector('button')!
    click(button, 100, 200)
    vi.setSystemTime(1_200)
    click(button, 105, 205)
    vi.setSystemTime(1_400)
    click(button, 110, 210)
    const events = await flush(rd)
    expect(events.filter((event) => event.event === '$autocapture')).toHaveLength(3)
    expect(events.filter((event) => event.event === '$rageclick')).toHaveLength(1)
  })

  it('stops after maxEventsPerPage and resets on a path change', async () => {
    document.body.innerHTML = '<button id="buy">Buy</button>'
    const rd = client()
    disable = enableAutocapture(rd, { maxEventsPerPage: 1, rageclicks: false })
    const button = document.querySelector('button')!
    click(button)
    click(button)
    expect((await flush(rd)).filter((event) => event.event === '$autocapture')).toHaveLength(1)
    history.pushState(null, '', '/next')
    click(button)
    expect((await flush(rd)).filter((event) => event.event === '$autocapture')).toHaveLength(2)
  })

  it('removes listeners on disable and restores only its own pushState wrapper', () => {
    document.body.innerHTML = '<button id="buy">Buy</button>'
    const rd = client()
    const before = history.pushState
    disable = enableAutocapture(rd)
    const wrapped = history.pushState
    expect(wrapped).not.toBe(before)
    disable()
    expect(history.pushState).toBe(before)
    click(document.querySelector('button')!)
    expect(sent()).toEqual([])
    disable = undefined
  })

  it('computes click ratios and viewport dimensions', async () => {
    document.body.innerHTML = '<button id="buy">Buy</button>'
    const rd = client()
    disable = enableAutocapture(rd)
    click(document.querySelector('button')!, 500, 420)
    const [event] = await flush(rd)
    expect(event.properties).toMatchObject({
      $click_x_ratio: 0.5,
      $click_y: 420,
      $viewport_width: 1280,
      $viewport_height: 800,
      $page_height: 3000,
    })
  })
})
