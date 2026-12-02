// Уведомления сотрудникам (колокольчик): правило «уведомить исполнителя» → уведомление только исполнителю
// (список и событие OperatorHub), переменные, «прочитано», без исполнителя — пропуск, проверка ввода.
const { createRequire } = require('module')
const path = require('path')
const signalR = createRequire(path.join(__dirname, '../..') + '/web/widget/')('@microsoft/signalr')
const { sql, close, env } = require('./db.cjs')
const ADMIN = 'http://localhost:5100'
const PUB = 'http://localhost:5200'
const W = env.TEST_WIDGET_TOKEN_MODE_ID
const H = { origin: 'http://localhost:5300', 'content-type': 'application/json' }
const run = Date.now() % 100000
let failed = 0
const check = (name, ok, extra = '') => { console.log(`${ok ? 'PASS' : 'FAIL'} ${name}${extra ? ' — ' + extra : ''}`); if (!ok) failed++ }
const sleep = (ms) => new Promise((r) => setTimeout(r, ms))
const until = async (fn, ms = 15000) => { const end = Date.now() + ms; while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(300) } return null }

const login = async (loginName, password) => (await (await fetch(`${ADMIN}/api/auth/login`, { method: 'POST', headers: { 'content-type': 'application/json' },
  body: JSON.stringify({ login: loginName, password }) })).json())
const client = (token) => async (method, p, body) => {
  const r = await fetch(`${ADMIN}${p}`, { method, headers: { authorization: `Bearer ${token}`, 'content-type': 'application/json' }, body: body ? JSON.stringify(body) : undefined })
  return { status: r.status, body: r.status === 204 ? null : await r.json().catch(() => null) }
}
const hub = (token) => new signalR.HubConnectionBuilder()
  .withUrl(`${ADMIN}/hubs/operators`, { transport: signalR.HttpTransportType.WebSockets, skipNegotiation: true, accessTokenFactory: () => token })
  .configureLogging(signalR.LogLevel.None).build()

;(async () => {
  const admin = await login('admin', env.BOOTSTRAP_ADMIN_PASSWORD)
  const call = client(admin.accessToken)
  const adminId = admin.user.id
  const rules = []
  let operatorId
  const hubs = []
  try {
    await call('PUT', '/api/me/alias', { alias: 'Anna' })
    const opLogin = `notify-op-${run}`
    operatorId = (await call('POST', '/api/settings/users', { login: opLogin, fullName: `Operator ${run}`, role: 'Operator', alias: 'Op', password: 'Operator_Passw0rd_1' })).body?.id
    const op = await login(opLogin, 'Operator_Passw0rd_1')

    // Событие колокольчика: исполнителю (админ) — да, другому сотруднику — нет
    const adminEvents = [], opEvents = []
    const adminHub = hub(admin.accessToken), opHub = hub(op.accessToken)
    hubs.push(adminHub, opHub)
    adminHub.on('notification', (n) => adminEvents.push(n))
    opHub.on('notification', (n) => opEvents.push(n))
    await adminHub.start(); await opHub.start()

    const rule = async (name, def) => {
      const r = await call('POST', '/api/automation/rules', {
        name: `${name} ${run}`, description: null, isEnabled: true, isManual: false, useWordForms: false, ignoreHtml: true, stopProcessing: false,
        definition: { whenAll: [], whenAny: [], whatAll: [], whatAny: [], actions: [], ...def },
      })
      if (r.body?.id) rules.push(r.body.id)
      return r
    }
    check('empty notification text rejected', (await rule('Empty', { whenAll: [{ type: 'client_message' }], actions: [{ type: 'notify_assignee', value: ' ' }] })).status === 400)
    // «assign-…» — назначить админу и уведомить; «nobody-…» — уведомить, когда исполнителя нет
    const r1 = await rule('Notify assignee', {
      whenAll: [{ type: 'client_message' }], whatAll: [{ field: 'message_text', operator: 'contains', value: `assign-${run}` }],
      actions: [{ type: 'assign', value: adminId }, { type: 'set_priority', value: 'Urgent' }, { type: 'notify_assignee', value: `Client waits: #{ticket.number} {client.name} ${run}` }],
    })
    const r2 = await rule('Notify nobody', {
      whenAll: [{ type: 'client_message' }], whatAll: [{ field: 'message_text', operator: 'contains', value: `nobody-${run}` }],
      actions: [{ type: 'notify_assignee', value: `Nobody ${run}` }],
    })
    check('rules with notify_assignee saved', r1.status === 200 && r2.status === 200, `${r1.status} ${r2.status}`)

    const before = (await call('GET', '/api/me/notifications')).body
    const say = async (text) => {
      const token = (await (await fetch(`${PUB}/api/widget/${W}/session`, { method: 'POST', headers: H })).json()).visitorToken
      await fetch(`${PUB}/api/widget/${W}/messages`, { method: 'POST', headers: { ...H, 'x-relayo-visitor': token }, body: JSON.stringify({ text, clientMessageId: 'n' + Math.random() }) })
      return until(async () => (await call('GET', '/api/tickets')).body.find((t) => t.lastMessagePreview === text))
    }

    const ticket = await say(`Help assign-${run}`)
    const event = await until(() => adminEvents.find((n) => n.text.includes(String(run))))
    check('assignee gets the notification event', !!event && event.ticketId === ticket.id && event.ticketNumber === ticket.number && event.isRead === false,
      JSON.stringify(event))
    check('variables rendered', new RegExp(`^Client waits: #${ticket.number} .*${run}$`).test(event?.text ?? ''), event?.text)
    check('notification source is the rule', event?.source === `Notify assignee ${run}`, event?.source)
    await sleep(1000)
    check('other agents do not get it', opEvents.length === 0, JSON.stringify(opEvents))

    const list = (await call('GET', '/api/me/notifications')).body
    check('bell list: newest first, unread counted', list.items[0]?.id === event?.id && list.unreadCount === before.unreadCount + 1, JSON.stringify({ unread: list.unreadCount, first: list.items[0] }))
    const opList = (await client(op.accessToken)('GET', '/api/me/notifications')).body
    check('other agent list does not have it', !opList.items.some((n) => n.id === event?.id) && opList.unreadCount === 0, JSON.stringify(opList))
    const foreign = await client(op.accessToken)('POST', `/api/me/notifications/${event?.id}/read`)
    check('other agent cannot mark it read', foreign.status === 200 && db1(await sql(`SELECT CASE WHEN read_at IS NULL THEN 'unread' ELSE 'read' END FROM agent_notifications WHERE id = '${event?.id}'`)) === 'unread')

    const read = await call('POST', `/api/me/notifications/${event?.id}/read`)
    check('mark one read', read.status === 200 && read.body.items.find((n) => n.id === event?.id)?.isRead === true && read.body.unreadCount === before.unreadCount)

    // Без исполнителя — не отправляется, в журнале правила — причина
    const lonely = await say(`Hello nobody-${run}`)
    await sleep(2000)
    check('no assignee: nothing sent', !adminEvents.some((n) => n.text === `Nobody ${run}`) && !opEvents.some((n) => n.text === `Nobody ${run}`))
    const log = (await call('GET', '/api/automation/rules/log?days=1')).body.find((e) => e.ticketNumber === lonely?.number && e.ruleName === `Notify nobody ${run}`)
    check('rule log explains the skip', /no assignee/.test(log?.details ?? ''), log?.details)

    const all = await call('POST', '/api/me/notifications/read')
    check('mark all read', all.status === 200 && all.body.unreadCount === 0 && all.body.items.every((n) => n.isRead))
    check('unauthenticated request rejected', (await fetch(`${ADMIN}/api/me/notifications`)).status === 401)
  } finally {
    for (const h of hubs) await h.stop().catch(() => {})
    for (const id of rules) await call('DELETE', `/api/automation/rules/${id}`)
    // Уведомления этого прогона и временный оператор
    await sql(`DELETE FROM agent_notifications WHERE text LIKE '%${run}%'`)
    if (operatorId) check('temporary operator deleted', (await call('DELETE', `/api/settings/users/${operatorId}`)).status === 204)
    await close()
  }
  console.log(failed ? `${failed} FAILED` : 'ALL PASSED')
  process.exit(failed ? 1 : 0)
})().catch(async (e) => { console.error(e); await close(); process.exit(1) })

function db1(text) { return text.trim() }
