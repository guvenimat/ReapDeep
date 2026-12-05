const INTERACTIVE = 'a,button,input,select,textarea,label,summary,[role="button"],[role="link"],[onclick]'
const ANCHORS = ['data-rd-name', 'data-testid', 'id']

export function tagName(el: Element): string {
  return el.tagName.toLowerCase()
}

export function isIgnored(el: Element): boolean {
  return !!el.closest('.rd-no-capture, [data-rd-no-capture], input[type="password"]')
}

export function interactiveTarget(target: Element): Element {
  return target.closest(INTERACTIVE) ?? target
}

export function textOf(el: Element): string | undefined {
  const tag = tagName(el)
  if (tag === 'input' || tag === 'textarea' || tag === 'select' || el.closest('[contenteditable]')) return undefined
  const text = (el.textContent ?? '').slice(0, 1000).replace(/\s+/g, ' ').trim()
  if (!text || /\S+@\S+\.\S+/.test(text) || /\d{7,}/.test(text)) return undefined
  return text.slice(0, 100)
}

export function hrefOf(el: Element): string | undefined {
  if (tagName(el) !== 'a') return undefined
  const raw = el.getAttribute('href')
  if (!raw) return undefined
  try {
    const url = new URL(raw, location.href)
    if (url.protocol !== 'http:' && url.protocol !== 'https:') return undefined
    return url.origin + url.pathname
  } catch {
    return undefined
  }
}

function attr(el: Element, name: string): string | undefined {
  const value = el.getAttribute(name)
  return value ? value : undefined
}

function cssEscape(value: string): string {
  if (typeof CSS !== 'undefined' && CSS.escape) return CSS.escape(value)
  return value.replace(/[\\"]/g, '\\$&')
}

function attrSelector(name: string, value: string): string {
  return `[${name}="${value.replace(/\\/g, '\\\\').replace(/"/g, '\\"')}"]`
}

function anchorFor(el: Element): { el: Element; selector: string } | undefined {
  for (const name of ANCHORS) {
    let current: Element | null = el
    for (let level = 0; current && level < 5; level++) {
      const value = attr(current, name)
      if (value) return { el: current, selector: name === 'id' ? `#${cssEscape(value)}` : attrSelector(name, value) }
      current = current.parentElement
    }
  }
  return undefined
}

function nthOfType(el: Element): string {
  const parent = el.parentElement
  const index = parent ? Array.from(parent.children).filter((child) => child.tagName === el.tagName).indexOf(el) + 1 : 1
  return `${tagName(el)}:nth-of-type(${Math.max(1, index)})`
}

function pathFrom(root: Element, el: Element): string {
  const parts: string[] = []
  let current: Element | null = el
  while (current && current !== root) {
    parts.unshift(nthOfType(current))
    current = current.parentElement
  }
  return parts.join(' > ')
}

export function selectorOf(el: Element): string {
  const anchor = anchorFor(el)
  if (anchor) {
    const path = pathFrom(anchor.el, el)
    const value = path ? `${anchor.selector} > ${path}` : anchor.selector
    return value.length <= 300 ? value : anchor.selector
  }
  const parts: string[] = []
  let current: Element | null = el
  for (let level = 0; current && level < 5; level++) {
    parts.unshift(nthOfType(current))
    current = current.parentElement
  }
  return parts.join(' > ').slice(0, 300)
}

export function chainOf(el: Element): string {
  const parts: string[] = []
  let current: Element | null = el
  for (let level = 0; current && level < 5; level++) {
    const classes = Array.from(current.classList).slice(0, 3).map((name) => `.${name}`).join('')
    parts.push(`${tagName(current)}${current.id ? `#${current.id}` : ''}${classes}`)
    current = current.parentElement
  }
  return parts.join(' < ').slice(0, 500)
}
