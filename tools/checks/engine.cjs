// Движок правил: события, условия, действия, лимиты, таймер, журнал.
const fs = require('fs')
const env = Object.fromEntries(fs.readFileSync(require('path').join(__dirname, '../..') + '/.env', 'utf8').split('\n')
  .filter((l) => /^[A-Z_]+=/.test(l)).map((l) => { const i = l.indexOf('='); return [l.slice(0, i), l.slice(i + 1).replace(/^"|"$/g, '')] }))
const ADMIN = 'http://localhost:5100'
const PUB = 'http://localhost:5200'
const W = env.TEST_WIDGET_TOKEN_MODE_ID
const H = { origin: 'http://localhost:5300', 'content-type': 'application/json' }
let failed = 0
const check = (name, ok, extra = '') => { console.log(`${ok ? 'PASS' : 'FAIL'} ${name}${extra ? ' — ' + extra : ''}`); if (!ok) failed++ }
const sleep = (ms) => new Promise((r) => setTimeout(r, ms))

;(async () => {
  const login = await (await fetch(`${ADMIN}/api/auth/login`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ login: 'admin', password: env.BOOTSTRAP_ADMIN_PASSWORD }) })).json()
  const auth = { authorization: `Bearer ${login.accessToken}`, 'content-type': 'application/json' }
  const adminId = login.user.id
  const call = async (method, path, body) => {
    const r = await fetch(`${ADMIN}${path}`, { method, headers: auth, body: body ? JSON.stringify(body) : undefined })
    return { status: r.status, body: await r.json().catch(() => null) }
  }
  const rule = (name, def, patch = {}) => call('POST', '/api/automation/rules', {
    name, description: null, isEnabled: true, isManual: false, useWordForms: false, ignoreHtml: true, stopProcessing: false,
    definition: { whenAll: [], whenAny: [], whatAll: [], whatAny: [], actions: [], ...def }, ...patch,
  })
  const visitor = async () => (await (await fetch(`${PUB}/api/widget/${W}/session`, { method: 'POST', headers: H })).json()).visitorToken
  const say = (token, text) => fetch(`${PUB}/api/widget/${W}/messages`, { method: 'POST', headers: { ...H, 'x-relayo-visitor': token }, body: JSON.stringify({ text, clientMessageId: 'e' + Math.random() }) })
  const history = async (token) => (await (await fetch(`${PUB}/api/widget/${W}/messages`, { headers: { ...H, 'x-relayo-visitor': token } })).json())
  const ticketOf = async (text) => (await call('GET', '/api/tickets')).body.find((t) => t.lastMessagePreview === text)

  await call('PUT', '/api/me/alias', { alias: 'Anna' })
  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)

  // 1. Автоответ на новый тикет со словоформами и переменными
  await rule('Deposit auto-reply', {
    whenAll: [{ type: 'ticket_created' }],
    whatAll: [{ field: 'message_text', operator: 'contains', value: 'депозит' }, { field: 'channel', operator: 'eq', value: `widget:${W}` }],
    actions: [{ type: 'send_message', value: 'Ticket #{ticket.number}: we are checking your deposit.' }],
  }, { useWordForms: true })
  // 2. Назначение на администратора на любом сообщении клиента из виджета
  await rule('Assign widget chats', { whenAll: [{ type: 'client_message' }], whatAll: [{ field: 'channel_type', operator: 'eq', value: 'Widget' }, { field: 'assignee', operator: 'eq', value: 'none' }], actions: [{ type: 'assign', value: adminId }] })
  // 3. Выключенное правило не срабатывает
  await rule('Disabled rule', { whenAll: [{ type: 'client_message' }], actions: [{ type: 'send_message', value: 'SHOULD NOT APPEAR' }] }, { isEnabled: false })

  const v1 = await visitor()
  const text1 = `Где мои депозиты? ${Date.now() % 100000}`
  await say(v1, text1)
  await sleep(2500)
  let h = await history(v1)
  const auto = h.find((m) => m.text.includes('we are checking your deposit'))
  check('word forms: «депозиты» matches «депозит»', !!auto)
  const t1 = await ticketOf(text1)
  check('variables rendered', !!auto && auto.text.startsWith(`Ticket #${t1?.number}:`), auto?.text)
  check('auto-reply shown as support, no staff name', auto?.author === 'operator' && auto?.authorName === null)
  check('assign rule applied', t1?.assigneeId === adminId, t1?.assigneeName)
  check('disabled rule ignored', !h.some((m) => m.text === 'SHOULD NOT APPEAR'))
  check('preview keeps client message, not auto-reply', t1?.lastMessagePreview === text1)
  const details = (await call('GET', `/api/tickets/${t1.id}`)).body
  const autoInAdmin = details.chats.flatMap((c) => c.messages).find((m) => m.automated)
  check('admin sees auto-reply marked automated', autoInAdmin?.authorName === 'Auto-reply')

  // 4. Слово не в той форме без словоформ — не срабатывает
  const v2 = await visitor()
  await rule('Exact refund', { whenAll: [{ type: 'ticket_created' }], whatAll: [{ field: 'message_text', operator: 'contains', value: 'refund' }], actions: [{ type: 'send_message', value: 'Refund reply' }] })
  await say(v2, 'I want refunds please')
  await sleep(2000)
  check('substring match without word forms', (await history(v2)).some((m) => m.text === 'Refund reply'))

  // 5. Лимит автоответов: не больше 3 подряд без сообщения клиента. На каждое сообщение клиента ответ приходит
  // (меню бота), а правило, шлющее 4 ответа разом, упирается в лимит.
  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)
  await rule('Echo', { whenAll: [{ type: 'client_message' }], whatAll: [{ field: 'message_text', operator: 'contains', value: 'spam' }], actions: [{ type: 'send_message', value: 'Echo' }] })
  await rule('Flood', { whenAll: [{ type: 'client_message' }], whatAll: [{ field: 'message_text', operator: 'contains', value: 'flood' }],
    actions: [1, 2, 3, 4].map((i) => ({ type: 'send_message', value: `Flood ${i}` })) })
  const v3 = await visitor()
  for (let i = 0; i < 5; i++) { await say(v3, `spam ${i}`); await sleep(700) }
  await sleep(2500)
  const echoes = (await history(v3)).filter((m) => m.text === 'Echo').length
  check('every client message gets its auto-reply (bot menu)', echoes === 5, String(echoes))
  await say(v3, 'flood')
  await sleep(2500)
  const floods = (await history(v3)).filter((m) => m.text.startsWith('Flood')).length
  check('auto-reply limit: 3 in a row without a client message', floods === 3, String(floods))

  // 6. Защита от зацикливания и stop processing: правило меняет статус, правило на status_changed не срабатывает от него
  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)
  await rule('Set waiting', { whenAll: [{ type: 'client_message' }], actions: [{ type: 'set_status', value: 'WaitingClient' }] }, { stopProcessing: true })
  await rule('After stop', { whenAll: [{ type: 'client_message' }], actions: [{ type: 'send_message', value: 'AFTER STOP' }] })
  await rule('On status change', { whenAll: [{ type: 'status_changed' }], actions: [{ type: 'send_message', value: 'STATUS LOOP' }] })
  const v4 = await visitor()
  const text4 = `loop ${Date.now() % 100000}`
  await say(v4, text4)
  await sleep(2500)
  h = await history(v4)
  const t4 = await ticketOf(text4)
  check('set_status applied', t4?.status === 'WaitingClient', t4?.status)
  check('stop processing respected', !h.some((m) => m.text === 'AFTER STOP'))
  check('rule actions do not trigger rules', !h.some((m) => m.text === 'STATUS LOOP'))
  // ...а действие оператора (закрытие) — триггерит
  await call('POST', `/api/tickets/${t4.id}/close`)
  await sleep(2000)
  check('operator close triggers status_changed rule', (await history(v4)).some((m) => m.text === 'STATUS LOOP'))

  // 7. Ответ оператора со словом «bye» закрывает тикет
  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)
  await rule('Close on bye', { whenAll: [{ type: 'operator_replied' }], whatAll: [{ field: 'message_text', operator: 'contains', value: 'bye' }], actions: [{ type: 'close_ticket' }] })
  const v5 = await visitor()
  const text5 = `close me ${Date.now() % 100000}`
  await say(v5, text5)
  await sleep(1000)
  const t5 = await ticketOf(text5)
  const chat5 = (await call('GET', `/api/tickets/${t5.id}`)).body.chats[0].id
  await call('POST', `/api/tickets/${t5.id}/messages`, { chatId: chat5, text: 'Thanks, bye!' })
  await sleep(2000)
  check('operator_replied rule closes ticket', (await call('GET', `/api/tickets/${t5.id}`)).body.ticket.status === 'Closed')

  // 7a. Внутренняя заметка и VIP по группе тикета; выключенное правило без событий и действий — черновик
  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)
  const group = (await call('POST', '/api/settings/groups', { name: `Engine check ${Date.now() % 100000}` })).body
  await rule('Note for group', {
    whenAll: [{ type: 'client_message' }],
    whatAll: [{ field: 'group', operator: 'eq', value: group.id }, { field: 'message_text', operator: 'neq', value: 'skip' }],
    actions: [{ type: 'add_note', value: 'Ticket #{ticket.number} needs a check' }, { type: 'set_vip', value: 'true' }],
  })
  const draft = await rule('Draft', {}, { isEnabled: false })
  check('disabled rule may have no events and actions', draft.status === 200, String(draft.status))
  check('enabled rule needs an event', (await rule('No events', { actions: [{ type: 'unassign' }] })).status === 400)
  const v8 = await visitor()
  const text8 = `note me ${Date.now() % 100000}`
  await say(v8, text8)
  await sleep(1500)
  const t8 = await ticketOf(text8)
  const notesBefore = (await call('GET', `/api/tickets/${t8.id}`)).body.chats.flatMap((c) => c.messages).filter((m) => m.visibility === 'Internal').length
  check('group condition: no group — rule skipped', notesBefore === 0, String(notesBefore))
  await call('PUT', `/api/tickets/${t8.id}/group`, { groupId: group.id })
  await say(v8, 'skip')
  await sleep(1500)
  check('text neq: rule skipped', (await call('GET', `/api/tickets/${t8.id}`)).body.chats.flatMap((c) => c.messages).every((m) => m.visibility !== 'Internal'))
  await say(v8, 'now with a group')
  await sleep(2000)
  const notes8 = (await call('GET', `/api/tickets/${t8.id}`)).body.chats.flatMap((c) => c.messages).filter((m) => m.visibility === 'Internal')
  check('add_note: internal note by the rule', notes8.length === 1 && notes8[0].text === `Ticket #${t8.number} needs a check` && notes8[0].automated, JSON.stringify(notes8))
  check('add_note: client does not see the note', !(await history(v8)).some((m) => m.text.includes('needs a check')))
  const vip = require('child_process').execFileSync('node', [require('path').join(__dirname, 'db.cjs'), `SELECT is_vip FROM clients WHERE id = '${t8.clientId}'`], { encoding: 'utf8' }).trim()
  check('set_vip: client marked VIP', /^(1|true|t)$/.test(vip), vip)
  await call('DELETE', `/api/settings/groups/${group.id}`)

  // 7b. Группа и тема: правило переводит тикет в группу и задаёт тему с переменными
  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)
  const queue = (await call('POST', '/api/settings/groups', { name: `Queue check ${Date.now() % 100000}` })).body
  const longSubject = await rule('Too long subject', { whenAll: [{ type: 'client_message' }], actions: [{ type: 'set_subject', value: 'x'.repeat(256) }] })
  check('set_subject: longer than 255 rejected', longSubject.status === 400, longSubject.body?.title)
  await rule('Group and subject', {
    whenAll: [{ type: 'ticket_created' }],
    actions: [{ type: 'set_group', value: queue.id }, { type: 'set_subject', value: 'Chat #{ticket.number}' }],
  })
  const v9 = await visitor()
  const text9 = `group me ${Date.now() % 100000}`
  await say(v9, text9)
  await sleep(2000)
  const t9 = await ticketOf(text9)
  check('set_group: ticket moved to the group', t9?.groupId === queue.id && t9.groupName === queue.name, JSON.stringify({ group: t9?.groupName }))
  check('set_subject: subject with variables', t9?.subject === `Chat #${t9?.number}`, t9?.subject)
  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)
  await rule('Clear group', { whenAll: [{ type: 'client_message' }], actions: [{ type: 'set_group', value: 'none' }] })
  await say(v9, 'clear the group')
  await sleep(2000)
  check('set_group none: group removed', (await ticketOf('clear the group'))?.groupId === null)
  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)
  await call('DELETE', `/api/settings/groups/${queue.id}`)

  // 7c. Распределение среди тех, кто в сети: наименее загруженному и по кругу; никого в сети — тикет в очереди.
  // Два проверочных сотрудника заводятся один раз и после проверки блокируются (у них остаётся история тикетов).
  const db = (sql) => require('child_process').execFileSync('node', [require('path').join(__dirname, 'db.cjs'), sql], { encoding: 'utf8' }).trim()
  const pool = (await call('POST', '/api/settings/groups', { name: `Distribution check ${Date.now() % 100000}` })).body
  const agents = []
  for (const login of ['dist-check-a', 'dist-check-b']) {
    let u = (await call('GET', '/api/settings/users')).body.find((x) => x.login === login)
    if (!u) u = (await call('POST', '/api/settings/users', { login, fullName: login, role: 'Operator', alias: login, password: `Pw-${Math.random()}-check` })).body
    await call('PUT', `/api/settings/users/${u.id}`, { fullName: login, alias: login, role: 'Operator', isBlocked: false, profile: { groupIds: [pool.id] } })
    await call('PUT', `/api/settings/users/${u.id}/status`, { status: 'Online' })
    agents.push(u.id)
  }
  // Нагрузка с прошлых прогонов не должна влиять: закрываем их открытые тикеты.
  db(`UPDATE tickets SET status = 'Closed' WHERE assignee_id IN ('${agents.join("','")}') AND status <> 'Closed'`)
  const ticketsBy = async (prefix, n) => {
    const out = []
    for (let i = 0; i < n; i++) {
      const text = `${prefix} ${i} ${Date.now() % 100000}`
      await say(await visitor(), text)
      await sleep(1500)
      out.push(await ticketOf(text))
    }
    return out
  }
  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)
  const badPool = await rule('Bad pool', { whenAll: [{ type: 'ticket_created' }], actions: [{ type: 'assign_least_busy', value: 'group:00000000-0000-0000-0000-000000000001' }] })
  check('distribution: unknown group rejected', badPool.status === 400, badPool.body?.title)
  await rule('Least busy', { whenAll: [{ type: 'ticket_created' }], actions: [{ type: 'assign_least_busy', value: `group:${pool.id}` }] })
  const least = await ticketsBy('least busy', 3)
  const leastIds = least.map((t) => t?.assigneeId)
  check('least busy: two tickets go to different agents', leastIds[0] && leastIds[1] && leastIds[0] !== leastIds[1] && agents.includes(leastIds[0]) && agents.includes(leastIds[1]), JSON.stringify(leastIds))
  check('least busy: the third goes to an agent of the group', agents.includes(leastIds[2]), String(leastIds[2]))

  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)
  db(`UPDATE tickets SET status = 'Closed' WHERE assignee_id IN ('${agents.join("','")}') AND status <> 'Closed'`)
  await rule('Round robin', { whenAll: [{ type: 'ticket_created' }], actions: [{ type: 'assign_round_robin', value: `user:${agents[0]},user:${agents[1]}` }] })
  const robin = (await ticketsBy('round robin', 3)).map((t) => t?.assigneeId)
  check('round robin: agents take turns', robin[0] !== robin[1] && robin[2] === robin[0] && agents.includes(robin[0]) && agents.includes(robin[1]), JSON.stringify(robin))

  for (const id of agents) await call('PUT', `/api/settings/users/${id}/status`, { status: 'Offline' })
  const [offline] = await ticketsBy('nobody online', 1)
  check('nobody online: the ticket stays in the queue', offline && offline.assigneeId === null, String(offline?.assigneeId))
  const distLog = (await call('GET', '/api/automation/rules/log?days=1')).body
  check('nobody online: the reason is in the rule log', distLog.some((e) => e.ticketNumber === offline?.number && /nobody of the agents is online/.test(e.details)), JSON.stringify(distLog.find((e) => e.ticketNumber === offline?.number)))

  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)
  db(`UPDATE tickets SET status = 'Closed' WHERE assignee_id IN ('${agents.join("','")}') AND status <> 'Closed'`)
  for (const id of agents) await call('PUT', `/api/settings/users/${id}`, { fullName: 'Distribution check', alias: null, role: 'Operator', isBlocked: true, profile: { groupIds: [] } })
  await call('DELETE', `/api/settings/groups/${pool.id}`)

  // 7d. HTTP-запрос правила: приёмник на время проверки; адрес и заголовок — секреты (в админке маскируются, в БД
  // зашифрованы); POST — тело JSON с переменными, GET — переменные в адресе; ответ 500 — повтор.
  const received = []
  let failNext = 1
  const receiver = require('http').createServer((req, res) => {
    let data = ''
    req.on('data', (c) => (data += c))
    req.on('end', () => {
      received.push({ method: req.method, url: req.url, key: req.headers['x-check-key'], type: req.headers['content-type'], body: data })
      if (req.url.startsWith('/flaky') && failNext-- > 0) { res.statusCode = 500; return res.end('fail') }
      res.end('ok')
    })
  })
  await new Promise((r) => receiver.listen(5399, r))
  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)
  const secretPath = `secret-path-${Date.now()}`
  const httpRule = await rule('HTTP hooks', {
    whenAll: [{ type: 'ticket_created' }],
    actions: [
      { type: 'http_request', value: JSON.stringify({ method: 'POST', url: `http://localhost:5399/flaky/${secretPath}`, headers: ['X-Check-Key: fake-secret-header'],
        body: { ticket: '{ticket.number}', client: '{client.name}', link: '{ticket.url}' } }) },
      { type: 'http_request', value: JSON.stringify({ method: 'GET', url: 'http://localhost:5399/get?text={client.name}-{ticket.number}' }) },
    ],
  })
  check('http_request: rule saved', httpRule.status === 200, JSON.stringify(httpRule.body?.title ?? ''))
  const shown = JSON.parse(httpRule.body.definition.actions[0].value)
  check('http_request: URL and header masked in the admin', shown.url === 'http://localhost:5399/***' && shown.headers[0] === 'X-Check-Key: ***'
    && !JSON.stringify(httpRule.body).includes(secretPath) && !JSON.stringify(httpRule.body).includes('fake-secret-header'), JSON.stringify(shown))
  const storedDefinition = db(`SELECT definition FROM rules WHERE id = '${httpRule.body.id}'`)
  check('http_request: encrypted in the DB', !storedDefinition.includes(secretPath) && !storedDefinition.includes('fake-secret-header') && storedDefinition.includes('enc:'))
  // Сохранение без изменений из админки (с масками) — ничего не меняет и не теряет секрет.
  const resaved = await call('PUT', `/api/automation/rules/${httpRule.body.id}`, { ...httpRule.body, definition: httpRule.body.definition })
  check('http_request: saving the masked request keeps it', resaved.status === 200 && db(`SELECT definition FROM rules WHERE id = '${httpRule.body.id}'`) === storedDefinition,
    JSON.stringify(resaved.body?.title ?? ''))
  // Анонимный посетитель: имени нет, {client.name} пустой (как в автоответах); кодирование адреса проверяют модульные тесты.
  const v10 = await visitor()
  const text10 = `http hook ${Date.now() % 100000}`
  await say(v10, text10)
  await sleep(9000)
  const t10 = await ticketOf(text10)
  const posts = received.filter((r) => r.method === 'POST')
  const post = posts.at(-1)
  const body = post ? JSON.parse(post.body) : {}
  check('http_request POST: retried after 500, body JSON with variables, header sent', posts.length === 2 && post.url === `/flaky/${secretPath}`
    && post.key === 'fake-secret-header' && /application\/json/.test(post.type) && body.ticket === String(t10?.number) && body.client === '',
    JSON.stringify(received.map((r) => ({ ...r, body: r.body.slice(0, 120) }))))
  const get = received.find((r) => r.method === 'GET')
  check('http_request GET: variables in the URL', get && get.url === `/get?text=-${t10?.number}`, get?.url)
  receiver.close()
  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)

  // 8. Таймер: оператор не ответил 1 минуту
  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)
  await rule('No reply 1 min', { whenAll: [{ type: 'no_operator_reply', minutes: 1 }], actions: [{ type: 'send_message', value: 'Sorry for the wait' }] })
  const v6 = await visitor()
  await say(v6, 'timer first')
  await sleep(2000)
  await say(v6, 'timer second')
  const v7 = await visitor()
  const text7 = `answered ${Date.now() % 100000}`
  await say(v7, text7)
  await sleep(1500)
  const t7 = await ticketOf(text7)
  const chat7 = (await call('GET', `/api/tickets/${t7.id}`)).body.chats[0].id
  await call('POST', `/api/tickets/${t7.id}/messages`, { chatId: chat7, text: 'Here I am' })
  console.log('… waiting 75 s for the timer')
  await sleep(75_000)
  const waits = (await history(v6)).filter((m) => m.text === 'Sorry for the wait').length
  check('timer fires once for two unanswered messages', waits === 1, String(waits))
  check('timer skipped when operator answered', !(await history(v7)).some((m) => m.text === 'Sorry for the wait'))

  // 9. Журнал
  const log = (await call('GET', '/api/automation/rules/log?days=1')).body
  check('execution log written', log.some((e) => e.ruleName === 'Deposit auto-reply' && e.applied) && log.some((e) => e.trigger.startsWith('no_operator_reply')))
  check('limit recorded in log', log.some((e) => e.ruleName === 'Flood' && /limit of 3 auto-replies in a row/.test(e.details)))

  for (const r of (await call('GET', '/api/automation/rules')).body) await call('DELETE', `/api/automation/rules/${r.id}`)
  console.log(failed ? `${failed} FAILED` : 'ALL PASSED')
  process.exit(failed ? 1 : 0)
})().catch((e) => { console.error(e); process.exit(1) })
