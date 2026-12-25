// Dashboard -> buddy calendar publishing checks, run against the real serve.mjs on a temp port/LOCALAPPDATA.
// Run with: NODE_PATH=<playwright-core node_modules> node prototype/web/tests/calendar-publish.cjs
const { chromium } = require('playwright-core')
const assert = require('node:assert/strict')
const { spawn } = require('node:child_process')
const { mkdtemp, readFile, rm } = require('node:fs/promises')
const net = require('node:net')
const os = require('node:os')
const path = require('node:path')

const serveScript = path.join(__dirname, '..', '..', 'serve.mjs')
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms))

function freePort() {
  return new Promise((resolve, reject) => {
    const probe = net.createServer()
    probe.once('error', reject)
    probe.listen(0, '127.0.0.1', () => {
      const { port } = probe.address()
      probe.close(() => resolve(port))
    })
  })
}

async function waitForFile(file, predicate, label) {
  const deadline = Date.now() + 5000
  let last
  while (Date.now() < deadline) {
    try {
      const parsed = JSON.parse(await readFile(file, 'utf8'))
      last = parsed
      if (predicate(parsed)) return parsed
    } catch {}
    await sleep(50)
  }
  throw new Error(`timed out waiting for ${label}; last calendar.json: ${JSON.stringify(last)}`)
}

async function test(browser, port, calendarFile) {
  const page = await browser.newPage({ viewport: { width: 1280, height: 850 } })
  page.setDefaultTimeout(8000)
  const errors = []
  page.on('pageerror', error => errors.push(error))

  const base = { time: Date.now(), note: 'n1' }
  const seeded = [
    { ...base, id: 't1', title: 'Beta', due: '2026-12-30', priority: 'high', category: 'task', details: '  Bring the slides  ', requester: ' Prof. Lin ' },
    { ...base, id: 't2', title: 'Alpha', due: '2026-12-30', priority: 'medium', category: 'request', details: 'Before noon', requester: 'Mia' },
    { ...base, id: 't3', title: 'Zeta', due: '2026-12-25', priority: 'low', category: 'task' },
    { ...base, id: 't4', title: 'Undated high', priority: 'high', category: 'task' },
    { ...base, id: 't5', title: 'Undated low', priority: 'low', category: 'request' },
    { ...base, id: 't6', title: '  Spaced  ', due: '2026-02-30', priority: 'urgent', category: 'weird' },
    { ...base, id: 't7', title: 'Pending task', due: '2026-12-20', priority: 'high', category: 'task', pending: true, requester: 'Mia', details: 'secret' },
    { ...base, id: 't8', title: 'Done task', due: '2026-12-21', priority: 'high', category: 'task', done: true },
    { ...base, id: 't9', title: 'Rejected task', due: '2026-12-22', priority: 'high', category: 'task', rejectedAt: Date.now() },
  ]
  const state = { tasks: seeded, notes: [{ id: 'n1', name: 'Voice note', time: Date.now(), text: 'note' }], imported: [], reviewTime: '20:00', cooldown: 7 }
  await page.addInitScript(value => {
    if (!localStorage.getItem('murmur-v2')) localStorage.setItem('murmur-v2', JSON.stringify(value))
  }, state)
  await page.goto(`http://127.0.0.1:${port}/`)

  // Once after initial load: accepted only, sorted by due asc (undated last), priority, title; normalized fields only.
  const first = await waitForFile(calendarFile, data => Array.isArray(data.tasks) && data.tasks.some(t => t.title === 'Alpha'), 'initial publish')
  assert.ok(!Number.isNaN(Date.parse(first.updatedAt)))
  assert.deepEqual(Object.keys(first).sort(), ['tasks', 'updatedAt'])
  assert.deepEqual(first.tasks, [
    { title: 'Zeta', due: '2026-12-25', priority: 'low', category: 'task', details: '', requester: '' },
    { title: 'Beta', due: '2026-12-30', priority: 'high', category: 'task', details: 'Bring the slides', requester: 'Prof. Lin' },
    { title: 'Alpha', due: '2026-12-30', priority: 'medium', category: 'request', details: 'Before noon', requester: 'Mia' },
    { title: 'Undated high', due: '', priority: 'high', category: 'task', details: '', requester: '' },
    { title: 'Spaced', due: '', priority: 'medium', category: 'uncertain', details: '', requester: '' },
    { title: 'Undated low', due: '', priority: 'low', category: 'request', details: '', requester: '' },
  ])
  for (const task of first.tasks) {
    assert.deepEqual(Object.keys(task).sort(), ['category', 'details', 'due', 'priority', 'requester', 'title'])
  }

  // Accepting the pending task publishes it with its details/requester; internal fields never leak.
  const beforeAccept = first.updatedAt
  await page.locator('article').filter({ hasText: 'Pending task' }).locator('[data-action=accept]').click()
  const second = await waitForFile(calendarFile, data => data.updatedAt !== beforeAccept && data.tasks.some(t => t.title === 'Pending task'), 'publish after accept')
  const accepted = second.tasks.find(t => t.title === 'Pending task')
  assert.deepEqual(accepted, { title: 'Pending task', due: '2026-12-20', priority: 'high', category: 'task', details: 'secret', requester: 'Mia' })
  assert.deepEqual(Object.keys(accepted).sort(), ['category', 'details', 'due', 'priority', 'requester', 'title'])
  assert.deepEqual(second.tasks.map(t => t.title), ['Pending task', 'Zeta', 'Beta', 'Alpha', 'Undated high', 'Spaced', 'Undated low'])

  // Completing a task removes it from the calendar.
  const beforeDone = second.updatedAt
  await page.locator('article').filter({ hasText: 'Zeta' }).locator('[data-action=check]').click()
  const third = await waitForFile(calendarFile, data => data.updatedAt !== beforeDone && !data.tasks.some(t => t.title === 'Zeta'), 'publish after complete')
  assert.ok(!third.tasks.some(t => t.title === 'Done task'))
  assert.ok(!third.tasks.some(t => t.title === 'Rejected task'))

  // Manual task added in the dialog gets published too.
  const beforeAdd = third.updatedAt
  await page.click('#add')
  await page.fill('#task-title', 'Manual task')
  await page.selectOption('#importance', 'high')
  await page.selectOption('#kind', 'request')
  await page.fill('#requester', '  Mia  ')
  await page.fill('#due', '2026-12-24')
  await page.fill('#details', '  Bring the demo  ')
  await page.click('dialog .dark')
  const fourth = await waitForFile(calendarFile, data => data.updatedAt !== beforeAdd && data.tasks.some(t => t.title === 'Manual task'), 'publish after manual add')
  assert.deepEqual(fourth.tasks.map(t => t.title), ['Pending task', 'Manual task', 'Beta', 'Alpha', 'Undated high', 'Spaced', 'Undated low'])
  assert.deepEqual(fourth.tasks[1], { title: 'Manual task', due: '2026-12-24', priority: 'high', category: 'request', details: 'Bring the demo', requester: 'Mia' })

  // Newer undated tasks are published newest-added-first, even below a higher-priority older undated task.
  await page.click('#add')
  await page.fill('#task-title', 'Fresh undated high')
  await page.selectOption('#importance', 'high')
  await page.selectOption('#kind', 'task')
  await page.click('dialog .dark')
  const afterFirstUndated = await waitForFile(calendarFile, data => data.tasks.some(t => t.title === 'Fresh undated high'), 'publish after first undated add')
  await sleep(20)
  const beforeSecondUndated = afterFirstUndated.updatedAt
  await page.click('#add')
  await page.fill('#task-title', 'Fresher undated low')
  await page.selectOption('#importance', 'low')
  await page.selectOption('#kind', 'request')
  await page.click('dialog .dark')
  const fifth = await waitForFile(calendarFile, data => data.updatedAt !== beforeSecondUndated && data.tasks.some(t => t.title === 'Fresher undated low'), 'publish after second undated add')
  assert.deepEqual(fifth.tasks.map(t => t.title), [
    'Pending task', 'Manual task', 'Beta', 'Alpha',
    'Fresher undated low', 'Fresh undated high', 'Undated high', 'Spaced', 'Undated low',
  ])
  assert.deepEqual(fifth.tasks.find(t => t.title === 'Fresher undated low'), { title: 'Fresher undated low', due: '', priority: 'low', category: 'request', details: '', requester: '' })
  assert.deepEqual(fifth.tasks.find(t => t.title === 'Fresh undated high'), { title: 'Fresh undated high', due: '', priority: 'high', category: 'task', details: '', requester: '' })
  for (const task of fifth.tasks) {
    assert.deepEqual(Object.keys(task).sort(), ['category', 'details', 'due', 'priority', 'requester', 'title'])
  }

  // Existing dashboard storage/task keys stay unchanged by publishing.
  const stored = await page.evaluate(() => JSON.parse(localStorage.getItem('murmur-v2')))
  assert.ok(Array.isArray(stored.tasks) && stored.tasks.some(t => t.title === 'Zeta' && t.done))
  assert.ok(stored.tasks.some(t => t.title === 'Done task'))
  await page.getByText('Inbox up to date').waitFor()

  // Failures are silent: no toast, no page errors.
  await page.route('**/api/calendar', route => route.abort())
  await page.locator('article').filter({ hasText: 'Manual task' }).locator('[data-action=priority]').click()
  await page.locator('#menu button').filter({ hasText: 'Low' }).click()
  await sleep(500)
  assert.equal(await page.locator('#toast').isHidden(), true)
  assert.deepEqual(errors, [])
  await page.unroute('**/api/calendar')
  await page.close()
  console.log('Calendar browser publishing checks passed')
}

;(async () => {
  const tmp = await mkdtemp(path.join(os.tmpdir(), 'murmur-calendar-ui-'))
  const dataRoot = path.join(tmp, 'MurmurBuddy')
  const calendarFile = path.join(dataRoot, 'calendar.json')
  const port = await freePort()
  const child = spawn(process.execPath, [serveScript], {
    env: { ...process.env, PORT: String(port), LOCALAPPDATA: tmp },
    stdio: ['ignore', 'pipe', 'pipe'],
  })
  const browser = await chromium.launch({ channel: 'msedge' })
  try {
    const deadline = Date.now() + 8000
    for (;;) {
      if (child.exitCode !== null) throw new Error(`server exited early with ${child.exitCode}`)
      try { if ((await fetch(`http://127.0.0.1:${port}/api/calendar`)).ok) break } catch {}
      if (Date.now() > deadline) throw new Error('server did not start in time')
      await sleep(80)
    }
    await test(browser, port, calendarFile)
  } finally {
    await browser.close()
    if (child.exitCode === null) {
      child.kill()
      await new Promise(resolve => child.once('exit', resolve))
    }
    await rm(tmp, { recursive: true, force: true })
  }
})().catch(error => { console.error(error); process.exitCode = 1 })
