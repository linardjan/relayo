// Условия правил «в сети»: «кто-то из групп и сотрудников в сети / никого» и «исполнитель в сети / нет».
// Временный оператор переключается между Online и Offline; правила по кодовому слову оставляют заметки.
const { env } = require('./db.cjs')
const ADMIN = 'http://localhost:5100'
const PUB = 'http://localhost:5200'
const W = env.TEST_WIDGET_TOKEN_MODE_ID
const H = { origin: 'http://localhost:5300', 'content-type': 'application/json' }
const run = Date.now() % 100000
let failed = 0
const check = (name, ok, extra = '') => { console.log(`${ok ? 'PASS' : 'FAIL'} ${name}${extra ? ' — ' + extra : ''}`); if (!ok) failed++ }
const sleep = (ms) => new Promise((r) => setTimeout(r, ms))
const until = async (fn, ms = 15000) => { const end = Date.now() + ms; while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(300) } return null }

;(async () => {
  const login = await (await fetch(`${ADMIN}/api/auth/login`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ login: 'admin', password: env.BOOTSTRAP_ADMIN_PASSWORD }) })).json()
  const call = async (method, p, body) => {
    const r = await fetch(`${ADMIN}${p}`, { method, headers: { authorization: `Bearer ${login.accessToken}`, 'content-type': 'application/json' }, body: body ? JSON.stringify(body) : undefined })
    return { status: r.status, body: r.status === 204 ? null : await r.json().catch(() => null) }
  }
  const rules = []
  let operatorId
  try {
    await call('PUT', '/api/me/alias', { alias: 'Anna' })
    operatorId = (await call('POST', '/api/settings/users', { login: `online-op-${run}`, fullName: `Online ${run}`, role: 'Operator', alias: 'Op', password: 'Operator_Passw0rd_1' })).body?.id
    const status = (s) => call('PUT', `/api/settings/users/${operatorId}/status`, { status: s })
    const rule = async (name, whatAll, note) => {
      const r = await call('POST', '/api/automation/rules', {
        name: `${name} ${run}`, description: null, isEnabled: true, isManual: false, useWordForms: false, ignoreHtml: true, stopProcessing: false,
        definition: { whenAll: [{ type: 'client_message' }], whenAny: [], whatAll: [{ field: 'message_text', operator: 'contains', value: `online-${run}` }, ...whatAll], whatAny: [], actions: [{ type: 'add_note', value: note }] },
      })
      if (r.body?.id) rules.push(r.body.id)
      return r
    }
    const saved = [
      await rule('Someone online', [{ field: 'agents_online', operator: 'eq', value: `user:${operatorId}` }], `someone-${run}`),
      await rule('Nobody online', [{ field: 'agents_online', operator: 'neq', value: `user:${operatorId}` }], `nobody-${run}`),
      await rule('Assignee offline', [{ field: 'assignee_online', operator: 'eq', value: 'false' }], `assignee-off-${run}`),
    ]
    check('rules with online conditions saved', saved.every((r) => r.status === 200), saved.map((r) => `${r.status} ${r.body?.title ?? ''}`).join(','))
    const bad = await rule('Bad', [{ field: 'agents_online', operator: 'eq', value: 'user:not-a-guid' }], 'x')
    check('bad agent list rejected', bad.status === 400, String(bad.status))

    const notesOf = async (text) => {
      const token = (await (await fetch(`${PUB}/api/widget/${W}/session`, { method: 'POST', headers: H })).json()).visitorToken
      await fetch(`${PUB}/api/widget/${W}/messages`, { method: 'POST', headers: { ...H, 'x-relayo-visitor': token }, body: JSON.stringify({ text, clientMessageId: 'o' + Math.random() }) })
      const ticket = await until(async () => (await call('GET', '/api/tickets')).body.find((t) => t.lastMessagePreview === text))
      await sleep(2000)
      return (await call('GET', `/api/tickets/${ticket.id}`)).body.chats.flatMap((c) => c.messages).filter((m) => m.visibility === 'Internal').map((m) => m.text)
    }

    await status('Online')
    const online = await notesOf(`First online-${run}`)
    check('operator online: “someone is online” fired, “nobody” did not', online.includes(`someone-${run}`) && !online.includes(`nobody-${run}`), online.join(' | '))
    check('unassigned ticket: “assignee is offline”', online.includes(`assignee-off-${run}`))

    await status('Break')
    const away = await notesOf(`Second online-${run}`)
    check('operator on a break: “nobody is online” fired', away.includes(`nobody-${run}`) && !away.includes(`someone-${run}`), away.join(' | '))
  } finally {
    for (const id of rules) await call('DELETE', `/api/automation/rules/${id}`)
    if (operatorId) check('temporary operator deleted', (await call('DELETE', `/api/settings/users/${operatorId}`)).status === 204)
  }
  console.log(failed ? `${failed} FAILED` : 'ALL PASSED')
  process.exit(failed ? 1 : 0)
})().catch((e) => { console.error(e); process.exit(1) })
