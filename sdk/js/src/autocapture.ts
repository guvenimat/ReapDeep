import type { Properties, ReapDeep } from './index'
import { pixel, ratio } from './autocapture/coords'
import { chainOf, hrefOf, interactiveTarget, isIgnored, selectorOf, tagName, textOf } from './autocapture/dom'

export interface AutocaptureOptions {
  clicks?: boolean
  forms?: boolean
  rageclicks?: boolean
  maxEventsPerPage?: number
}

interface Burst {
  time: number
  x: number
  y: number
  count: number
  fired: boolean
}

const DEFAULTS: Required<AutocaptureOptions> = { clicks: true, forms: true, rageclicks: true, maxEventsPerPage: 300 }

function targetOf(event: Event): Element | undefined {
  return event.target instanceof Element ? event.target : undefined
}

export function enableAutocapture(client: Pick<ReapDeep, 'capture'>, options: AutocaptureOptions = {}): () => void {
  if (typeof window === 'undefined' || typeof document === 'undefined') return () => {}
  const cfg = { ...DEFAULTS, ...options }
  const cap = Math.max(1, Math.floor(cfg.maxEventsPerPage))
  let count = 0
  let path = location.pathname
  let burst: Burst | undefined

  function emit(event: string, properties: Properties): void {
    if (count >= cap) return
    count++
    client.capture(event, properties)
  }

  function elementProps(el: Element): Properties {
    const props: Properties = {
      $el_tag: tagName(el),
      $el_selector: selectorOf(el),
      $el_chain: chainOf(el),
    }
    if (el.id) props.$el_id = el.id
    const text = textOf(el)
    if (text) props.$el_text = text
    const href = hrefOf(el)
    if (href) props.$el_href = href
    return props
  }

  function clickProps(event: MouseEvent, el: Element): Properties {
    const width = document.documentElement.scrollWidth || window.innerWidth
    return {
      ...elementProps(el),
      $click_x_ratio: ratio(event.pageX, width),
      $click_y: pixel(event.pageY),
      $viewport_width: pixel(window.innerWidth),
      $viewport_height: pixel(window.innerHeight),
      $page_height: pixel(document.documentElement.scrollHeight),
    }
  }

  function sampleBurst(event: MouseEvent, el: Element): void {
    if (!cfg.rageclicks) return
    const now = Date.now()
    if (!burst || now - burst.time > 1000 || Math.hypot(event.pageX - burst.x, event.pageY - burst.y) > 30) {
      burst = { time: now, x: event.pageX, y: event.pageY, count: 1, fired: false }
      return
    }
    burst.count++
    if (!burst.fired && burst.count >= 3) {
      burst.fired = true
      emit('$rageclick', clickProps(event, el))
    }
  }

  function onClick(event: MouseEvent): void {
    const raw = targetOf(event)
    if (!raw) return
    const target = interactiveTarget(raw)
    if (isIgnored(raw) || isIgnored(target)) return
    if (cfg.clicks) emit('$autocapture', { $event_type: 'click', ...clickProps(event, target) })
    sampleBurst(event, target)
  }

  function onSubmit(event: Event): void {
    if (!cfg.forms) return
    const target = targetOf(event)
    if (!target || isIgnored(target)) return
    emit('$autocapture', { $event_type: 'submit', ...elementProps(target) })
  }

  function onChange(event: Event): void {
    if (!cfg.forms) return
    const target = targetOf(event)
    if (!target || isIgnored(target)) return
    emit('$autocapture', { $event_type: 'change', ...elementProps(target) })
  }

  function resetPage(): void {
    count = 0
    burst = undefined
    path = location.pathname
  }

  function onPath(): void {
    if (location.pathname !== path) resetPage()
  }

  const previous = history.pushState
  const wrapped: History['pushState'] = function (this: History, ...args: Parameters<History['pushState']>) {
    previous.apply(this, args)
    onPath()
  }
  history.pushState = wrapped
  const onPop = () => onPath()

  document.addEventListener('click', onClick, true)
  document.addEventListener('submit', onSubmit, true)
  document.addEventListener('change', onChange, true)
  window.addEventListener('popstate', onPop)

  return () => {
    document.removeEventListener('click', onClick, true)
    document.removeEventListener('submit', onSubmit, true)
    document.removeEventListener('change', onChange, true)
    window.removeEventListener('popstate', onPop)
    if (history.pushState === wrapped) history.pushState = previous
  }
}

export { enableAutocapture as enable }
