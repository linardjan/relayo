// SLA и время работы офиса: график, политики (цели, проверка ввода, удаление), политика у тикета от правила, сроки
// первого и следующего ответа и решения, пауза в «ждём клиента» и «в работе», результаты (уложились или нет),
// фильтр «SLA нарушено», правила «до срока N минут» и «нарушен N минут», статус Opened. Около 2,5 минуты.
// Политику по умолчанию не трогает: тикету политику ставит правило по кодовому слову.
const { sql, close, env } = require('./db.cjs')
const ADMIN = 'http://localhost:5100'
const PUB = 'http://localhost:5200'
const W = env.TEST_WIDGET_TOKEN_MODE_ID
const H = { origin: 'http://localhost:5300', 'content-type': 'application/json' }
const run = Date.now() % 100000
let failed = 0
const check = (name, ok, extra = '') => { console.log(`${ok ? 'PASS' : 'FAIL'} ${name}${extra ? ' — ' + extra : ''}`); if (!ok) failed++ }
const sleep = (ms) => new Promise((r) => setTimeout(r, ms))

;(async () => {
  const login = await (await fetch(`${ADMIN}/api/auth/login`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ login: 'admin', password: env.BOOTSTRAP_ADMIN_PASSWORD }) })).json()
  const auth = { authorization: `Bearer ${login.accessToken}`, 'content-type': 'application/json' }
  const call = async (method, path, body) => {
    const r = await fetch(`${ADMIN}${path}`, { method, headers: auth, body: body ? JSON.stringify(body) : undefined })
    return { status: r.status, body: await r.json().catch(() => null) }
  }
  const rule = async (name, def) => (await call('POST', '/api/automation/rules', {
    name: `${name} ${run}`, description: null, isEnabled: true, isManual: false, useWordForms: false, ignoreHtml: true, stopProcessing: false,
    definition: { whenAll: [], whenAny: [], whatAll: [], whatAny: [], actions: [], ...def },
  }))
  const until = async (fn, ms = 20000) => { const end = Date.now() + ms; while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(500) } return null }
  const ticketOf = async (id) => (await call('GET', `/api/tickets/${id}`)).body.ticket
  const notes = async (id) => (await call('GET', `/api/tickets/${id}`)).body.chats.flatMap((c) => c.messages).filter((m) => m.visibility === 'Internal').map((m) => m.text)
  const timer = (t, metric) => t.sla?.timers?.find((x) => x.metric === metric)
  const results = async (id) => (await sql(`SELECT metric, success, elapsed_seconds, target_seconds FROM ticket_sla_results WHERE ticket_id = '${id}' ORDER BY completed_at`))
    .split('\n').filter(Boolean).map((l) => { const [metric, success, elapsed, target] = l.split('|'); return { metric, success: success === 't' || success === '1', elapsed: +elapsed, target: +target } })
  const metricName = (m) => ({ 0: 'FirstReply', 1: 'NextReply', 2: 'Resolution' })[m] ?? m
  await call('PUT', '/api/me/alias', { alias: 'Anna' })

  // 1. Время работы офиса: 7 дней, неверный день отклоняется, сохранённый график возвращается как был
  const company = (await call('GET', '/api/settings/company')).body
  check('office hours: 7 days', company?.workingHours?.length === 7, JSON.stringify(company?.workingHours?.[0]))
  const badDays = company.workingHours.map((d, i) => (i === 0 ? { ...d, enabled: true, start: '18:00', end: '09:00' } : d))
  check('office hours: end before start rejected', (await call('PUT', '/api/settings/company', { timeZone: company.timeZone, workingHours: badDays })).status === 400)
  const shortDays = company.workingHours.map((d, i) => (i === 0 ? { ...d, enabled: true, start: '09:00', end: '18:00', hasBreak: true, breakStart: '13:00', breakEnd: '14:00' } : d))
  const savedDays = await call('PUT', '/api/settings/company', { timeZone: company.timeZone, workingHours: shortDays })
  check('office hours saved with a break', savedDays.status === 200 && savedDays.body.workingHours[0].breakStart === '13:00', JSON.stringify(savedDays.body?.workingHours?.[0]))
  const restored = await call('PUT', '/api/settings/company', { timeZone: company.timeZone, workingHours: company.workingHours })
  check('office hours restored', restored.status === 200 && JSON.stringify(restored.body.workingHours) === JSON.stringify(company.workingHours))

  // 2. Политики: проверка целей, создание, выбор в правилах
  const targets = [
    { metric: 'FirstReply', priority: 'Medium', seconds: 15 },
    { metric: 'NextReply', priority: 'Medium', seconds: 90 },
    { metric: 'Resolution', priority: 'Medium', seconds: 3600 },
    { metric: 'FirstReply', priority: 'Urgent', seconds: 60 },
  ]
  const input = { name: `SLA check ${run}`, isEnabled: true, isDefault: false, useWorkingHours: false, countNotes: false, byAssignee: false, targets }
  check('duplicate target rejected', (await call('POST', '/api/settings/sla', { ...input, targets: [...targets, targets[0]] })).status === 400)
  check('target over a year rejected', (await call('POST', '/api/settings/sla', { ...input, targets: [{ metric: 'FirstReply', priority: 'Low', seconds: 400 * 86400 }] })).status === 400)
  check('empty name rejected', (await call('POST', '/api/settings/sla', { ...input, name: ' ' })).status === 400)
  const created = await call('POST', '/api/settings/sla', input)
  const policy = created.body
  check('policy created', created.status === 200 && policy.targets.length === 4 && !policy.isDefault, JSON.stringify(created.body))
  const extra = (await call('POST', '/api/settings/sla', { ...input, name: `SLA check extra ${run}`, targets: [] })).body
  const list = (await call('GET', '/api/settings/sla')).body
  check('policies listed', list.some((p) => p.id === policy.id) && list.some((p) => p.id === extra.id))
  const order = list.filter((p) => !p.isDefault).map((p) => p.id)
  const reordered = (await call('PUT', '/api/settings/sla/order', [extra.id, ...order.filter((id) => id !== extra.id)])).body
  const pos = (id) => reordered.filter((p) => !p.isDefault).findIndex((p) => p.id === id)
  check('policies reordered', pos(extra.id) === 0 && pos(policy.id) > 0)
  check('policy offered for rules', (await call('GET', '/api/tickets/sla-policies')).body.some((p) => p.id === policy.id))

  // 3. Правила: кодовое слово → политика; «до срока 1 минута», «нарушен 1 минуту» → заметки
  const rules = []
  rules.push(await rule('SLA set', {
    whenAll: [{ type: 'client_message' }], whatAll: [{ field: 'message_text', operator: 'contains', value: `sla-${run}` }],
    actions: [{ type: 'set_sla_policy', value: policy.id }],
  }))
  rules.push(await rule('SLA soon', {
    whenAll: [{ type: 'sla_due_soon', minutes: 1 }], whatAll: [{ field: 'sla_policy', operator: 'eq', value: policy.id }],
    actions: [{ type: 'add_note', value: `soon-${run}` }],
  }))
  rules.push(await rule('SLA breached', {
    whenAll: [{ type: 'sla_breached', minutes: 1 }], whatAll: [{ field: 'sla_policy', operator: 'eq', value: policy.id }],
    actions: [{ type: 'add_note', value: `breached-${run}` }],
  }))
  check('SLA rules saved', rules.every((r) => r.status === 200), rules.map((r) => `${r.status} ${r.body?.title ?? ''}`).join(','))
  const badPolicyRule = await rule('SLA bad', { whenAll: [{ type: 'client_message' }], actions: [{ type: 'set_sla_policy', value: '00000000-0000-0000-0000-000000000001' }] })
  check('unknown policy in rule rejected', badPolicyRule.status === 400, String(badPolicyRule.status))
  if (badPolicyRule.body?.id) rules.push(badPolicyRule)
  const delUsed = await call('DELETE', `/api/settings/sla/${policy.id}`)
  check('policy used by a rule cannot be deleted', delUsed.status === 409, `${delUsed.status} ${delUsed.body?.title ?? ''}`)

  // 4. Клиент пишет с кодовым словом → правило ставит политику, сроки первого ответа и решения
  const token = (await (await fetch(`${PUB}/api/widget/${W}/session`, { method: 'POST', headers: H })).json()).visitorToken
  const say = (text, n) => fetch(`${PUB}/api/widget/${W}/messages`, { method: 'POST', headers: { ...H, 'x-relayo-visitor': token }, body: JSON.stringify({ text, clientMessageId: `s${run}-${n}` }) })
  const text = `SLA check sla-${run}`
  const sentAt = Date.now()
  await say(text, 1)
  const found = await until(async () => (await call('GET', '/api/tickets')).body.find((t) => t.lastMessagePreview === text))
  const id = found.id
  const withSla = await until(async () => { const t = await ticketOf(id); return timer(t, 'FirstReply') && t })
  check('rule set the policy', withSla?.sla?.policyId === policy.id && withSla?.sla?.policyName === policy.name, JSON.stringify(withSla?.sla))
  const first = withSla && timer(withSla, 'FirstReply')
  const firstDue = first && new Date(first.dueAt) - sentAt
  check('first reply due in 15 s', first && first.targetSeconds === 15 && firstDue > 10000 && firstDue < 25000, `${firstDue} ms`)
  const resolution = withSla && timer(withSla, 'Resolution')
  check('resolution due in 1 h', resolution?.targetSeconds === 3600 && !resolution.pausedAt, JSON.stringify(resolution))
  check('no next reply yet', withSla && !timer(withSla, 'NextReply'))
  check('summary in the list has SLA', (await call('GET', `/api/tickets/search?search=${found.number}`)).body.items.find((t) => t.id === id)?.sla?.timers?.length === 2)

  // 5. Срок первого ответа прошёл → фильтр «SLA нарушено»; через минуту — правило «нарушен 1 минуту»
  const breached = await until(async () => (await call('GET', `/api/tickets/search?sla=breached&search=${found.number}`)).body.items.some((t) => t.id === id), 30000)
  check('breached filter finds the ticket', !!breached)
  const fresh = (await call('GET', `/api/tickets/search?sla=breached`)).body.items.every((t) => t.sla?.timers?.some((x) => !x.pausedAt && new Date(x.dueAt) < Date.now()))
  check('breached filter: only overdue tickets', fresh)
  check('sla_breached rule ran a minute after the deadline', !!(await until(async () => (await notes(id)).includes(`breached-${run}`), 90000)))
  check('sla_breached rule ran once', (await notes(id)).filter((n) => n === `breached-${run}`).length === 1)

  // 6. Ответ сотрудника: первый ответ записан с нарушением, тикет ждёт клиента — срок решения на паузе
  const chatId = (await call('GET', `/api/tickets/${id}`)).body.chats[0].id
  await call('POST', `/api/tickets/${id}/messages`, { chatId, text: 'Sorry for the wait' })
  const waiting = await until(async () => { const t = await ticketOf(id); return t.status === 'WaitingClient' && !timer(t, 'FirstReply') && timer(t, 'Resolution')?.pausedAt && t })
  check('reply: first reply timer closed, resolution paused', !!waiting, JSON.stringify((await ticketOf(id)).sla))
  const r1 = (await results(id)).map((r) => ({ ...r, metric: metricName(r.metric) }))
  check('first reply result: breached', r1.length === 1 && r1[0].metric === 'FirstReply' && !r1[0].success && r1[0].elapsed > 15, JSON.stringify(r1))

  // 7. Клиент снова пишет: срок следующего ответа 90 с, решение снова идёт (срок сдвинут на паузу); через ~30 с — «до срока 1 минута»
  const pausedDue = new Date(timer(waiting, 'Resolution').dueAt)
  await sleep(3000)
  await say(`Still there? ${run}`, 2)
  const next = await until(async () => { const t = await ticketOf(id); return timer(t, 'NextReply') && t })
  check('next reply timer started (90 s)', timer(next, 'NextReply')?.targetSeconds === 90, JSON.stringify(next?.sla))
  const resumed = next && timer(next, 'Resolution')
  check('resolution resumed and shifted by the pause', resumed && !resumed.pausedAt && new Date(resumed.dueAt) - pausedDue >= 2500, `${resumed && new Date(resumed.dueAt) - pausedDue} ms`)
  check('status back from WaitingClient', next && next.status !== 'WaitingClient', next?.status)
  // Первый ответ (цель 15 с) сразу был «меньше минуты до срока» — правило сработало при его заведении; по следующему
  // ответу (90 с) — за минуту до срока, то есть через ~30 с.
  const soonCount = async () => (await notes(id)).filter((n) => n === `soon-${run}`).length
  check('sla_due_soon ran at once when less than N minutes were left', (await soonCount()) === 1, String(await soonCount()))
  const nextStart = Date.now()
  const soonAgain = await until(async () => (await soonCount()) === 2, 45000)
  const soonAfter = Date.now() - nextStart
  check('sla_due_soon ran a minute before the next reply deadline', !!soonAgain && soonAfter > 20000, `${soonAfter} ms`)

  // 8. «В работе» вручную — пауза; назначение — статус Opened (а не InProgress)
  const st = await call('PUT', `/api/tickets/${id}/status`, { status: 'InProgress' })
  check('manual InProgress', st.status === 200 && st.body.status === 'InProgress', `${st.status} ${st.body?.status}`)
  const inProgress = await until(async () => { const t = await ticketOf(id); return timer(t, 'NextReply')?.pausedAt && t })
  check('InProgress pauses SLA', !!inProgress)
  await say(`One more ${run}`, 3)
  await sleep(2000)
  check('client message keeps manual InProgress', (await ticketOf(id)).status === 'InProgress', (await ticketOf(id)).status)
  await call('PUT', `/api/tickets/${id}/status`, { status: 'New' })
  const assigned = await call('POST', `/api/tickets/${id}/assign`)
  check('assignment sets Opened', assigned.status === 200 && assigned.body.status === 'Opened', `${assigned.status} ${assigned.body?.status}`)
  const running = await until(async () => { const t = await ticketOf(id); return timer(t, 'NextReply') && !timer(t, 'NextReply').pausedAt && t })
  check('Opened resumes SLA', !!running)
  const opened = (await call('GET', `/api/tickets/search?status=Opened&search=${found.number}`)).body
  check('filter by Opened', opened.items?.some((t) => t.id === id), JSON.stringify(opened).slice(0, 200))

  // 9. Ответ вовремя → следующий ответ уложился; заметка ответом не считается (countNotes выключен)
  await call('POST', `/api/tickets/${id}/notes`, { chatId, text: 'Internal note' })
  await sleep(1500)
  check('note does not close the reply timer', !!timer(await ticketOf(id), 'NextReply'))
  await call('POST', `/api/tickets/${id}/messages`, { chatId, text: 'Here is the answer' })
  const answered = await until(async () => !timer(await ticketOf(id), 'NextReply'))
  const r2 = (await results(id)).map((r) => ({ ...r, metric: metricName(r.metric) }))
  check('next reply result: in time', !!answered && r2.length === 2 && r2[1].metric === 'NextReply' && r2[1].success, JSON.stringify(r2))

  // 10. Приоритет без цели решения → срок решения снимается; обратно — заводится; правка цели пересчитывает срок
  await call('PUT', `/api/tickets/${id}/priority`, { priority: 'Urgent' })
  check('Urgent: no resolution target → timer removed', !!(await until(async () => !timer(await ticketOf(id), 'Resolution'))))
  await call('PUT', `/api/tickets/${id}/priority`, { priority: 'Medium' })
  const back = await until(async () => timer(await ticketOf(id), 'Resolution'))
  check('Medium again: resolution timer back', back?.targetSeconds === 3600)
  const upd = await call('PUT', `/api/settings/sla/${policy.id}`, { ...input, targets: targets.map((t) => (t.metric === 'Resolution' ? { ...t, seconds: 7200 } : t)) })
  check('policy updated', upd.status === 200)
  const recounted = timer(await ticketOf(id), 'Resolution')
  check('target change recounts open tickets', recounted?.targetSeconds === 7200 && new Date(recounted.dueAt) - new Date(back.dueAt) >= 3599000, JSON.stringify(recounted))

  // 11. Закрытие: сроков нет, решение записано
  await call('POST', `/api/tickets/${id}/close`)
  const closed = await until(async () => { const t = await ticketOf(id); return t.status === 'Closed' && (t.sla?.timers?.length ?? 0) === 0 && t })
  check('closed: no timers', !!closed)
  const r3 = (await results(id)).map((r) => ({ ...r, metric: metricName(r.metric) }))
  check('resolution result: in time', r3.some((r) => r.metric === 'Resolution' && r.success), JSON.stringify(r3))

  // 12. Удаление: по умолчанию нельзя, использованную правилами — после удаления правил; удалённая не в списке
  const def = list.find((p) => p.isDefault)
  if (def) check('default policy cannot be deleted', (await call('DELETE', `/api/settings/sla/${def.id}`)).status === 400)
  for (const r of rules) if (r.body?.id) await call('DELETE', `/api/automation/rules/${r.body.id}`)
  const del = await call('DELETE', `/api/settings/sla/${policy.id}`)
  await call('DELETE', `/api/settings/sla/${extra.id}`)
  const after = (await call('GET', '/api/settings/sla')).body
  check('policy deleted and hidden', del.status === 204 && !after.some((p) => p.id === policy.id || p.id === extra.id), String(del.status))

  await close()
  console.log(failed ? `${failed} FAILED` : 'ALL PASSED')
  process.exit(failed ? 1 : 0)
})().catch(async (e) => { console.error(e); await close(); process.exit(1) })
