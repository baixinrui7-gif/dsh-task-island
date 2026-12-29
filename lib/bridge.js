/**
 * dsh-task-hud — host half.
 *
 * Two jobs:
 *   1. run a tiny loopback bridge between the browser half (state) and the
 *      desktop island widget (display, acknowledgements + focus requests);
 *   2. start the WPF widget when it is not already running, and let it keep
 *      running independently across DSH lifecycle changes.
 *
 * Endpoints (127.0.0.1 only, fixed port range):
 *   POST /state         browser -> host: structured task sections + cues
 *   GET  /widget/state  widget  -> host: latest state (acked completions filtered)
 *   POST /ack           widget  -> host: mark completionKeys as viewed
 *   POST /focus         widget  -> host: { sessionId } the user clicked
 *   GET  /bridge        browser -> host: { seq, sessionId } pending focus
 *   GET  /health        liveness probe used for port discovery
 */
import { spawn } from 'node:child_process'
import { createServer } from 'node:http'
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { homedir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

/** Cordis plugin name used by loader diagnostics. */
export const name = 'task-hud'

const RATE = 44100
const PORT_BASE = 47654
const PORT_TRIES = 20

/** Runtime state directory: WAV cache, widget log, endpoint marker. */
function cacheDir() {
  const home = process.env.DSH_HOME || join(homedir(), '.dsh')
  return join(home, 'cache', 'dsh-task-hud')
}

/** Append one diagnostic line; never throws. */
function makeLogger(dir) {
  const file = join(dir, 'host.log')
  return (line) => {
    try {
      writeFileSync(file, `${new Date().toISOString()} ${line}\n`, { flag: 'a' })
    } catch {
      /* logging is best-effort */
    }
  }
}

/** Wrap 16-bit mono samples in a RIFF/WAVE container. */
function toWav(samples) {
  const data = Buffer.alloc(samples.length * 2)
  for (let i = 0; i < samples.length; i += 1) {
    const clamped = Math.max(-1, Math.min(1, samples[i]))
    data.writeInt16LE(Math.round(clamped * 32767), i * 2)
  }
  const header = Buffer.alloc(44)
  header.write('RIFF', 0)
  header.writeUInt32LE(36 + data.length, 4)
  header.write('WAVE', 8)
  header.write('fmt ', 12)
  header.writeUInt32LE(16, 16)
  header.writeUInt16LE(1, 20)
  header.writeUInt16LE(1, 22)
  header.writeUInt32LE(RATE, 24)
  header.writeUInt32LE(RATE * 2, 28)
  header.writeUInt16LE(2, 32)
  header.writeUInt16LE(16, 34)
  header.write('data', 36)
  header.writeUInt32LE(data.length, 40)
  return Buffer.concat([header, data])
}

/** Add one enveloped, slightly warm sine note into a sample buffer. */
function addTone(buf, start, duration, freq, gain) {
  const offset = Math.floor(start * RATE)
  const count = Math.floor(duration * RATE)
  for (let i = 0; i < count; i += 1) {
    const t = i / RATE
    const envelope = Math.min(1, t / 0.004) * Math.exp(-t * 3.2)
    const phase = 2 * Math.PI * freq * t
    const timbre = Math.sin(phase) + 0.22 * Math.sin(2 * phase) + 0.07 * Math.sin(3 * phase)
    const index = offset + i
    if (index < buf.length) buf[index] += gain * envelope * timbre
  }
  return buf
}

/** Scale a rendered buffer so its loudest sample sits just below full scale. */
function normalize(buf, peak = 0.95) {
  let loudest = 0
  for (let i = 0; i < buf.length; i += 1) loudest = Math.max(loudest, Math.abs(buf[i]))
  if (loudest === 0) return buf
  const gain = peak / loudest
  for (let i = 0; i < buf.length; i += 1) buf[i] *= gain
  return buf
}

/** Rising two-note chime: "that is finished". */
function renderDone() {
  const buf = new Float64Array(Math.ceil(0.78 * RATE))
  addTone(buf, 0.0, 0.2, 1046.5, 1.0)
  addTone(buf, 0.1, 0.6, 1568.0, 0.9)
  return toWav(normalize(buf))
}

/** Three insistent pings plus a lower tone: "you have to decide something". */
function renderAttention() {
  const buf = new Float64Array(Math.ceil(1.0 * RATE))
  addTone(buf, 0.0, 0.14, 740.0, 1.0)
  addTone(buf, 0.18, 0.14, 740.0, 1.0)
  addTone(buf, 0.36, 0.14, 740.0, 1.0)
  addTone(buf, 0.54, 0.42, 554.37, 0.9)
  return toWav(normalize(buf))
}

/** Render both cues once; the widget owns playback. */
function ensureSounds(dir, log) {
  const files = {
    done: join(dir, 'done.wav'),
    attention: join(dir, 'attention.wav'),
  }
  for (const [kind, file] of Object.entries(files)) {
    if (existsSync(file)) continue
    writeFileSync(file, kind === 'done' ? renderDone() : renderAttention())
    log(`rendered ${kind}.wav`)
  }
}

/** Read a JSON request body with a small size bound. */
function readBody(req) {
  return new Promise((resolve) => {
    const chunks = []
    let size = 0
    req.on('data', (chunk) => {
      size += chunk.length
      if (size <= 64 * 1024) chunks.push(chunk)
    })
    req.on('end', () => {
      try {
        resolve(JSON.parse(Buffer.concat(chunks).toString('utf8')))
      } catch {
        resolve(undefined)
      }
    })
    req.on('error', () => resolve(undefined))
  })
}

/** Find the widget executable that ships beside this plugin. */
function widgetPath() {
  const here = dirname(fileURLToPath(import.meta.url))
  return join(here, '..', 'widget', 'hud.exe')
}

/**
 * Install the bridge and the desktop widget.
 * @param ctx - Cordis context of the Host process.
 */
export function apply(ctx) {
  if (process.platform !== 'win32') return

  const standalone = process.env.DSH_TASK_HUD_STANDALONE === '1'
  const dir = cacheDir()
  const log = makeLogger(dir)
  let server
  let widget
  let port = 0
  let state = {
    phase: 'idle',
    title: '',
    detail: '',
    sessionId: '',
    attention: [],
    completed: [],
    running: [],
    updatedAt: 0,
  }
  let focusSeq = 0
  let focusSession = ''
  let lastLaunchAt = 0
  /** completionKey -> acknowledged timestamp (kept for 5 minutes) */
  const acks = new Map()
  const ACK_TTL = 300000

  const pruneAcks = () => {
    const now = Date.now()
    let changed = false
    for (const [key, at] of [...acks]) {
      if (now - at > ACK_TTL) {
        acks.delete(key)
        changed = true
      }
    }
    return changed
  }
  const saveAcks = () => {
    pruneAcks()
    try {
      writeFileSync(join(dir, 'acks.json'), JSON.stringify([...acks]))
    } catch {
      /* acknowledged state is best effort */
    }
  }
  try {
    mkdirSync(dir, { recursive: true })
    ensureSounds(dir, log)
    const raw = readFileSync(join(dir, 'acks.json'), 'utf8')
    const parsed = JSON.parse(raw)
    if (Array.isArray(parsed)) {
      for (const item of parsed) {
        if (Array.isArray(item) && typeof item[0] === 'string' && typeof item[1] === 'number') acks.set(item[0], item[1])
      }
    }
    pruneAcks()
  } catch (error) {
    if (error?.code !== 'ENOENT') log(`setup failed: ${error?.message ?? error}`)
  }

  const sanitizeRows = (value, mapper) => (Array.isArray(value) ? value.slice(0, 50).map(mapper) : [])

  const respond = (res, status, body, type = 'application/json') => {
    res.writeHead(status, {
      'content-type': type,
      'access-control-allow-origin': '*',
      'cache-control': 'no-store',
    })
    res.end(typeof body === 'string' ? body : JSON.stringify(body))
  }

  const handle = async (req, res) => {
    const url = new URL(req.url ?? '/', 'http://127.0.0.1')
    if (req.method === 'OPTIONS') {
      res.writeHead(204, {
        'access-control-allow-origin': '*',
        'access-control-allow-methods': 'GET, POST, OPTIONS',
        'access-control-allow-headers': 'content-type',
      })
      res.end()
      return
    }
    if (url.pathname === '/health') {
      respond(res, 200, 'dsh-task-hud', 'text/plain')
      return
    }
    if (url.pathname === '/state' && req.method === 'POST') {
      const body = await readBody(req)
      if (body && typeof body === 'object') {
        const phase = String(body.phase ?? 'idle')
        if (phase !== state.phase) log(`browser state -> ${phase}`)
        state = {
          phase,
          title: String(body.title ?? ''),
          detail: String(body.detail ?? ''),
          sessionId: String(body.sessionId ?? ''),
          startedAt: Number(body.startedAt ?? 0) || 0,
          doneUntil: Number(body.doneUntil ?? 0) || 0,
          durationMs: Number.isFinite(Number(body.durationMs)) ? Number(body.durationMs) : -1,
          attentionKey: String(body.attentionKey ?? ''),
          doneKey: String(body.doneKey ?? ''),
          doneCue: String(body.doneCue ?? ''),
          doneCueAt: Number(body.doneCueAt ?? 0) || 0,
          attentionCue: String(body.attentionCue ?? ''),
          attentionCueAt: Number(body.attentionCueAt ?? 0) || 0,
          attention: sanitizeRows(body.attention, (row) => ({
            key: String(row?.key ?? ''),
            source: String(row?.source ?? 'deepseek'),
            sessionId: String(row?.sessionId ?? ''),
            title: String(row?.title ?? ''),
            project: String(row?.project ?? ''),
            detail: String(row?.detail ?? ''),
            kind: String(row?.kind ?? 'waiting'),
            attentionKey: String(row?.attentionKey ?? ''),
            startedAt: Number(row?.startedAt ?? 0) || 0,
            waitingSince: Number(row?.waitingSince ?? 0) || 0,
          })),
          completed: sanitizeRows(body.completed, (row) => ({
            key: String(row?.key ?? ''),
            source: String(row?.source ?? 'deepseek'),
            sessionId: String(row?.sessionId ?? ''),
            title: String(row?.title ?? ''),
            project: String(row?.project ?? ''),
            detail: String(row?.detail ?? ''),
            completedAt: Number(row?.completedAt ?? 0) || 0,
            durationMs: Number(row?.durationMs ?? -1),
          })),
          running: sanitizeRows(body.running, (row) => ({
            source: String(row?.source ?? 'deepseek'),
            sessionId: String(row?.sessionId ?? ''),
            title: String(row?.title ?? ''),
            project: String(row?.project ?? ''),
            detail: String(row?.detail ?? ''),
            startedAt: Number(row?.startedAt ?? 0) || 0,
          })),
          taskTotal: Number(body.taskTotal ?? 0) || 0,
          tasks: sanitizeRows(body.tasks, (task) => ({
            sessionId: String(task?.sessionId ?? ''),
            title: String(task?.title ?? ''),
            detail: String(task?.detail ?? ''),
            phase: String(task?.phase ?? 'working'),
            startedAt: Number(task?.startedAt ?? 0) || 0,
          })),
          updatedAt: Date.now(),
        }
        pruneAcks()
        const unackedCompleted = state.completed.filter((row) => !acks.has(row.key))
        if (state.attention.length > 0 || state.running.length > 0 || unackedCompleted.length > 0) ensureWidget()
      }
      respond(res, 200, { ok: true })
      return
    }
    if (url.pathname === '/widget/state') {
      pruneAcks()
      const completed = state.completed.filter((row) => !acks.has(row.key))
      respond(res, 200, { ...state, completed, build: 5, updatedAt: state.updatedAt || 0 })
      return
    }
    if (url.pathname === '/ack' && req.method === 'POST') {
      const body = await readBody(req)
      const now = Date.now()
      if (body && Array.isArray(body.keys)) {
        for (const key of body.keys) if (typeof key === 'string' && key !== '') acks.set(key, now)
      }
      saveAcks()
      respond(res, 200, { ok: true })
      return
    }
    if (url.pathname === '/focus' && req.method === 'POST') {
      const body = await readBody(req)
      const sessionId = typeof body?.sessionId === 'string' ? body.sessionId : ''
      if (sessionId !== '') {
        focusSeq += 1
        focusSession = sessionId
        log(`focus requested for ${sessionId.slice(0, 18)} (seq ${focusSeq})`)
      }
      respond(res, 200, { ok: true, seq: focusSeq })
      return
    }
    if (url.pathname === '/focus-result' && req.method === 'POST') {
      const body = await readBody(req)
      log(`focus result: ok=${body?.ok} reason=${String(body?.reason ?? '').slice(0, 80)}`)
      respond(res, 200, { ok: true })
      return
    }
    if (url.pathname === '/bridge') {
      respond(res, 200, { seq: focusSeq, sessionId: focusSession })
      return
    }
    if (url.pathname === '/shutdown' && req.method === 'POST' && standalone) {
      respond(res, 200, { ok: true })
      log('shutdown requested; releasing the port for the DSH plugin')
      setTimeout(() => {
        try {
          server?.close()
        } catch {
          /* already closed */
        }
        try {
          widget?.kill()
        } catch {
          /* already gone */
        }
        process.exit(0)
      }, 120)
      return
    }
    respond(res, 404, { error: 'not-found' })
  }

  const listen = (candidate) =>
    new Promise((resolve, reject) => {
      const instance = createServer((req, res) => {
        handle(req, res).catch((error) => {
          log(`request failed: ${error?.message ?? error}`)
          try {
            respond(res, 500, { error: 'internal' })
          } catch {
            /* response already closed */
          }
        })
      })
      instance.once('error', reject)
      instance.listen(candidate, '127.0.0.1', () => resolve(instance))
    })

  const start = async () => {
    // A manual (standalone) bridge may still hold the default port from an
    // earlier run; ask it to step aside so this instance owns the channel.
    for (let offset = 0; offset < PORT_TRIES; offset += 1) {
      const candidate = PORT_BASE + offset
      try {
        const response = await fetch(`http://127.0.0.1:${candidate}/health`, { signal: AbortSignal.timeout(600) })
        if (!response.ok || !(await response.text()).includes('dsh-task-hud')) continue
        await fetch(`http://127.0.0.1:${candidate}/shutdown`, { method: 'POST' }).catch(() => {})
        log(`asked an existing bridge on ${candidate} to step aside`)
        await new Promise((resolve) => setTimeout(resolve, 500))
      } catch {
        /* nothing on this port */
      }
    }
    for (let offset = 0; offset < PORT_TRIES; offset += 1) {
      const candidate = PORT_BASE + offset
      try {
        server = await listen(candidate)
        port = candidate
        break
      } catch (error) {
        if (error?.code !== 'EADDRINUSE') {
          log(`listen failed on ${candidate}: ${error?.message ?? error}`)
          return
        }
      }
    }
    if (port === 0) {
      log('no free port for the HUD bridge')
      return
    }
    log(`bridge listening on 127.0.0.1:${port}`)
    try {
      writeFileSync(join(dir, 'endpoint.json'), JSON.stringify({ port, startedAt: Date.now() }))
    } catch {
      /* endpoint marker is informational */
    }
    launchIfNeeded()
  }

  /** True when an island widget is already alive (it may have been started by autostart). */
  const widgetAlive = () => {
    if (widget !== undefined && widget.exitCode === null) return true
    try {
      const pid = Number(readFileSync(join(dir, 'widget.pid'), 'utf8').trim())
      if (!Number.isFinite(pid) || pid <= 0) return false
      process.kill(pid, 0)
      return true
    } catch {
      return false
    }
  }

  const launch = () => {
    if (widgetAlive()) return
    const exe = widgetPath()
    if (!existsSync(exe)) {
      log(`widget missing at ${exe}`)
      return
    }
    try {
      widget = spawn(exe, [String(port)], { windowsHide: true, stdio: 'ignore', detached: false })
      lastLaunchAt = Date.now()
      widget.on('exit', (code) => {
        widget = undefined
        log(`widget exited (${code ?? 'signal'})`)
      })
      widget.unref?.()
      log(`widget started (pid ${widget.pid ?? '?'})`)
    } catch (error) {
      log(`widget spawn failed: ${error?.message ?? error}`)
    }
  }

  const launchIfNeeded = () => {
    if (widgetAlive()) {
      log('widget already running; leaving the island alive')
      return
    }
    launch()
  }

  /** Re-launch a widget that exited; throttled so a storm cannot spawn many. */
  const ensureWidget = () => {
    if (widgetAlive()) return
    if (Date.now() - lastLaunchAt < 15000) return
    log('widget not running; launching for activity')
    launch()
  }

  start().catch((error) => log(`bridge start failed: ${error?.message ?? error}`))

  ctx.effect(() => () => {
    log('disposing bridge (island widget keeps running)')
    try {
      server?.close()
    } catch {
      /* already closed */
    }
    server = undefined
  }, 'task-hud: bridge')
}
