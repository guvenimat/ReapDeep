import { spawn, spawnSync } from 'node:child_process'
import { copyFileSync, mkdirSync, mkdtempSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

const env = (name, fallback) => process.env[name] ?? fallback
const dash = env('RD_DASHBOARD', 'http://localhost:3000')
const api = env('RD_API', 'http://localhost:8001/api/v1')
const email = env('RD_EMAIL')
const password = env('RD_PASSWORD')
const imagesDir = env('RD_IMAGES')
const chromePath = env('RD_CHROME', 'C:/Program Files/Google/Chrome/Application/chrome.exe')
const ffmpeg = env('RD_FFMPEG', 'ffmpeg')
const only = (env('RD_ONLY', '') || '').split(',').map((s) => s.trim()).filter(Boolean)
const projectName = env('RD_PROJECT', 'Demo Shop')
if (!email || !password || !imagesDir) throw new Error('RD_EMAIL, RD_PASSWORD and RD_IMAGES are required')

const sleep = (ms) => new Promise((r) => setTimeout(r, ms))

let cookie = ''
async function call(method, path, body, projectId) {
  const headers = { 'Content-Type': 'application/json', Cookie: cookie }
  if (projectId) headers['X-Project-Id'] = String(projectId)
  const res = await fetch(api + path, { method, headers, body: body ? JSON.stringify(body) : undefined })
  const set = res.headers.getSetCookie?.() ?? []
  if (set.length) cookie = set.map((c) => c.split(';')[0]).join('; ')
  if (!res.ok) throw new Error(`${method} ${path} -> ${res.status}`)
  return res.status === 204 ? null : res.json()
}

await call('POST', '/auth/login', { email, password })
const me = await call('GET', '/auth/me')
const project = me.projects.find((p) => p.name === projectName)
if (!project) throw new Error(`project '${projectName}' not found; run demo-data.ps1 first`)
const pid = project.id
const byName = (list, name, what) => {
  const found = list.find((x) => x.name === name)
  if (!found) throw new Error(`${what} '${name}' not found in '${projectName}'; run demo-data.ps1 -Reset`)
  return found
}
const dashboards = (await call('GET', '/dashboards', null, pid)).dashboards
const cohorts = (await call('GET', '/cohorts', null, pid)).cohorts
const experiments = (await call('GET', '/experiments', null, pid)).experiments
const insights = (await call('GET', '/insights', null, pid)).insights
const overview = byName(dashboards, 'Demo Shop overview', 'dashboard')
const abandoned = byName(cohorts, 'Abandoned carts', 'cohort')
const conversion = byName(experiments, 'One-page checkout: purchase conversion', 'experiment')
const funnel = byName(insights, 'Purchase funnel', 'insight')
const lifecycle = byName(insights, 'Weekly visitor lifecycle', 'insight')
const rfm = byName(insights, 'Customer segments (RFM)', 'insight')

const q = (state) => encodeURIComponent(JSON.stringify(state))
const click = (selector, flag) =>
  `(function(){const b=document.querySelector(${JSON.stringify(selector)});if(b&&!window.${flag}){window.${flag}=1;b.click()}})()`
const idle = "!document.querySelector('.skeleton') && !document.querySelector('.spinner')"
const formula = {
  series: [{ event: 'purchase', metric: 'sum', property: 'amount' }, { event: 'purchase', metric: 'unique_users' }],
  filters: [], deduplicate: false, chart: 'line', formula: 'A / B', compare: true,
}
const action = {
  series: [{ event: 'action:Shopping', metric: 'unique_users' }, { event: 'purchase', metric: 'unique_users' }],
  filters: [], deduplicate: false, chart: 'line',
}
const question = 'Sepete ekleyip satın almayanlar en çok hangi cihazdan geliyor?'
const typeQuestion = "(function(){const t=document.querySelector('textarea[aria-label=Question]');if(!t||window.__q)return;window.__q=1;" +
  `Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype,'value').set.call(t,${JSON.stringify(question)});` +
  "t.dispatchEvent(new Event('input',{bubbles:true}))})()"
const flagEditor = [{ run: click("button[aria-label='Edit win-back-offer']", '__fe'), ready: "document.querySelector('[data-testid=flag-editor]')" }]
const flagsReady = `document.querySelector('[data-testid=flags-table] tbody tr') && ${idle}`

const scenes = [
  { name: 'tour-01', hash: `#/dashboards/${overview.id}?range=30d`, ready: `document.querySelectorAll('svg path').length > 10 && ${idle}` },
  { name: 'tour-02', hash: '#/web?range=30d', ready: `document.querySelector('[data-testid=web-pages] tbody tr') && document.querySelector('[data-testid=web-chart] svg') && ${idle}` },
  { name: 'tour-03', hash: `#/trends?range=30d&q=${q(formula)}`, ready: `document.querySelector('[data-testid=trends-chart] path') && ${idle}` },
  { name: 'tour-04', hash: `#/trends?range=30d&q=${q(action)}`, ready: `document.querySelector('[data-testid=trends-chart] path') && document.querySelector('[data-testid=trends-table] tbody tr') && ${idle}` },
  { name: 'tour-05', hash: `#/funnels?range=30d&insight=${funnel.id}&q=${q(funnel.query)}`, ready: `document.querySelector('button.dropoff') && ${idle}` },
  { name: 'tour-06', hash: `#/lifecycle?range=30d&insight=${lifecycle.id}&q=${q(lifecycle.query)}`, ready: `document.querySelector('[data-testid=lifecycle-chart] svg path[fill]') && ${idle}` },
  { name: 'tour-07', hash: `#/rfm?insight=${rfm.id}&q=${q(rfm.query)}`, ready: `document.querySelector('[data-testid=rfm-grid] td') && document.querySelector('[data-testid=rfm-segments] tbody tr') && ${idle}` },
  { name: 'tour-08', hash: `#/cohorts/${abandoned.id}`, ready: `document.querySelector('[data-testid=cohort-detail]') && ${idle}` },
  { name: 'tour-09', hash: '#/flags', ready: flagsReady, steps: flagEditor },
  { name: 'tour-10', hash: `#/experiments/${conversion.id}`, ready: `document.querySelector('.verdict, [data-testid=experiment-results]') && ${idle}`, timeout: 60 },
  { name: 'tour-11', hash: '#/alerts', ready: `document.querySelector('[data-testid=alerts-card]') && ${idle}`,
    steps: [{ run: click("button[aria-label='Edit alert']", '__ae'), ready: "document.querySelector('[data-testid=alert-send-test]')" }] },
  { name: 'tour-12', hash: '#/ai', ready: "document.querySelector('textarea[aria-label=Question]')", settle: 2500,
    steps: [
      { run: "[...document.querySelectorAll('button')].find((b) => b.textContent === 'Write a note now').click()", pause: 1500,
        ready: "!/Writing…/.test(document.body.textContent)", timeout: 150 },
      { run: typeQuestion, pause: 300 },
      { run: "document.querySelector('.ai-ask').requestSubmit()", ready: "document.querySelector('.ai-answer') && !/Thinking/.test(document.body.textContent)", timeout: 90 },
    ] },
  { name: 'flags', hash: '#/flags', ready: flagsReady, steps: flagEditor },
]
mkdirSync(imagesDir, { recursive: true })
const wanted = scenes.filter((s) => !only.length || only.includes(s.name) || (only.includes('tour') && s.name.startsWith('tour-')))
const frames = mkdtempSync(join(tmpdir(), 'rd-frames-'))
const port = 9444
const chrome = spawn(chromePath, [
  '--headless=new', '--disable-gpu', '--no-first-run', '--hide-scrollbars', `--remote-debugging-port=${port}`,
  `--user-data-dir=${mkdtempSync(join(tmpdir(), 'rd-chrome-'))}`, '--window-size=1440,900', 'about:blank',
], { stdio: 'ignore' })

try {
  let version
  for (let i = 0; i < 60 && !version; i++) {
    try { version = await (await fetch(`http://127.0.0.1:${port}/json/version`)).json() } catch { await sleep(250) }
  }
  if (!version) throw new Error('Chrome DevTools did not start')
  const target = await (await fetch(`http://127.0.0.1:${port}/json/new?about:blank`, { method: 'PUT' })).json()
  const ws = new WebSocket(target.webSocketDebuggerUrl)
  await new Promise((resolve, reject) => { ws.onopen = resolve; ws.onerror = reject })
  let nextId = 0
  const pending = new Map()
  ws.onmessage = (m) => {
    const msg = JSON.parse(m.data)
    if (msg.id && pending.has(msg.id)) { pending.get(msg.id)(msg); pending.delete(msg.id) }
  }
  const cdp = (method, params = {}) => new Promise((resolve) => {
    const id = ++nextId
    pending.set(id, resolve)
    ws.send(JSON.stringify({ id, method, params }))
  })
  const evaluate = async (expression) =>
    (await cdp('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true })).result?.result?.value
  const waitFor = async (js, seconds = 40) => {
    const deadline = Date.now() + seconds * 1000
    while (Date.now() < deadline) {
      if (await evaluate(`Boolean(document.readyState === 'complete' && (${js}) && !document.querySelector('.stale'))`)) return true
      await sleep(250)
    }
    return false
  }
  const metrics = (height) => cdp('Emulation.setDeviceMetricsOverride', { width: 1440, height, deviceScaleFactor: 1, mobile: false })

  await cdp('Page.enable')
  await metrics(900)
  await cdp('Page.navigate', { url: dash + '/' })
  await waitFor("document.querySelector('[data-testid=login-form]') || document.querySelector('[data-testid=user-email]')")
  if (await evaluate("Boolean(document.querySelector('[data-testid=login-form]'))")) {
    const fill = (name, value) => evaluate(`(function(){const i=document.querySelector('[data-testid=login-form] input[name=${name}]');` +
      `Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(i,${JSON.stringify(value)});i.dispatchEvent(new Event('input',{bubbles:true}))})()`)
    await fill('email', email)
    await fill('password', password)
    await sleep(200)
    await evaluate("document.querySelector('[data-testid=login-form]').requestSubmit()")
    if (!(await waitFor("document.querySelector('[data-testid=user-email]')"))) throw new Error('dashboard login failed')
  }
  await evaluate(`localStorage.setItem('reapdeep.projectId', '${pid}')`)

  let incomplete = 0
  for (const shot of wanted) {
    await evaluate(`localStorage.setItem('reapdeep.theme', '${shot.theme ?? 'dark'}')`)
    await metrics(shot.height ?? 900)
    await cdp('Page.navigate', { url: 'about:blank' })
    await sleep(200)
    await cdp('Page.navigate', { url: dash + '/' + shot.hash })
    await sleep(500)
    let ok = await waitFor(shot.ready, shot.timeout ?? 40)
    for (const step of shot.steps ?? []) {
      await evaluate(step.run)
      await sleep(step.pause ?? 400)
      ok = (await waitFor(step.ready ?? 'true', step.timeout ?? 40)) && ok
    }
    await sleep(shot.settle ?? 1200)
    const png = await cdp('Page.captureScreenshot', { format: 'png' })
    const file = join(shot.name.startsWith('tour-') ? frames : imagesDir, shot.name + '.png')
    writeFileSync(file, Buffer.from(png.result.data, 'base64'))
    if (!ok) incomplete++
    console.log(`${ok ? 'OK  ' : 'SLOW'} ${shot.name} -> ${file}`)
  }
  ws.close()

  const tour = wanted.filter((s) => s.name.startsWith('tour-'))
  if (tour.length === scenes.filter((s) => s.name.startsWith('tour-')).length) {
    const list = tour.flatMap((s) => [`file '${join(frames, s.name + '.png').replaceAll('\\', '/')}'`, 'duration 1.8'])
    list.push(list.at(-2))
    writeFileSync(join(frames, 'list.txt'), list.join('\n') + '\n')
    const gif = join(frames, 'tour.gif')
    const r = spawnSync(ffmpeg, ['-y', '-loglevel', 'error', '-f', 'concat', '-safe', '0', '-i', join(frames, 'list.txt'),
      '-vf', 'scale=960:600:flags=lanczos,split[a][b];[a]palettegen=max_colors=96:stats_mode=full[p];[b][p]paletteuse=dither=none',
      '-loop', '0', gif], { stdio: 'inherit' })
    if (r.status !== 0) throw new Error('ffmpeg failed to build the tour GIF')
    copyFileSync(gif, join(imagesDir, 'tour.gif'))
    console.log(`OK   tour.gif -> ${join(imagesDir, 'tour.gif')}`)
  } else if (tour.length) {
    console.log(`Tour frames only (no GIF): ${frames}`)
  }
  if (incomplete) console.log(`${incomplete} screenshot(s) were taken after a readiness timeout; open them before committing`)
} finally {
  chrome.kill()
}
