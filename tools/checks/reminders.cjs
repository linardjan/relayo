// Приоритет, напоминания и часовой пояс компании: API, фильтр, правила (события, условия, действия), срабатывание
// напоминания отложенным сообщением Wolverine.
const fs = require('fs')
const env = Object.fromEntries(fs.readFileSync(require('path').join(__dirname, '../..') + '/.env', 'utf8').split('\n')
  .filter((l) => /^[A-Z_]+=/.test(l)).map((l) => { const i = l.indexOf('='); return [l.slice(0, i), l.slice(i + 1).replace(/^"|"$/g, '')] }))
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
  const notes = async (id) => (await call('GET', `/api/tickets/${id}`)).body.chats.flatMap((c) => c.messages).filter((m) => m.visibility === 'Internal').map((m) => m.text)
  const until = async (fn, ms = 20000) => { const end = Date.now() + ms; while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(500) } return null }
  await call('PUT', '/api/me/alias', { alias: 'Anna' })

  // 1. Часовой пояс компании: по умолчанию Кипр, неизвестный отклоняется
  const company = (await call('GET', '/api/settings/company')).body
  check('company time zone defaults to Asia/Nicosia (or saved)', typeof company?.timeZone === 'string', company?.timeZone)
  check('unknown time zone rejected', (await call('PUT', '/api/settings/company', { timeZone: 'Mars/Olympus' })).status === 400)
  check('Windows time zone id rejected', (await call('PUT', '/api/settings/company', { timeZone: 'Russian Standard Time' })).status === 400)
  const saved = await call('PUT', '/api/settings/company', { timeZone: 'Asia/Nicosia' })
  check('time zone saved', saved.status === 200 && saved.body.timeZone === 'Asia/Nicosia')

  // 2. Правила: смена приоритета сотрудником → заметка; срабатывание напоминания → заметка
  const rules = []
  rules.push(await rule('Urgent note', {
    whenAll: [{ type: 'priority_changed' }], whatAll: [{ field: 'priority', operator: 'eq', value: 'Urgent' }],
    actions: [{ type: 'add_note', value: `urgent-${run}` }],
  }))
  rules.push(await rule('Reminder note', {
    whenAll: [{ type: 'reminder_fired' }], whatAll: [{ field: 'has_reminder', operator: 'eq', value: 'false' }],
    actions: [{ type: 'add_note', value: `reminded-${run}` }, { type: 'set_priority', value: 'Extreme' }],
  }))
  // Ответ оператора с кодовым словом → напоминание «в 09:00» по поясу компании
  rules.push(await rule('Remind at nine', {
    whenAll: [{ type: 'operator_replied' }], whatAll: [{ field: 'message_text', operator: 'contains', value: `nine-${run}` }],
    actions: [{ type: 'set_reminder', value: 'at:9:00' }],
  }))
  check('rules with new events, conditions and actions saved', rules.every((r) => r.status === 200), rules.map((r) => r.status).join(','))
  const bad = await rule('Bad reminder', { whenAll: [{ type: 'client_message' }], actions: [{ type: 'set_reminder', value: 'after:0' }] })
  check('invalid reminder value rejected', bad.status === 400, bad.body?.title)
  const savedNine = rules[2].body?.definition?.actions?.[0]?.value
  check('reminder value normalized', savedNine === 'at:09:00', savedNine)

  // 3. Тикет: клиент пишет, оператор отвечает (ждём клиента)
  const token = (await (await fetch(`${PUB}/api/widget/${W}/session`, { method: 'POST', headers: H })).json()).visitorToken
  const text = `Reminder check ${run}`
  await fetch(`${PUB}/api/widget/${W}/messages`, { method: 'POST', headers: { ...H, 'x-relayo-visitor': token }, body: JSON.stringify({ text, clientMessageId: 'r' + run }) })
  const ticket = await until(async () => (await call('GET', '/api/tickets')).body.find((t) => t.lastMessagePreview === text))
  check('ticket created with Medium priority', ticket?.priority === 'Medium', ticket?.priority)
  const details = (await call('GET', `/api/tickets/${ticket.id}`)).body
  const chatId = details.chats[0].id
  await call('POST', `/api/tickets/${ticket.id}/messages`, { chatId, text: `Please wait nine-${run}` })

  // 4. Напоминание «в 09:00» от правила: 09:00 по Кипру (UTC+2 зимой, UTC+3 летом)
  const nine = await until(async () => (await call('GET', `/api/tickets/${ticket.id}`)).body.ticket.reminderAt)
  const nineUtc = nine && new Date(nine)
  check('rule set reminder at 09:00 company time', !!nineUtc && [6, 7].includes(nineUtc.getUTCHours()) && nineUtc.getUTCMinutes() === 0 && nineUtc > new Date(), nine)

  // 5. Приоритет вручную → событие, условие, фильтр
  const p = await call('PUT', `/api/tickets/${ticket.id}/priority`, { priority: 'Urgent' })
  check('priority set', p.status === 200 && p.body.priority === 'Urgent')
  // Неверное значение перечисления в JSON отклоняет привязка ASP.NET (как у статуса): не 200, приоритет не меняется.
  check('bad priority rejected', (await call('PUT', `/api/tickets/${ticket.id}/priority`, { priority: 'Huge' })).status !== 200)
  check('priority_changed rule ran', !!(await until(async () => (await notes(ticket.id)).includes(`urgent-${run}`))))
  const found = (await call('GET', `/api/tickets/search?priority=Urgent&priority=Extreme&search=${ticket.number}`)).body
  const notFound = (await call('GET', `/api/tickets/search?priority=Low&search=${ticket.number}`)).body
  check('filter by priority', found.items.some((t) => t.id === ticket.id) && !notFound.items.some((t) => t.id === ticket.id))

  // 6. Напоминание вручную через 3 секунды: срабатывает, тикет возвращается в работу, правило reminder_fired
  check('reminder in the past rejected', (await call('PUT', `/api/tickets/${ticket.id}/reminder`, { at: new Date(Date.now() - 60000).toISOString() })).status === 400)
  const before = (await call('GET', `/api/tickets/${ticket.id}`)).body.ticket
  check('ticket waits for the client', before.status === 'WaitingClient', before.status)
  const at = new Date(Date.now() + 3000).toISOString()
  const set = await call('PUT', `/api/tickets/${ticket.id}/reminder`, { at })
  check('manual reminder replaces the rule one', set.status === 200 && Math.abs(new Date(set.body.reminderAt) - new Date(at)) < 1000)
  const fired = await until(async () => {
    const t = (await call('GET', `/api/tickets/${ticket.id}`)).body.ticket
    return t.reminderAt === null && t.status !== 'WaitingClient' ? t : null
  }, 30000)
  check('reminder fired: back to work, reminder removed', !!fired, fired?.status)
  check('reminder_fired rule ran (note + priority)', !!(await until(async () => {
    const t = (await call('GET', `/api/tickets/${ticket.id}`)).body.ticket
    return (await notes(ticket.id)).includes(`reminded-${run}`) && t.priority === 'Extreme'
  })))
  const log = (await call('GET', '/api/automation/rules/log?days=1')).body.filter((e) => e.ticketNumber === ticket.number)
  check('rule log has reminder_fired', log.some((e) => e.trigger === 'reminder_fired'), log.map((e) => e.trigger).join(','))

  // 7. Снятое напоминание не срабатывает; закрытому тикету напоминание не ставится
  await call('PUT', `/api/tickets/${ticket.id}/reminder`, { at: new Date(Date.now() + 2000).toISOString() })
  const cleared = await call('PUT', `/api/tickets/${ticket.id}/reminder`, { at: null })
  check('reminder cleared', cleared.status === 200 && cleared.body.reminderAt === null)
  await sleep(8000)
  check('cleared reminder did not fire', (await notes(ticket.id)).filter((n) => n === `reminded-${run}`).length === 1)
  await call('POST', `/api/tickets/${ticket.id}/close`)
  check('closed ticket: reminder rejected', (await call('PUT', `/api/tickets/${ticket.id}/reminder`, { at: new Date(Date.now() + 600000).toISOString() })).status === 409)

  // Уборка: правила этого прогона
  for (const r of rules) if (r.body?.id) await call('DELETE', `/api/automation/rules/${r.body.id}`)
  console.log(failed ? `${failed} FAILED` : 'ALL PASSED')
  process.exit(failed ? 1 : 0)
})().catch((e) => { console.error(e); process.exit(1) })
