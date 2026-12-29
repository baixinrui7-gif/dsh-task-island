/**
 * Standalone runner for the HUD bridge + widget, used to exercise the exact
 * host plugin body without a DSH Loader entry (e.g. while the profile entry is
 * waiting for an app restart). Not part of the plugin; safe to delete.
 *
 * The flag lets `lib/index.js` accept a /shutdown request so the real DSH
 * plugin can take the port over later without a conflict.
 */
process.env.DSH_TASK_HUD_STANDALONE = '1'
const { apply } = await import('./lib/index.js')

const cleanups = []
const ctx = {
  effect: (fn) => {
    const dispose = fn()
    if (typeof dispose === 'function') cleanups.push(dispose)
    return dispose
  },
}

apply(ctx)
console.log('bridge runner started')

const shutdown = () => {
  for (const dispose of cleanups.splice(0)) {
    try {
      dispose()
    } catch {
      /* ignore */
    }
  }
  process.exit(0)
}
process.on('SIGINT', shutdown)
process.on('SIGTERM', shutdown)
