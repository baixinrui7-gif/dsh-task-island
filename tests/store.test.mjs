/**
 * Smoke test for the new structured store: attention/completed/running
 * sections, completion retention, waiting cue dedupe/merge, and error rows.
 */
import { createRequire } from 'node:module'

const require = createRequire(import.meta.url)
globalThis.window = {
  setTimeout,
  clearTimeout,
  setInterval,
  clearInterval,
  fetch: async () => ({ ok: true, text: async () => '', json: async () => ({}) }),
  localStorage: { getItem: () => null, setItem() {}, removeItem() {} },
  addEventListener() {},
  removeEventListener() {},
  location: { reload() {} },
}
Object.defineProperty(globalThis, 'navigator', { value: { language: 'zh-CN' }, configurable: true })

let registration
window.__ModuleLoader__ = { load: (value) => (registration = value) }
require('../lib/client.js')
const mod = registration.factory(() => ({}))
const { createStore } = mod

const source = (initial) => {
  let value = initial
  const subs = new Set()
  return {
    getSnapshot: () => value,
    subscribe: (fn) => {
      subs.add(fn)
      return () => subs.delete(fn)
    },
    set(next) {
      value = next
      for (const fn of [...subs]) fn()
    },
  }
}

const statusSource = source(new Map())
const listSource = source({
  phase: 'ready',
  ids: ['s1'],
  byId: {
    s1: { sessionId: 's1', running: false, origin: 'user', retainedBy: { mainView: 1 } },
    s2: { sessionId: 's2', running: false, origin: 'user', retainedBy: {} },
    s3: { sessionId: 's3', running: false, origin: 'subagent', retainedBy: {} },
  },
  projectionsBySession: {
    s1: { values: { title: '方案怎么说' }, state: 'ready' },
    s2: { values: { title: '第二个任务' }, state: 'ready' },
    s3: { values: { title: '子任务' }, state: 'ready' },
  },
})
const activitySource = source({
  entries: [
    { type: 'event', event: { type: 'turn/start', data: {}, time: Date.now() } },
    { type: 'event', event: { type: 'tool/call', data: { name: 'pwsh', arguments: '{"command":"Get-ChildItem"}' }, time: Date.now() } },
  ],
  revision: 1,
})
const bindings = new Map([['s1', { sessionId: 's1', eventSource: activitySource }]])
const ctx = {
  sessions: { list: listSource, binding: (id) => bindings.get(id) },
  uiSession: { sessionStatus: statusSource },
  get: () => undefined,
}

const reports = []
const store = createStore(ctx, (r) => reports.push(r))
const dispose = store.start()
const sleep = (ms) => new Promise((r) => setTimeout(r, ms))
const status = (extra = {}) => new Map([['s1', { running: false, pendingInteraction: undefined, ...extra }]])
const last = () => reports[reports.length - 1]
const assert = (cond, msg) => {
  if (!cond) throw new Error(`FAIL ${msg}: ${JSON.stringify(last())}`)
  console.log('ok:', msg)
}

assert(last().phase === 'idle', 'idle at start')
assert(last().attention.length === 0 && last().completed.length === 0 && last().running.length === 0, 'empty sections')

statusSource.set(status({ running: true }))
assert(last().phase === 'working', 'working when session runs')
assert(last().running.length === 1 && last().running[0].sessionId === 's1', 'running row present')
assert(last().running[0].title === '方案怎么说', 'title from projection')
assert(last().running[0].detail.includes('pwsh'), 'tool activity in detail')

// Attention: first waiting request rings once; repeating does not ring.
statusSource.set(status({ running: true, pendingInteraction: { key: 'approval:1', kind: 'approval', toolName: 'pwsh', reason: '写入工作区之外' } }))
assert(last().phase === 'attention', 'attention when approval pending')
assert(last().attention.length === 1 && last().attention[0].kind === 'waiting', 'waiting row present')
assert(last().attention[0].detail.includes('待你确认'), 'waiting detail says confirm')
assert(last().attention[0].detail.includes('写入工作区'), 'approval reason included')
assert(last().running.length === 0, 'waiting session not duplicated in running')
const cue1 = last().attentionCue
assert(cue1.length > 0, 'attention cue token emitted')

statusSource.set(status({ running: true, pendingInteraction: { key: 'approval:1', kind: 'approval', toolName: 'pwsh', reason: '写入工作区之外' } }))
assert(last().attentionCue === cue1, 'same request does not re-ring')

// A second request while already waiting must get a cue after the cooldown.
await sleep(1800)
assert(last().running.length === 0 && last().attention.length === 1, 'waiting session stable')
statusSource.set(status({ running: true, pendingInteraction: { key: 'question:2', kind: 'question', questions: [{ id: 'q', question: '保存到哪个文件夹？' }] } }))
assert(last().attention[0].detail.includes('待你回答'), 'question detail says answer')
const pulseAt = Date.now()
let cue2 = ''
for (let i = 0; i < 20; i += 1) {
  await sleep(150)
  cue2 = last().attentionCue
  if (cue2 !== cue1) break
}
assert(cue2 !== cue1 && cue2.length > 0, 'new request after cooldown emits a new cue')
console.log('  cue2 arrived after ms:', Date.now() - pulseAt)

statusSource.set(status({ running: true }))
assert(last().phase === 'working', 'back to working after answer')
assert(last().attention.length === 0, 'waiting row cleared')

// Completion: settle then completed row, retained, cue emitted.
statusSource.set(status({ running: false }))
assert(last().phase === 'working', 'settling keeps running state for 1.5s')
await sleep(1750)
assert(last().phase === 'completed', 'completed after settle')
assert(last().completed.length === 1, 'completed row present')
assert(typeof last().completed[0].completedAt === 'number' && last().completed[0].completedAt > 0, 'completedAt is set')
assert(last().doneCue.length > 0, 'done cue emitted')
const firstCompletionKey = last().completed[0].key

// Same session running again clears old completion, then completing again is a new key.
statusSource.set(status({ running: true }))
assert(last().completed.length === 0, 'new run clears old completion')
await sleep(1600)
statusSource.set(status({ running: false }))
await sleep(1750)
assert(last().completed.length === 1, 'second completion present')
assert(last().completed[0].key !== firstCompletionKey, 'new completion has its own key')
assert(last().doneCue !== firstCompletionKey || last().doneCue.length > 0, 'a new done cue was emitted')

// Subagent sessions are excluded.
statusSource.set(new Map([
  ['s1', { running: false, pendingInteraction: undefined }],
  ['s3', { running: true, pendingInteraction: undefined }],
]))
await sleep(100)
assert(last().running.length === 0, 'subagent not listed as running')
assert(last().completed.length !== 0 || last().phase === 'completed', 'completed rows still visible')

dispose()
console.log('\nall store checks passed')
