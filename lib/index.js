/**
 * dsh-task-hud — Loader entry (thin bootstrapper).
 *
 * This file stays deliberately tiny: it must import even if the bridge half has
 * a problem. It records "entry imported" / "entry apply" / any failure in the
 * HUD cache log, then loads the real bridge with a dynamic import so a failure
 * there is visible as a stack instead of a silent inactive entry.
 */
import { appendFileSync, mkdirSync } from 'node:fs'
import { homedir } from 'node:os'
import { join } from 'node:path'

const stateDir = join(process.env.DSH_HOME || join(homedir(), '.dsh'), 'cache', 'dsh-task-hud')

/** Append one diagnostic line; never throws. */
function log(line) {
  try {
    mkdirSync(stateDir, { recursive: true })
    appendFileSync(join(stateDir, 'host.log'), `${new Date().toISOString()} ${line}\n`)
  } catch {
    /* logging must never break the entry */
  }
}

log('entry imported')

/** Cordis plugin name used by loader diagnostics. */
export const name = 'task-hud'

/**
 * Load the bridge half.
 * @param ctx - Host Cordis context.
 */
export async function apply(ctx) {
  log(`entry apply (pid ${process.pid})`)
  try {
    // A query busts Node's ESM cache when the entry is reloaded in-process
    // after bridge.js changed; bump it with bridge edits.
    const bridge = await import('./bridge.js?v=7')
    bridge.apply(ctx)
    log('entry bridge started')
  } catch (error) {
    log(`entry failed: ${String(error?.stack ?? error).slice(0, 2000)}`)
    throw error
  }
}
