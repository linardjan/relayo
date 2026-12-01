// Цепочки правил: изменения от действий правила — события для остальных правил; правило срабатывает не больше раза
// за запуск (защита от зацикливания); «Don't run on changes made by other rules» исключает правило из цепочки.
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
  const code = `chain-${run}`
  // Все правила прогона — только для тикетов с кодовым словом в сообщении (в цепочке — сообщение исходного события).
  const mine = { field: 'message_text', operator: 'contains', value: code }
  const rules = []
  const rule = async (name, def, extra = {}) => {
    const r = await call('POST', '/api/automation/rules', {
      name: `${name} ${run}`, description: null, isEnabled: true, isManual: false, useWordForms: false, ignoreHtml: true,
      stopProcessing: false, ignoreRuleChanges: false, ...extra,
      definition: { whenAll: [], whenAny: [], whatAll: [mine], whatAny: [], actions: [], ...def },
    })
    rules.push(r)
    return r
  }
  await rule('A', { whenAll: [{ type: 'client_message' }], actions: [{ type: 'set_priority', value: 'Urgent' }] })
  await rule('B', {
    whenAll: [{ type: 'priority_changed' }], whatAll: [mine, { field: 'priority', operator: 'eq', value: 'Urgent' }],
    actions: [{ type: 'add_note', value: `B-${run}` }, { type: 'set_status', value: 'WaitingClient' }],
  })
  await rule('C', { whenAll: [{ type: 'status_changed' }], actions: [{ type: 'add_note', value: `C-${run}` }] })
  const d = await rule('D', { whenAll: [{ type: 'priority_changed' }], actions: [{ type: 'add_note', value: `D-${run}` }] }, { ignoreRuleChanges: true })
  // E и F меняют приоритет туда-обратно: без защиты зациклились бы.
  await rule('E', { whenAll: [{ type: 'priority_changed' }], actions: [{ type: 'set_priority', value: 'Extreme' }] })
  await rule('F', { whenAll: [{ type: 'priority_changed' }], actions: [{ type: 'set_priority', value: 'Urgent' }] })
  check('rules saved', rules.every((r) => r.status === 200), rules.map((r) => r.status).join(','))
  check('flag is saved', d.body?.ignoreRuleChanges === true)

  const token = (await (await fetch(`${PUB}/api/widget/${W}/session`, { method: 'POST', headers: H })).json()).visitorToken
  const text = `Help me ${code}`
  await fetch(`${PUB}/api/widget/${W}/messages`, { method: 'POST', headers: { ...H, 'x-relayo-visitor': token }, body: JSON.stringify({ text, clientMessageId: 'c' + run }) })
  let ticket
  for (let i = 0; i < 40 && !ticket; i++) {
    await sleep(500)
    const t = (await call('GET', '/api/tickets')).body.find((x) => x.lastMessagePreview === text)
    if (t && t.status === 'WaitingClient') ticket = t
  }
  check('chain ran: B set the status after A set the priority', !!ticket, ticket?.status)
  await sleep(1000)
  const details = (await call('GET', `/api/tickets/${ticket.id}`)).body
  const notes = details.chats.flatMap((c) => c.messages).filter((m) => m.visibility === 'Internal').map((m) => m.text)
  check('B ran once on the priority set by A', notes.filter((n) => n === `B-${run}`).length === 1, notes.join(','))
  check('C ran on the status set by B (second link)', notes.filter((n) => n === `C-${run}`).length === 1)
  check('D with “don\'t run on changes made by other rules” did not run', !notes.includes(`D-${run}`))
  check('E and F ran once each: no loop, F was last', details.ticket.priority === 'Urgent', details.ticket.priority)
  const log = (await call('GET', '/api/automation/rules/log?days=1')).body.filter((e) => e.ticketNumber === ticket.number)
  const count = (n) => log.filter((e) => e.ruleName === `${n} ${run}`).length
  check('each rule logged once', ['A', 'B', 'C', 'E', 'F'].every((n) => count(n) === 1) && count('D') === 0, log.map((e) => `${e.ruleName}:${e.trigger}`).join(' | '))
  check('log shows which rule caused the event', log.some((e) => e.ruleName === `B ${run}` && e.trigger === `priority_changed (by rule “A ${run}”)`))

  // Сотрудник меняет приоритет — D (без галочки для людей) срабатывает
  await call('PUT', `/api/tickets/${ticket.id}/priority`, { priority: 'Low' })
  let dRan = false
  for (let i = 0; i < 20 && !dRan; i++) {
    await sleep(500)
    dRan = (await call('GET', `/api/tickets/${ticket.id}`)).body.chats.flatMap((c) => c.messages).some((m) => m.text === `D-${run}`)
  }
  check('D runs when an agent changes the priority', dRan)

  await call('POST', `/api/tickets/${ticket.id}/close`)
  for (const r of rules) if (r.body?.id) await call('DELETE', `/api/automation/rules/${r.body.id}`)
  console.log(failed ? `${failed} FAILED` : 'ALL PASSED')
  process.exit(failed ? 1 : 0)
})().catch((e) => { console.error(e); process.exit(1) })
