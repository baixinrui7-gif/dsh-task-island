/**
 * dsh-task-hud — browser half (headless provider for the task island).
 *
 * Watches every DeepSeek Harness session and pushes a structured report to the
 * Host bridge:
 *   attention[]   sessions waiting for the user (approval / question / plan)
 *                 plus recent failures (5 minutes)
 *   completed[]   sessions whose turn finished, kept 5 minutes and per-event
 *                 (same session completing again creates a new completionKey)
 *   running[]     ordinary sessions currently executing
 *
 *    ctx.sessions.list             session titles / main view / origin
 *    ctx.uiSession.sessionStatus   per-session { running, pendingInteraction }
 *    binding.eventSource           live tool activity + turn/end error events
 *
 * The bridge filters completed[] against acknowledgements and forwards focus
 * requests back to this half (uiWorkspace.openSession).
 */
window.__ModuleLoader__.load({
	id: 'dsh-task-hud',
	factory: (require) => {
		const PLUGIN_ID = 'dsh-task-hud'
		/** Grace period before a finished turn is announced, so auto-continuing turns stay quiet. */
		const DONE_SETTLE_MS = 1500
		/** How long a completion / failure reminder stays visible. */
		const RETENTION_MS = 300000
		/** Minimum gap between two waiting cues; newer requests merge into the next cue. */
		const ATTENTION_COOLDOWN_MS = 2500
		const BINDING_POLL_MS = 700
		const REPORT_DEBOUNCE_MS = 120
		const HEARTBEAT_MS = 3000
		const FOCUS_POLL_MS = 800
		const PORT_BASE = 47654
		const PORT_TRIES = 20
		const MAX_DETAIL = 78

		/** UI copy for the widget. */
		const COPY = {
			zh: {
				thinking: '正在思考…',
				tooling: (name) => `正在运行 ${name}`,
				toolDone: (name) => `已执行 ${name}`,
				turnStart: '开始处理…',
				executing: '正在执行…',
				turnEnd: '正在收尾…',
				compact: '正在压缩上下文…',
				needAnswer: '待你回答',
				needConfirm: '待你确认',
				approve: (tool) => (tool ? `工具 ${tool} 在请求授权` : '有操作在请求授权'),
				question: '模型在等你回答',
				planReview: '计划',
				untitled: '当前任务',
				subagent: '子任务',
				completedDetail: '已完成，结果已准备好',
				errorDetail: (message) => `失败：${message}`,
			},
			en: {
				thinking: 'Thinking…',
				tooling: (name) => `Running ${name}`,
				toolDone: (name) => `Finished ${name}`,
				turnStart: 'Starting…',
				executing: 'Running…',
				turnEnd: 'Wrapping up…',
				compact: 'Compacting context…',
				needAnswer: 'Waiting for you',
				needConfirm: 'Waiting for your confirmation',
				approve: (tool) => (tool ? `Tool ${tool} asks for approval` : 'An action asks for approval'),
				question: 'The model is waiting for your answer',
				planReview: 'plan',
				untitled: 'Current task',
				subagent: 'Subagent task',
				completedDetail: 'Finished — results ready',
				errorDetail: (message) => `Failed: ${message}`,
			},
		}

		function copy() {
			try {
				return /^zh/i.test(navigator.language || '') ? COPY.zh : COPY.en
			} catch {
				return COPY.zh
			}
		}

		function shorten(text, max = MAX_DETAIL) {
			const value = String(text ?? '').replace(/\s+/g, ' ').trim()
			return value.length > max ? `${value.slice(0, max - 1)}…` : value
		}

		/** One-line argument summary for the current tool call. */
		function detailOf(data) {
			const raw = data?.arguments
			if (typeof raw !== 'string' || raw.trim() === '') return ''
			try {
				const parsed = JSON.parse(raw)
				if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) return shorten(raw)
				const preferred = ['command', 'file_path', 'path', 'query', 'url', 'description', 'objective', 'prompt']
				for (const key of preferred) {
					const value = parsed[key]
					if (typeof value === 'string' && value.trim() !== '') return shorten(value)
				}
				return ''
			} catch {
				return shorten(raw)
			}
		}

		function resultName(event) {
			const data = event?.data ?? {}
			if (typeof data.name === 'string' && data.name !== '') return data.name
			const source = data.message?.source
			return source && typeof source.name === 'string' ? source.name : ''
		}

		/** Reduce the newest visible session event to one activity line. */
		function deriveActivity(win) {
			const entries = win && Array.isArray(win.entries) ? win.entries : []
			for (let index = entries.length - 1; index >= 0; index -= 1) {
				const entry = entries[index]
				if (!entry || entry.type !== 'event') continue
				const event = entry.event
				if (!event || typeof event.type !== 'string') continue
				switch (event.type) {
					case 'tool/call':
						return { kind: 'tool', name: String(event.data?.name ?? ''), detail: detailOf(event.data) }
					case 'tool/result':
						return { kind: 'result', name: resultName(event), detail: '' }
					case 'assistant/live-chunk':
					case 'assistant/message':
						return { kind: 'thinking', name: '', detail: '' }
					case 'turn/start':
						return { kind: 'turn-start', name: '', detail: '' }
					case 'turn/end':
						return { kind: 'turn-end', name: '', detail: '' }
					case 'compaction/start':
						return { kind: 'compact', name: '', detail: '' }
					default:
						continue
				}
			}
			return null
		}

		/** Extract a bounded human error message from a turn/end reason. */
		function reasonMessage(reason) {
			if (typeof reason === 'string') return shorten(reason, 60)
			if (reason && typeof reason === 'object') {
				for (const key of ['message', 'error', 'detail', 'text']) {
					const value = reason[key]
					if (typeof value === 'string' && value.trim() !== '') return shorten(value, 60)
				}
				try {
					return shorten(JSON.stringify(reason), 60)
				} catch {
					return '本轮执行失败'
				}
			}
			return '本轮执行失败'
		}

		// ---------------------------------------------------------------- store

		const EMPTY_REPORT = {
			phase: 'idle',
			title: '',
			detail: '',
			sessionId: '',
			startedAt: 0,
			doneUntil: 0,
			durationMs: -1,
			attentionKey: '',
			doneKey: '',
			doneCue: '',
			doneCueAt: 0,
			attentionCue: '',
			attentionCueAt: 0,
			attention: [],
			completed: [],
			running: [],
			tasks: [],
			taskTotal: 0,
		}

		/**
		 * Observable task state plus the wire report it produces.
		 * @param ctx - Client root context.
		 * @param send - transport sink for one report.
		 */
		function createStore(ctx, send) {
			const statuses = new Map()
			const startedAt = new Map()
			const waitingSince = new Map()
			/** sessionId -> subscription off() for its event window */
			const activitySubs = new Map()
			/** sessionId -> activity object from its event window */
			const activities = new Map()
			/** completionKey -> completion row */
			const completedEntries = new Map()
			/** errorKey -> failure row */
			const errorEntries = new Map()
			/** expiry timers keyed by '<map>:<key>' */
			const expiryTimers = new Map()
			const completionTimers = new Map()
			const announcedAttention = new Set()
			const pendingAttentionKeys = new Set()
			const seenEndKeys = new Set()

			let listState
			let activityPollTimer = null
			let attentionRefreshTimer = null
			let lastAttentionCueAt = 0
			let attentionCue = ''
			let attentionCueAt = 0
			let doneCue = ''
			let doneCueAt = 0
			let lastRunningIds = new Set()
			let initialized = false
			let report = EMPTY_REPORT

			const rowOf = (id, rows) => (rows ? rows[id] : undefined)
			const isSubagent = (id, rows) => rowOf(id, rows)?.origin === 'subagent'
			const isMainView = (id, rows) => (rowOf(id, rows)?.retainedBy?.mainView ?? 0) > 0
			const rankOf = (id, rows) => (isMainView(id, rows) ? 0 : isSubagent(id, rows) ? 2 : 1)

			const titleOf = (id, rows) => {
				const projected = listState?.projectionsBySession?.[id]?.values?.title
				if (typeof projected === 'string' && projected.trim() !== '') return projected.trim()
				const rowTitle = rowOf(id, rows)?.title
				if (typeof rowTitle === 'string' && rowTitle.trim() !== '') return rowTitle.trim()
				return isSubagent(id, rows) ? copy().subagent : copy().untitled
			}

			const projectOf = (id, rows) => {
				const row = rowOf(id, rows) || {}
				for (const key of ['workspaceName', 'projectName', 'project', 'workspaceTitle']) {
					const value = row[key]
					if (typeof value === 'string' && value.trim() !== '') return value.trim()
				}
				const cwd = row.cwd ?? listState?.projectionsBySession?.[id]?.values?.cwd
				if (typeof cwd === 'string' && cwd.trim() !== '') {
					const parts = cwd.split(/[\\/]/).filter(Boolean)
					return parts[parts.length - 1] || ''
				}
				return ''
			}

			const publish = (next) => {
				report = next
				send(next)
			}

			/** Schedule removal of one entry after delayMs and refresh. */
			const scheduleExpiry = (kind, entry) => {
				const token = `${kind}:${entry.key}`
				const old = expiryTimers.get(token)
				if (old !== undefined) window.clearTimeout(old)
				const remaining = kind === 'completed' ? entry.completedAt + RETENTION_MS - Date.now() : entry.at + RETENTION_MS - Date.now()
				const timer = window.setTimeout(() => {
					expiryTimers.delete(token)
					if (kind === 'completed') completedEntries.delete(entry.key)
					else errorEntries.delete(entry.key)
					refresh()
				}, Math.max(50, remaining))
				expiryTimers.set(token, timer)
			}

			const removeEntry = (kind, key) => {
				const token = `${kind}:${key}`
				const timer = expiryTimers.get(token)
				if (timer !== undefined) {
					window.clearTimeout(timer)
					expiryTimers.delete(token)
				}
				if (kind === 'completed') completedEntries.delete(key)
				else errorEntries.delete(key)
			}

			/** Record a failure from a turn/end event (only once per event sequence). */
			const recordError = (sessionId, event) => {
				const reason = event.data?.reason
				if (!reason || reason.kind !== 'error') return
				const seqKey = `${sessionId}:${event.seq ?? event.time ?? ''}`
				if (seenEndKeys.has(seqKey)) return
				seenEndKeys.add(seqKey)
				if (seenEndKeys.size > 2000) seenEndKeys.delete(seenEndKeys.values().next().value)
				const at = typeof event.time === 'number' && event.time > 1e12 ? event.time : Date.now()
				if (Date.now() - at > RETENTION_MS) return
				const key = `${sessionId}:${event.seq ?? event.time ?? at}`
				if (errorEntries.has(key)) return
				const entry = { key, source: 'deepseek', sessionId, message: reasonMessage(reason), at }
				errorEntries.set(key, entry)
				scheduleExpiry('error', entry)
			}

			const scanTurnEnd = (sessionId, win) => {
				const entries = win && Array.isArray(win.entries) ? win.entries : []
				for (const entry of entries) {
					if (!entry || entry.type !== 'event') continue
					const event = entry.event
					if (event && event.type === 'turn/end') recordError(sessionId, event)
				}
			}

			/** Subscribe every active session's event window that is materialized. */
			const syncActivities = (activeIds) => {
				for (const [id, off] of [...activitySubs]) {
					if (activeIds.has(id)) continue
					try {
						off()
					} catch {
						/* already gone */
					}
					activitySubs.delete(id)
					activities.delete(id)
				}
				let waitingForBinding = false
				for (const id of activeIds) {
					if (activitySubs.has(id)) continue
					let binding
					try {
						binding = ctx.sessions.binding(id)
					} catch {
						binding = undefined
					}
					if (!binding || !binding.eventSource) {
						waitingForBinding = true
						continue
					}
					try {
						const source = binding.eventSource
						const update = () => {
							const win = source.getSnapshot()
							scanTurnEnd(id, win)
							activities.set(id, deriveActivity(win))
							refresh()
						}
						const off = source.subscribe(update)
						activitySubs.set(id, off)
						const win = source.getSnapshot()
						scanTurnEnd(id, win)
						activities.set(id, deriveActivity(win))
					} catch {
						/* ignore bindings that are tearing down */
					}
				}
				if (waitingForBinding) {
					if (activityPollTimer !== null) return
					activityPollTimer = window.setTimeout(() => {
						activityPollTimer = null
						refresh()
					}, BINDING_POLL_MS)
				}
			}

			const waitingDetail = (pending) => {
				const text = copy()
				if (!pending) return text.approve('')
				if (pending.kind === 'question') {
					const questions = Array.isArray(pending.questions) ? pending.questions : []
					const first = questions[0]
					const qtext = first && typeof first.question === 'string' ? shorten(first.question, 52) : ''
					const count = questions.length
					if (qtext !== '') return `${text.needAnswer}：${qtext}${count > 1 ? `（${count}）` : ''}`
					return `${text.needAnswer}${count > 1 ? `（${count}）` : ''}`
				}
				if (pending.kind === 'plan-review') return `${text.needConfirm}：${text.planReview}`
				let line = `${text.needConfirm}：${text.approve(pending.toolName ?? '')}`
				const reason = pending.displayReason ?? pending.reason
				if (typeof reason === 'string' && reason.trim() !== '') line += ` · ${shorten(reason, 48)}`
				return line
			}

			const runningDetail = (id) => {
				const text = copy()
				const activity = activities.get(id)
				if (!activity) return text.executing
				switch (activity.kind) {
					case 'tool':
						return `${text.tooling(activity.name || '工具')}${activity.detail ? ` · ${activity.detail}` : ''}`
					case 'result':
						return text.toolDone(activity.name || '工具')
					case 'turn-start':
						return text.turnStart
					case 'turn-end':
						return text.turnEnd
					case 'compact':
						return text.compact
					default:
						return text.thinking
				}
			}

			const refresh = () => {
				const rows = listState?.byId ?? {}
				const ids = new Set(Object.keys(rows))
				for (const id of statuses.keys()) ids.add(id)

				const running = []
				const pending = []
				for (const id of ids) {
					const row = rows[id]
					if (row && row.removed === true) continue
					if (isSubagent(id, rows)) continue
					const status = statuses.get(id)
					if (!status) continue
					if (status.running === true) running.push(id)
					if (status.pendingInteraction) pending.push(id)
				}

				const now = Date.now()
				const runningSet = new Set(running)
				const pendingSet = new Set(pending)

				// A new run supersedes its previous completion / failure reminders.
				if (initialized) {
					for (const id of runningSet) {
						const timer = completionTimers.get(id)
						if (timer !== undefined) {
							window.clearTimeout(timer)
							completionTimers.delete(id)
						}
						for (const [key, entry] of [...completedEntries]) {
							if (entry.sessionId === id) removeEntry('completed', key)
						}
						for (const [key, entry] of [...errorEntries]) {
							if (entry.sessionId === id) removeEntry('error', key)
						}
					}
					for (const id of lastRunningIds) {
						if (runningSet.has(id) || completionTimers.has(id) || isSubagent(id, rows)) continue
						const stopAt = now
						const started = startedAt.get(id) ?? stopAt
						const stopTitle = titleOf(id, rows)
						const stopProject = projectOf(id, rows)
						const timer = window.setTimeout(() => {
							completionTimers.delete(id)
							if (statuses.get(id)?.running === true) return
							let hasError = false
							for (const entry of errorEntries.values()) {
								if (entry.sessionId === id && stopAt - entry.at < 5000) hasError = true
							}
							if (!hasError) {
								const completedAt = Date.now()
								const key = `${id}:${completedAt}`
								const entry = {
									key,
									source: 'deepseek',
									sessionId: id,
									title: stopTitle,
									project: stopProject,
									detail: copy().completedDetail,
									completedAt,
									durationMs: Math.max(0, completedAt - started),
								}
								completedEntries.set(key, entry)
								scheduleExpiry('completed', entry)
								doneCue = key
								doneCueAt = completedAt
							}
							refresh()
						}, DONE_SETTLE_MS)
						completionTimers.set(id, timer)
					}
				}
				lastRunningIds = runningSet

				// Subscribe event windows before building rows so the first report
				// already carries the current tool detail.
				syncActivities(new Set([...running, ...pending]))

				for (const id of running) if (!startedAt.has(id)) startedAt.set(id, now)
				for (const id of [...startedAt.keys()]) {
					if (!runningSet.has(id) && !completionTimers.has(id)) startedAt.delete(id)
				}

				// Attention rows: waiting interactions first, then recent failures.
				const waitingRows = [...pending]
					.sort((left, right) => rankOf(left, rows) - rankOf(right, rows))
					.map((id) => {
						const pendingInteraction = statuses.get(id)?.pendingInteraction
						const key = `${id}:${pendingInteraction?.key ?? pendingInteraction?.kind ?? 'pending'}`
						if (!waitingSince.has(key)) waitingSince.set(key, now)
						return {
							key,
							source: 'deepseek',
							sessionId: id,
							title: titleOf(id, rows),
							project: projectOf(id, rows),
							detail: waitingDetail(pendingInteraction),
							kind: 'waiting',
							attentionKey: key,
							startedAt: startedAt.get(id) ?? waitingSince.get(key),
							waitingSince: waitingSince.get(key),
						}
					})
				const currentAttentionKeys = new Set(waitingRows.map((row) => row.key))
				for (const [key, entry] of [...errorEntries]) {
					if (now - entry.at > RETENTION_MS) {
						removeEntry('error', key)
						continue
					}
					currentAttentionKeys.add(key)
				}
				for (const key of [...waitingSince.keys()]) {
					if (!currentAttentionKeys.has(key)) waitingSince.delete(key)
				}
				const errorRows = [...errorEntries.values()].map((entry) => ({
					key: entry.key,
					source: entry.source,
					sessionId: entry.sessionId,
					title: titleOf(entry.sessionId, rows),
					project: projectOf(entry.sessionId, rows),
					detail: copy().errorDetail(shorten(entry.message, 48)),
					kind: 'error',
					attentionKey: entry.key,
					startedAt: entry.at,
					waitingSince: entry.at,
				}))
				const attentionRows = [...waitingRows, ...errorRows]

				// Cue merging: new waiting keys ring within the cooldown window,
				// merged into one cue; nothing is dropped.
				for (const key of [...announcedAttention]) {
					if (!currentAttentionKeys.has(key)) announcedAttention.delete(key)
				}
				for (const key of currentAttentionKeys) {
					if (!announcedAttention.has(key) && !pendingAttentionKeys.has(key)) pendingAttentionKeys.add(key)
				}
				if (pendingAttentionKeys.size > 0) {
					const wait = ATTENTION_COOLDOWN_MS - (now - lastAttentionCueAt)
					if (wait <= 0) {
						for (const key of pendingAttentionKeys) announcedAttention.add(key)
						attentionCue = `${now}:${[...pendingAttentionKeys].join(',')}`
						attentionCueAt = now
						lastAttentionCueAt = now
						pendingAttentionKeys.clear()
						if (attentionRefreshTimer !== null) {
							window.clearTimeout(attentionRefreshTimer)
							attentionRefreshTimer = null
						}
					} else if (attentionRefreshTimer === null) {
						attentionRefreshTimer = window.setTimeout(() => {
							attentionRefreshTimer = null
							for (const key of pendingAttentionKeys) announcedAttention.add(key)
							attentionCue = `${Date.now()}:${[...pendingAttentionKeys].join(',')}`
							attentionCueAt = Date.now()
							lastAttentionCueAt = attentionCueAt
							pendingAttentionKeys.clear()
							refresh()
						}, wait)
					}
				}

				const completedRows = [...completedEntries.values()]
					.filter((entry) => now - entry.completedAt <= RETENTION_MS)
					.sort((left, right) => right.completedAt - left.completedAt)

				const runningRows = running
					.filter((id) => !pendingSet.has(id))
					.sort((left, right) => rankOf(left, rows) - rankOf(right, rows))
					.map((id) => ({
						source: 'deepseek',
						sessionId: id,
						title: titleOf(id, rows),
						project: projectOf(id, rows),
						detail: runningDetail(id),
						startedAt: startedAt.get(id) ?? now,
					}))
				// Keep the card visible during the short settle window: a stopped
				// session is shown as "wrapping up" until its completion is decided.
				for (const id of completionTimers.keys()) {
					if (runningSet.has(id) || pendingSet.has(id) || isSubagent(id, rows)) continue
					runningRows.push({
						source: 'deepseek',
						sessionId: id,
						title: titleOf(id, rows),
						project: projectOf(id, rows),
						detail: copy().turnEnd,
						startedAt: startedAt.get(id) ?? now,
					})
				}
				runningRows.sort((left, right) => rankOf(left.sessionId, rows) - rankOf(right.sessionId, rows))

				const phase =
					attentionRows.length > 0
						? 'attention'
						: completedRows.length > 0
							? 'completed'
							: runningRows.length > 0
								? 'working'
								: 'idle'
				const focus = attentionRows[0] || runningRows[0] || completedRows[0] || null
				const doneEntry = completedRows[0]
				publish({
					phase,
					title: focus ? focus.title : '',
					detail: focus ? focus.detail : '',
					sessionId: focus ? focus.sessionId : '',
					startedAt: focus && focus.startedAt ? focus.startedAt : 0,
					doneUntil: doneEntry ? doneEntry.completedAt + RETENTION_MS : 0,
					durationMs: doneEntry ? doneEntry.durationMs : -1,
					attentionKey: attentionRows[0] ? attentionRows[0].attentionKey : '',
					doneKey: doneEntry ? doneEntry.key : '',
					doneCue,
					doneCueAt,
					attentionCue,
					attentionCueAt,
					attention: attentionRows,
					completed: completedRows,
					running: runningRows,
					tasks: [...attentionRows, ...runningRows].slice(0, 8).map((row) => ({
						sessionId: row.sessionId,
						title: row.title,
						detail: row.detail,
						phase: row.kind === 'waiting' || row.kind === 'error' ? 'attention' : 'working',
						startedAt: row.startedAt ?? 0,
					})),
					taskTotal: attentionRows.length + runningRows.length,
				})
				initialized = true
			}

			const onList = () => {
				listState = ctx.sessions.list.getSnapshot()
				refresh()
			}

			const onStatus = () => {
				const next = ctx.uiSession.sessionStatus.getSnapshot()
				statuses.clear()
				if (next && typeof next.forEach === 'function') {
					next.forEach((value, key) => {
						if (value) statuses.set(key, value)
					})
				}
				refresh()
			}

			const start = () => {
				onList()
				onStatus()
				const offList = ctx.sessions.list.subscribe(onList)
				const offStatus = ctx.uiSession.sessionStatus.subscribe(onStatus)
				return () => {
					offList()
					offStatus()
					for (const off of activitySubs.values()) {
						try {
							off()
						} catch {
							/* already gone */
						}
					}
					activitySubs.clear()
					activities.clear()
					if (activityPollTimer !== null) window.clearTimeout(activityPollTimer)
					if (attentionRefreshTimer !== null) window.clearTimeout(attentionRefreshTimer)
					for (const timer of completionTimers.values()) window.clearTimeout(timer)
					completionTimers.clear()
					for (const timer of expiryTimers.values()) window.clearTimeout(timer)
					expiryTimers.clear()
				}
			}

			return { start, getReport: () => report }
		}

		// -------------------------------------------------------------- transport

		/** Loopback bridge to the Host plugin. */
		function createBridge(ctx) {
			let base
			let probing = null
			let reportTimer = null
			let heartbeat = null
			let focusTimer = null
			let lastFocusSeq = 0
			let report = EMPTY_REPORT

			const probe = async () => {
				for (let offset = 0; offset < PORT_TRIES; offset += 1) {
					const candidate = `http://127.0.0.1:${PORT_BASE + offset}`
					try {
						const response = await window.fetch(`${candidate}/health`, { cache: 'no-store' })
						if (!response.ok) continue
						const text = await response.text()
						if (text.includes('dsh-task-hud')) {
							base = candidate
							return true
						}
					} catch {
						/* try the next port */
					}
				}
				base = undefined
				return false
			}

			const ensure = async () => {
				if (base !== undefined) return true
				if (probing === null) probing = probe().finally(() => (probing = null))
				return probing
			}

			const flush = async () => {
				if (report === null) return
				if (!(await ensure()) || base === undefined) return
				try {
					await window.fetch(`${base}/state`, {
						method: 'POST',
						headers: { 'content-type': 'text/plain' },
						body: JSON.stringify(report),
						cache: 'no-store',
					})
				} catch {
					base = undefined
				}
			}

			const schedule = () => {
				if (reportTimer !== null) return
				reportTimer = window.setTimeout(() => {
					reportTimer = null
					flush()
				}, REPORT_DEBOUNCE_MS)
			}

			const send = (next) => {
				report = next
				schedule()
			}

			const focus = (id) => {
				if (typeof id !== 'string' || id === '') return
				let navigation
				let reason = ''
				try {
					navigation = ctx.get('uiWorkspace')
				} catch (error) {
					navigation = undefined
					reason = `get:${error?.message ?? error}`
				}
				if (navigation && typeof navigation.openSession === 'function') {
					try {
						navigation.openSession(id)
						reason = 'ok'
					} catch (error) {
						reason = `open:${error?.message ?? error}`
					}
				} else {
					reason = reason || 'no-uiWorkspace'
				}
				reportFocus(reason)
			}

			const reportFocus = (reason) => {
				if (base === undefined) return
				window
					.fetch(`${base}/focus-result`, {
						method: 'POST',
						headers: { 'content-type': 'text/plain' },
						body: JSON.stringify({ ok: reason === 'ok', reason }),
					})
					.catch(() => {})
			}

			const pollFocus = async () => {
				if (!(await ensure()) || base === undefined) return
				try {
					const response = await window.fetch(`${base}/bridge`, { cache: 'no-store' })
					const body = await response.json()
					if (typeof body?.seq === 'number' && body.seq > lastFocusSeq) {
						lastFocusSeq = body.seq
						focus(body.sessionId)
					}
				} catch {
					base = undefined
				}
			}

			const start = () => {
				flush()
				heartbeat = window.setInterval(flush, HEARTBEAT_MS)
				focusTimer = window.setInterval(pollFocus, FOCUS_POLL_MS)
				return () => {
					if (heartbeat !== null) window.clearInterval(heartbeat)
					if (focusTimer !== null) window.clearInterval(focusTimer)
					if (reportTimer !== null) window.clearTimeout(reportTimer)
				}
			}

			return { send, start }
		}

		// ---------------------------------------------------------------- plugin

		/** Required client services (DSH 0.3: uiSession.sessionStatus is an injected sub-service). */
		const inject = ['sessions', 'uiSession', 'uiSession.sessionStatus', 'uiWorkspace']

		/**
		 * Client plugin body: publish task state, serve focus requests.
		 * @param ctx - Client root context.
		 */
		function apply(ctx) {
			const bridge = createBridge(ctx)
			const store = createStore(ctx, (report) => bridge.send(report))
			ctx.effect(() => store.start(), 'task-hud: session status subscriptions')
			ctx.effect(() => bridge.start(), 'task-hud: host bridge')
		}

		return { apply, inject, createStore }
	},
})
