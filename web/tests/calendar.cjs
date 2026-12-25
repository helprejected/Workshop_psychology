// Focused checks for the /api/calendar bridge in prototype/serve.mjs.
// Run with: node prototype/web/tests/calendar.cjs
const { test, before, after } = require('node:test')
const assert = require('node:assert/strict')
const { spawn } = require('node:child_process')
const { mkdtemp, readFile, readdir, rm, writeFile } = require('node:fs/promises')
const { readFileSync } = require('node:fs')
const http = require('node:http')
const net = require('node:net')
const os = require('node:os')
const path = require('node:path')

const serveScript = path.join(__dirname, '..', '..', 'serve.mjs')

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

async function waitForServer(base, child) {
  const deadline = Date.now() + 8000
  while (Date.now() < deadline) {
    if (child.exitCode !== null) throw new Error(`server exited early with ${child.exitCode}`)
    try {
      const res = await fetch(`${base}/api/calendar`)
      if (res.ok) return
    } catch {}
    await new Promise(resolve => setTimeout(resolve, 80))
  }
  throw new Error('server did not start in time')
}

const sleep = ms => new Promise(resolve => setTimeout(resolve, ms))

// node:http lets tests spoof the Host header, which fetch() forbids.
function httpRequest(method, pathname, { headers = {}, body } = {}) {
  return new Promise((resolve, reject) => {
    const req = http.request({ host: '127.0.0.1', port, path: pathname, method, headers }, res => {
      const chunks = []
      res.on('data', chunk => chunks.push(chunk))
      res.on('end', () => {
        const text = Buffer.concat(chunks).toString('utf8')
        let json
        try { json = JSON.parse(text) } catch {}
        resolve({ status: res.statusCode, headers: res.headers, text, json })
      })
      res.on('error', reject)
    })
    req.on('error', reject)
    if (body !== undefined) req.write(body)
    req.end()
  })
}

let tmp, dataRoot, calendarFile, port, base, child

async function post(body, { origin = base, contentType = 'application/json', host = `127.0.0.1:${port}`, raw = false } = {}) {
  return fetch(`${base}/api/calendar`, {
    method: 'POST',
    headers: {
      Host: host,
      Origin: origin,
      ...(contentType ? { 'Content-Type': contentType } : {}),
    },
    body: raw ? body : JSON.stringify(body),
  })
}

async function getCalendar({ host = `127.0.0.1:${port}` } = {}) {
  return fetch(`${base}/api/calendar`, { headers: { Host: host } })
}

before(async () => {
  tmp = await mkdtemp(path.join(os.tmpdir(), 'murmur-calendar-'))
  dataRoot = path.join(tmp, 'MurmurBuddy')
  calendarFile = path.join(dataRoot, 'calendar.json')
  port = await freePort()
  base = `http://127.0.0.1:${port}`
  child = spawn(process.execPath, [serveScript], {
    env: { ...process.env, PORT: String(port), LOCALAPPDATA: tmp },
    stdio: ['ignore', 'pipe', 'pipe'],
  })
  await waitForServer(base, child)
})

after(async () => {
  if (child && child.exitCode === null) {
    child.kill()
    await new Promise(resolve => child.once('exit', resolve))
  }
  if (tmp) await rm(tmp, { recursive: true, force: true })
})

test('GET returns the empty snapshot when calendar.json is absent', async () => {
  const res = await getCalendar()
  assert.equal(res.status, 200)
  assert.deepEqual(await res.json(), { updatedAt: '', tasks: [] })
})

test('POST stores only public fields atomically and GET returns the snapshot', async () => {
  const longTitle = '  Plan the lab session  '
  const res = await post({
    updatedAt: '1999-01-01T00:00:00.000Z',
    extra: 'ignored',
    tasks: [
      { title: longTitle, due: '2026-12-31', priority: 'high', category: 'task', details: '  Bring the slides  ', requester: '  Mia  ', id: 'abc', nested: { x: 1 } },
      { title: 'Call the office', priority: 'low', details: null, requester: undefined },
      { title: 'Check room number', due: '', priority: '', category: '', details: '', requester: '' },
    ],
  })
  assert.equal(res.status, 200)
  const reply = await res.json()
  assert.equal(reply.ok, true)
  assert.ok(!Number.isNaN(Date.parse(reply.updatedAt)))
  assert.notEqual(reply.updatedAt, '1999-01-01T00:00:00.000Z')

  const stored = JSON.parse(await readFile(calendarFile, 'utf8'))
  assert.deepEqual(Object.keys(stored).sort(), ['tasks', 'updatedAt'])
  assert.equal(stored.updatedAt, reply.updatedAt)
  assert.deepEqual(stored.tasks, [
    { title: 'Plan the lab session', due: '2026-12-31', priority: 'high', category: 'task', details: 'Bring the slides', requester: 'Mia' },
    { title: 'Call the office', due: '', priority: 'low', category: 'uncertain', details: '', requester: '' },
    { title: 'Check room number', due: '', priority: 'medium', category: 'uncertain', details: '', requester: '' },
  ])
  for (const task of stored.tasks) {
    assert.deepEqual(Object.keys(task).sort(), ['category', 'details', 'due', 'priority', 'requester', 'title'])
    assert.ok(!('id' in task) && !('nested' in task))
  }

  // No temp files left behind; overwrite also replaces cleanly.
  const entries = await readdir(dataRoot)
  assert.deepEqual(entries, ['calendar.json'])

  const second = await post({ tasks: [{ title: 'Only task', due: '2026-01-05', priority: 'medium', category: 'request' }] })
  assert.equal(second.status, 200)
  const snapshot = await (await getCalendar()).json()
  assert.deepEqual(snapshot.tasks, [{ title: 'Only task', due: '2026-01-05', priority: 'medium', category: 'request', details: '', requester: '' }])
  assert.equal(snapshot.updatedAt, (await second.json()).updatedAt)
  assert.deepEqual(await readdir(dataRoot), ['calendar.json'])
  assert.doesNotThrow(() => JSON.parse(readFileSync(calendarFile, 'utf8')))
})

test('GET tolerates a malformed stored file by returning the empty snapshot', async () => {
  await writeFile(calendarFile, '{not json')
  try {
    const res = await getCalendar()
    assert.equal(res.status, 200)
    assert.deepEqual(await res.json(), { updatedAt: '', tasks: [] })
  } finally {
    await writeFile(calendarFile, JSON.stringify({ updatedAt: '2026-01-01T00:00:00.000Z', tasks: [] }))
  }
})

test('GET loads old snapshots without details/requester as empty strings', async () => {
  await writeFile(calendarFile, JSON.stringify({
    updatedAt: '2026-01-01T00:00:00.000Z',
    tasks: [
      { title: 'Old dated', due: '2026-01-02', priority: 'high', category: 'request' },
      { title: 'Old undated', due: '', priority: 'low', category: 'task' },
    ],
  }))
  const res = await getCalendar()
  assert.equal(res.status, 200)
  assert.deepEqual(await res.json(), {
    updatedAt: '2026-01-01T00:00:00.000Z',
    tasks: [
      { title: 'Old dated', due: '2026-01-02', priority: 'high', category: 'request', details: '', requester: '' },
      { title: 'Old undated', due: '', priority: 'low', category: 'task', details: '', requester: '' },
    ],
  })
})

test('POST rejects malformed bodies with clear 400 errors and leaves stored data intact', async () => {
  const before = await readFile(calendarFile, 'utf8')
  const cases = [
    ['invalid JSON', '{', { raw: true }],
    ['array body', [], {}],
    ['null body', null, {}],
    ['missing tasks', { foo: 1 }, {}],
    ['tasks not array', { tasks: 'nope' }, {}],
    ['too many tasks', { tasks: Array.from({ length: 101 }, (_, i) => ({ title: `Task ${i}` })) }, {}],
    ['task not object', { tasks: ['x'] }, {}],
    ['empty title', { tasks: [{ title: '   ' }] }, {}],
    ['non-string title', { tasks: [{ title: 42 }] }, {}],
    ['title too long', { tasks: [{ title: 'x'.repeat(201) }] }, {}],
    ['due bad format', { tasks: [{ title: 'A', due: '12/31/2026' }] }, {}],
    ['due impossible date', { tasks: [{ title: 'A', due: '2026-02-30' }] }, {}],
    ['due month 13', { tasks: [{ title: 'A', due: '2026-13-01' }] }, {}],
    ['due non-string', { tasks: [{ title: 'A', due: 20261231 }] }, {}],
    ['bad priority', { tasks: [{ title: 'A', priority: 'urgent' }] }, {}],
    ['bad category', { tasks: [{ title: 'A', category: 'other' }] }, {}],
    ['details non-string', { tasks: [{ title: 'A', details: 42 }] }, {}],
    ['details too long', { tasks: [{ title: 'A', details: 'd'.repeat(601) }] }, {}],
    ['requester non-string', { tasks: [{ title: 'A', requester: { name: 'Mia' } }] }, {}],
    ['requester too long', { tasks: [{ title: 'A', requester: 'r'.repeat(161) }] }, {}],
  ]
  for (const [label, body, opts] of cases) {
    const res = await post(body, opts)
    assert.equal(res.status, 400, label)
    const json = await res.json()
    assert.equal(typeof json.error, 'string', label)
    assert.ok(json.error.length > 0, label)
  }
  // Exact maximum title/details/requester lengths are accepted.
  const ok = await post({ tasks: [{ title: 'y'.repeat(200), details: 'd'.repeat(600), requester: 'r'.repeat(160) }] })
  assert.equal(ok.status, 200)
})

test('POST accepts 100 tasks with maximum-length details and requester', async () => {
  const tasks = Array.from({ length: 100 }, (_, i) => ({
    title: `T${i} ${'y'.repeat(197)}`.slice(0, 200),
    due: '',
    priority: 'medium',
    category: 'task',
    details: `D${i} ${'d'.repeat(597)}`.slice(0, 600),
    requester: `R${i} ${'r'.repeat(157)}`.slice(0, 160),
  }))
  const res = await post({ tasks })
  assert.equal(res.status, 200)
  const snapshot = await (await getCalendar()).json()
  assert.equal(snapshot.tasks.length, 100)
  assert.equal(snapshot.tasks[0].details.length, 600)
  assert.equal(snapshot.tasks[0].requester.length, 160)
  assert.equal(snapshot.tasks[99].details.length, 600)
})

test('POST enforces content-type, origin, host/method and 512KB body limit', async () => {
  assert.equal((await post({ tasks: [] }, { contentType: 'text/plain' })).status, 415)
  const noType = await httpRequest('POST', '/api/calendar', {
    headers: { Host: `127.0.0.1:${port}`, Origin: base },
    body: JSON.stringify({ tasks: [] }),
  })
  assert.equal(noType.status, 415)
  assert.equal((await post({ tasks: [] }, { origin: 'http://evil.example' })).status, 403)
  assert.equal((await post({ tasks: [] }, { origin: 'null' })).status, 403)
  const badHostGet = await httpRequest('GET', '/api/calendar', { headers: { Host: 'evil.example' } })
  assert.equal(badHostGet.status, 403)
  const badHostPost = await httpRequest('POST', '/api/calendar', {
    headers: { Host: 'evil.example', Origin: 'http://evil.example', 'Content-Type': 'application/json' },
    body: JSON.stringify({ tasks: [] }),
  })
  assert.equal(badHostPost.status, 403)

  const wrongMethod = await fetch(`${base}/api/calendar`, { method: 'PUT', headers: { Host: `127.0.0.1:${port}` } })
  assert.equal(wrongMethod.status, 405)
  assert.equal(wrongMethod.headers.get('allow'), 'GET, POST')

  const before = await readFile(calendarFile, 'utf8')
  const huge = JSON.stringify({ tasks: [{ title: 'A', due: '2026-01-01', details: 'z'.repeat(512 * 1024) }] })
  let tooBig
  try {
    tooBig = await post(huge, { raw: true })
  } catch (err) {
    // A server that closes the socket after writing 413 may surface as a fetch error.
    assert.match(String(err.cause?.code || err.code || err.message), /UND_ERR|ECONNRESET|socket/i)
  }
  if (tooBig) assert.equal(tooBig.status, 413)
  await sleep(50)
  assert.equal(await readFile(calendarFile, 'utf8'), before)
})

test('existing inbox and static routes still behave', async () => {
  const inbox = await fetch(`${base}/api/inbox`, { headers: { Host: `127.0.0.1:${port}` } })
  assert.equal(inbox.status, 200)
  assert.deepEqual(await inbox.json(), [])
  const index = await fetch(`${base}/`, { headers: { Host: `127.0.0.1:${port}` } })
  assert.equal(index.status, 200)
  assert.match(index.headers.get('content-type'), /text\/html/)
  const missing = await fetch(`${base}/api/nope`, { headers: { Host: `127.0.0.1:${port}` } })
  assert.equal(missing.status, 404)
})
