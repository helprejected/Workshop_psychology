import { createServer, get as httpGet } from 'node:http'
import { readFile, readdir, lstat, mkdir, writeFile, rename, unlink } from 'node:fs/promises'
import { randomUUID } from 'node:crypto'
import { spawn } from 'node:child_process'
import os from 'node:os'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const root = path.join(path.dirname(fileURLToPath(import.meta.url)), 'web')
const port = Number(process.env.PORT || 4173)
const types = { '.html': 'text/html; charset=utf-8', '.css': 'text/css; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.svg': 'image/svg+xml', '.png': 'image/png', '.webp': 'image/webp', '.woff2': 'font/woff2', '.txt': 'text/plain; charset=utf-8' }

// Local-only data written and read by the buddy helper.
const localAppData = process.env.LOCALAPPDATA || path.join(os.homedir(), 'AppData', 'Local')
const dataRoot = path.join(localAppData, 'MurmurBuddy')
const inboxDir = path.join(dataRoot, 'inbox')
const feedbackFile = path.join(dataRoot, 'feedback.json')
const calendarFile = path.join(dataRoot, 'calendar.json')
const guidFile = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\.json$/i
const maxInboxFiles = 500
const maxInboxRecordBytes = 1024 * 1024
const maxFeedbackChars = 2000
const maxFeedbackBodyBytes = 16 * 1024
const maxCalendarBodyBytes = 512 * 1024
const maxCalendarTasks = 100
const maxCalendarTitleChars = 200
const maxCalendarDetailChars = 600
const maxCalendarRequesterChars = 160
const calendarPriorities = new Set(['high', 'medium', 'low'])
const calendarCategories = new Set(['task', 'request', 'uncertain'])
const loopbackHosts = new Set([`127.0.0.1:${port}`, `localhost:${port}`])

function sendJson(res, status, value, extraHeaders = {}) {
  res.writeHead(status, {
    'Content-Type': 'application/json; charset=utf-8',
    'Cache-Control': 'no-store',
    'X-Content-Type-Options': 'nosniff',
    ...extraHeaders,
  })
  res.end(JSON.stringify(value))
}

function readBody(req, limit) {
  return new Promise((resolve, reject) => {
    const chunks = []
    let size = 0
    let done = false
    const fail = (status) => {
      if (done) return
      done = true
      reject(Object.assign(new Error('request body rejected'), { status }))
    }
    req.on('data', (chunk) => {
      if (done) return
      size += chunk.length
      if (size > limit) return fail(413)
      chunks.push(chunk)
    })
    req.on('end', () => {
      if (done) return
      done = true
      resolve(Buffer.concat(chunks))
    })
    req.on('error', (err) => {
      if (done) return
      done = true
      reject(err)
    })
  })
}

async function readInbox() {
  let names
  try {
    names = await readdir(inboxDir)
  } catch (err) {
    if (err.code === 'ENOENT' || err.code === 'ENOTDIR') return []
    throw err
  }
  const records = []
  for (const name of names.filter((entry) => guidFile.test(entry)).slice(0, maxInboxFiles)) {
    try {
      const file = path.join(inboxDir, name)
      const info = await lstat(file)
      if (!info.isFile() || info.size > maxInboxRecordBytes) continue
      const parsed = JSON.parse(await readFile(file, 'utf8'))
      if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) continue
      // Project only the public record fields; never expose anything else a file may carry.
      records.push({
        id: typeof parsed.id === 'string' && parsed.id ? parsed.id : name.slice(0, -'.json'.length),
        createdAt: typeof parsed.createdAt === 'string' ? parsed.createdAt : '',
        transcript: typeof parsed.transcript === 'string' ? parsed.transcript : '',
        items: Array.isArray(parsed.items) ? parsed.items : [],
      })
    } catch {
      // Skip unreadable or malformed inbox entries.
    }
  }
  return records
}

function cleanFeedbackMessage(value) {
  if (typeof value !== 'string') return null
  // Plain text summary: trim, flatten line breaks, drop control characters, then enforce a hard bound.
  const plain = value
    .replace(/[\r\n\t]+/g, ' ')
    .replace(/[\u0000-\u001f\u007f]/g, '')
    .trim()
  if (!plain) return null
  if (plain.length > maxFeedbackChars) return null
  return plain
}

async function writeFeedback(message) {
  await mkdir(dataRoot, { recursive: true })
  const payload = JSON.stringify({ message, createdAt: new Date().toISOString() }, null, 2) + '\n'
  const temp = path.join(dataRoot, `.feedback.${process.pid}.${randomUUID()}.tmp`)
  try {
    await writeFile(temp, payload, { encoding: 'utf8', mode: 0o600 })
    await rename(temp, feedbackFile)
  } catch (err) {
    await unlink(temp).catch(() => {})
    throw err
  }
}

function isCalendarDate(value) {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value)) return false
  const [year, month, day] = value.split('-').map(Number)
  const date = new Date(Date.UTC(year, month - 1, day))
  return date.getUTCFullYear() === year && date.getUTCMonth() === month - 1 && date.getUTCDate() === day
}

function cleanCalendarTask(value, index) {
  if (!value || typeof value !== 'object' || Array.isArray(value)) {
    return { error: `tasks[${index}] must be an object` }
  }
  const title = typeof value.title === 'string' ? value.title.trim() : ''
  if (!title || title.length > maxCalendarTitleChars) {
    return { error: `tasks[${index}].title must be a non-empty string of at most ${maxCalendarTitleChars} characters` }
  }
  let due = ''
  if (value.due !== undefined && value.due !== null) {
    if (typeof value.due !== 'string') return { error: `tasks[${index}].due must be a YYYY-MM-DD date or empty` }
    due = value.due.trim()
    if (due && !isCalendarDate(due)) return { error: `tasks[${index}].due must be a valid YYYY-MM-DD date or empty` }
  }
  let priority = 'medium'
  if (value.priority !== undefined && value.priority !== null && value.priority !== '') {
    if (typeof value.priority !== 'string' || !calendarPriorities.has(value.priority)) {
      return { error: `tasks[${index}].priority must be high, medium, or low` }
    }
    priority = value.priority
  }
  let category = 'uncertain'
  if (value.category !== undefined && value.category !== null && value.category !== '') {
    if (typeof value.category !== 'string' || !calendarCategories.has(value.category)) {
      return { error: `tasks[${index}].category must be task, request, or uncertain` }
    }
    category = value.category
  }
  let details = ''
  if (value.details !== undefined && value.details !== null) {
    if (typeof value.details !== 'string') {
      return { error: `tasks[${index}].details must be a string of at most ${maxCalendarDetailChars} characters` }
    }
    details = value.details.trim()
    if (details.length > maxCalendarDetailChars) {
      return { error: `tasks[${index}].details must be a string of at most ${maxCalendarDetailChars} characters` }
    }
  }
  let requester = ''
  if (value.requester !== undefined && value.requester !== null) {
    if (typeof value.requester !== 'string') {
      return { error: `tasks[${index}].requester must be a string of at most ${maxCalendarRequesterChars} characters` }
    }
    requester = value.requester.trim()
    if (requester.length > maxCalendarRequesterChars) {
      return { error: `tasks[${index}].requester must be a string of at most ${maxCalendarRequesterChars} characters` }
    }
  }
  // Project only the public calendar fields; never persist extra properties.
  return { task: { title, due, priority, category, details, requester } }
}

function cleanCalendarSnapshot(value) {
  if (!value || typeof value !== 'object' || Array.isArray(value)) return null
  if (typeof value.updatedAt !== 'string') return null
  if (!Array.isArray(value.tasks) || value.tasks.length > maxCalendarTasks) return null
  const tasks = []
  for (let index = 0; index < value.tasks.length; index += 1) {
    const result = cleanCalendarTask(value.tasks[index], index)
    if (result.error) return null
    tasks.push(result.task)
  }
  return { updatedAt: value.updatedAt, tasks }
}

async function readCalendar() {
  const empty = { updatedAt: '', tasks: [] }
  try {
    const info = await lstat(calendarFile)
    if (!info.isFile() || info.size > maxCalendarBodyBytes) return empty
    const snapshot = cleanCalendarSnapshot(JSON.parse(await readFile(calendarFile, 'utf8')))
    return snapshot || empty
  } catch {
    return empty
  }
}

async function writeCalendar(tasks) {
  await mkdir(dataRoot, { recursive: true })
  const updatedAt = new Date().toISOString()
  const payload = JSON.stringify({ updatedAt, tasks }, null, 2) + '\n'
  const temp = path.join(dataRoot, `.calendar.${process.pid}.${randomUUID()}.tmp`)
  try {
    await writeFile(temp, payload, { encoding: 'utf8', mode: 0o600 })
    await rename(temp, calendarFile)
  } catch (err) {
    await unlink(temp).catch(() => {})
    throw err
  }
  return updatedAt
}

async function handleApi(req, res, url) {
  const host = req.headers.host
  if (!host || !loopbackHosts.has(host)) {
    return sendJson(res, 403, { error: 'Forbidden' })
  }

  if (url.pathname === '/api/inbox') {
    if (req.method !== 'GET') {
      return sendJson(res, 405, { error: 'Method not allowed' }, { Allow: 'GET' })
    }
    const records = await readInbox()
    return sendJson(res, 200, records)
  }

  if (url.pathname === '/api/feedback') {
    if (req.method !== 'POST') {
      return sendJson(res, 405, { error: 'Method not allowed' }, { Allow: 'POST' })
    }
    const origin = req.headers.origin
    if (!origin || origin !== `http://${host}`) {
      return sendJson(res, 403, { error: 'Forbidden' })
    }
    const contentType = String(req.headers['content-type'] || '').split(';')[0].trim().toLowerCase()
    if (contentType !== 'application/json') {
      return sendJson(res, 415, { error: 'Expected application/json' })
    }
    let raw
    try {
      raw = await readBody(req, maxFeedbackBodyBytes)
    } catch (err) {
      if (err.status === 413) {
        sendJson(res, 413, { error: 'Message too large' }, { Connection: 'close' })
        req.destroy()
        return
      }
      throw err
    }
    let body
    try {
      body = JSON.parse(raw.toString('utf8'))
    } catch {
      return sendJson(res, 400, { error: 'Invalid JSON' })
    }
    if (!body || typeof body !== 'object' || Array.isArray(body)) {
      return sendJson(res, 400, { error: 'Expected a JSON object' })
    }
    const message = cleanFeedbackMessage(body.message)
    if (!message) {
      return sendJson(res, 400, { error: 'message must be a non-empty string of at most 2000 characters' })
    }
    await writeFeedback(message)
    return sendJson(res, 200, { ok: true })
  }

  if (url.pathname === '/api/calendar') {
    if (req.method === 'GET') {
      return sendJson(res, 200, await readCalendar())
    }
    if (req.method !== 'POST') {
      return sendJson(res, 405, { error: 'Method not allowed' }, { Allow: 'GET, POST' })
    }
    const origin = req.headers.origin
    if (!origin || origin !== `http://${host}`) {
      return sendJson(res, 403, { error: 'Forbidden' })
    }
    const contentType = String(req.headers['content-type'] || '').split(';')[0].trim().toLowerCase()
    if (contentType !== 'application/json') {
      return sendJson(res, 415, { error: 'Expected application/json' })
    }
    let raw
    try {
      raw = await readBody(req, maxCalendarBodyBytes)
    } catch (err) {
      if (err.status === 413) {
        sendJson(res, 413, { error: 'Calendar too large' }, { Connection: 'close' })
        req.destroy()
        return
      }
      throw err
    }
    let body
    try {
      body = JSON.parse(raw.toString('utf8'))
    } catch {
      return sendJson(res, 400, { error: 'Invalid JSON' })
    }
    if (!body || typeof body !== 'object' || Array.isArray(body)) {
      return sendJson(res, 400, { error: 'Expected a JSON object' })
    }
    if (!Array.isArray(body.tasks)) {
      return sendJson(res, 400, { error: 'tasks must be an array' })
    }
    if (body.tasks.length > maxCalendarTasks) {
      return sendJson(res, 400, { error: `tasks must contain at most ${maxCalendarTasks} items` })
    }
    const tasks = []
    for (let index = 0; index < body.tasks.length; index += 1) {
      const result = cleanCalendarTask(body.tasks[index], index)
      if (result.error) return sendJson(res, 400, { error: result.error })
      tasks.push(result.task)
    }
    const updatedAt = await writeCalendar(tasks)
    return sendJson(res, 200, { ok: true, updatedAt })
  }

  return sendJson(res, 404, { error: 'Not found' })
}

const server = createServer(async (req, res) => {
  try {
    const url = new URL(req.url, `http://127.0.0.1:${port}`)
    if (url.pathname === '/api' || url.pathname.startsWith('/api/')) {
      return await handleApi(req, res, url)
    }
    if (req.method !== 'GET' && req.method !== 'HEAD') { res.writeHead(405); return res.end() }
    const requested = decodeURIComponent(url.pathname) === '/' ? '/index.html' : decodeURIComponent(url.pathname)
    const file = path.resolve(root, '.' + requested)
    if (!file.startsWith(root + path.sep)) { res.writeHead(403); return res.end() }
    const body = await readFile(file)
    res.writeHead(200, { 'Content-Type': types[path.extname(file)] || 'application/octet-stream', 'Cache-Control': 'no-store' })
    res.end(req.method === 'HEAD' ? undefined : body)
  } catch {
    res.writeHead(404, { 'Content-Type': 'text/plain; charset=utf-8' })
    res.end('Not found')
  }
})

const url = `http://127.0.0.1:${port}`
const open = process.argv.includes('--open')

function openBrowser(target) {
  const opener = process.platform === 'win32' ? ['cmd', ['/c', 'start', '', target]] : [process.platform === 'darwin' ? 'open' : 'xdg-open', [target]]
  spawn(opener[0], opener[1], { stdio: 'ignore', detached: true }).unref()
}

function fetchLoopback(target, timeoutMs = 2000) {
  return new Promise((resolve, reject) => {
    const req = httpGet(target, { headers: { 'Cache-Control': 'no-store' } }, (res) => {
      const chunks = []
      let size = 0
      res.on('data', (chunk) => { size += chunk.length; if (size <= 1024 * 1024) chunks.push(chunk) })
      res.on('end', () => resolve({ statusCode: res.statusCode, headers: res.headers, body: Buffer.concat(chunks) }))
      res.on('error', reject)
    })
    req.setTimeout(timeoutMs, () => req.destroy(new Error('request timed out')))
    req.on('error', reject)
  })
}

async function isMurmurDashboard() {
  try {
    const index = await readFile(path.join(root, 'index.html'))
    const res = await fetchLoopback(`${url}/`)
    if (res.statusCode !== 200) return false
    if (!String(res.headers['content-type'] || '').startsWith('text/html')) return false
    return res.body.equals(index)
  } catch {
    return false
  }
}

server.on('error', async (err) => {
  if (err.code !== 'EADDRINUSE') {
    console.error(`Could not start the Murmur dashboard: ${err.message}`)
    process.exitCode = 1
    return
  }
  if (open && await isMurmurDashboard()) {
    console.log(`Murmur demo is already running at ${url} — opening it in your browser.`)
    openBrowser(url)
    return
  }
  console.error(open
    ? `Port ${port} on 127.0.0.1 is already in use by something other than the Murmur dashboard. Close that program or set PORT to a different port.`
    : `Port ${port} on 127.0.0.1 is already in use. The Murmur dashboard may already be running at ${url}, or another program is using the port (set PORT to change it).`)
  process.exitCode = 1
})

server.listen(port, '127.0.0.1', () => {
  console.log(`Murmur demo is running at ${url}`)
  if (open) openBrowser(url)
})
