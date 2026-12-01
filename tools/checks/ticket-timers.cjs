// Таймеры от времени тикета и новые условия правил (как в Usedesk): «тикет не менялся N минут» (last_updated_at),
// «с создания тикета прошло N минут» (published_at), событие «сотрудник добавил заметку» (comment_from_agent),
// условия «тег содержит текст» и «последнее сообщение от». Ждёт около двух минут: таймеры минутные.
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
  const until = async (fn, ms = 20000) => { const end = Date.now() + ms; while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(500) } return null }
  const notes = async (id) => (await call('GET', `/api/tickets/${id}`)).body.chats.flatMap((c) => c.messages).filter((m) => m.visibility === 'Internal').map((m) => m.text)
  const count = (list, text) => list.filter((t) => t === text).length
  const start = async (text) => {
    const token = (await (await fetch(`${PUB}/api/widget/${W}/session`, { method: 'POST', headers: H })).json()).visitorToken
    await fetch(`${PUB}/api/widget/${W}/messages`, { method: 'POST', headers: { ...H, 'x-relayo-visitor': token }, body: JSON.stringify({ text, clientMessageId: 'tt' + Math.random() }) })
    const ticket = await until(async () => (await call('GET', '/api/tickets')).body.find((t) => t.lastMessagePreview === text))
    return ticket && (await call('GET', `/api/tickets/${ticket.id}`)).body
  }
  await call('PUT', '/api/me/alias', { alias: 'Anna' })
  const rules = []
  const tickets = []

  try {
    rules.push(await rule('Idle', {
      whenAll: [{ type: 'no_ticket_update', minutes: 1 }], whatAll: [{ field: 'tag_name', operator: 'contains', value: `IDLE-${run}` }],
      actions: [{ type: 'add_note', value: `idle-${run}` }],
    }))
    rules.push(await rule('Age', {
      whenAll: [{ type: 'ticket_age', minutes: 1 }], whatAll: [{ field: 'message_text', operator: 'contains', value: `age-${run}` }],
      actions: [{ type: 'add_note', value: `age-${run}` }],
    }))
    rules.push(await rule('Note', {
      whenAll: [{ type: 'note_added' }],
      whatAll: [{ field: 'message_text', operator: 'contains', value: `who-${run}` }, { field: 'last_message_from', operator: 'eq', value: 'client' }],
      actions: [{ type: 'add_note', value: `noted-${run}` }],
    }))
    check('rules saved', rules.every((r) => r.status === 200), rules.map((r) => r.status + ' ' + (r.body?.title ?? '')).join(','))
    check('unknown author rejected', (await rule('Bad', { whenAll: [{ type: 'note_added' }], whatAll: [{ field: 'last_message_from', operator: 'eq', value: 'bot' }] })).status === 400)

    // Тикет 1: клиент написал, сотрудник поставил тег — дальше тишина. Тикет 2: то же, но через 30 с сотрудник пишет заметку.
    const quiet = await start(`Quiet age-${run}`)
    const busy = await start(`Busy ${run}`)
    tickets.push(quiet, busy)
    await call('PUT', `/api/tickets/${quiet.ticket.id}/tags`, { tags: [`idle-${run}`] })
    await call('PUT', `/api/tickets/${busy.ticket.id}/tags`, { tags: [`idle-${run}`] })

    // Заметка сотрудника: событие note_added, текст — сама заметка, последним писал клиент.
    console.log('… waiting 30 s before the note')
    await sleep(30000)
    await call('POST', `/api/tickets/${busy.ticket.id}/notes`, { chatId: busy.chats[0].id, text: `Escalate who-${run}` })
    check('note event: the rule ran on the agent note', !!(await until(async () => (await notes(busy.ticket.id)).includes(`noted-${run}`))))
    // Ответ сотрудника — теперь последним писал не клиент.
    await call('POST', `/api/tickets/${quiet.ticket.id}/messages`, { chatId: quiet.chats[0].id, text: `Reply ${run}` })
    await call('POST', `/api/tickets/${quiet.ticket.id}/notes`, { chatId: quiet.chats[0].id, text: `Again who-${run}` })

    console.log('… waiting 50 s for the timers')
    await sleep(50000)
    const quietNotes = await notes(quiet.ticket.id)
    check('ticket age timer fired once', count(quietNotes, `age-${run}`) === 1, JSON.stringify(quietNotes))
    check('last message from: agent reply is not the client', !quietNotes.includes(`noted-${run}`))
    check('no changes: not yet for the ticket changed 30 s later', count(await notes(busy.ticket.id), `idle-${run}`) === 0)
    check('ticket age: other text does not match', !(await notes(busy.ticket.id)).includes(`age-${run}`))

    // Тикет 2: отсчёт — от заметки (~30 с). Тикет 1: от заметки правила «с создания прошло» (~65 с) — изменения правил-таймеров
    // тоже начинают отсчёт заново, как last_updated_at в Usedesk.
    console.log('… waiting up to 80 s for the second pause')
    check('no changes: fired for the second ticket after its note',
      !!(await until(async () => count(await notes(busy.ticket.id), `idle-${run}`) === 1, 40000)), JSON.stringify(await notes(busy.ticket.id)))
    check('no changes: counted again from the change made by a timer rule',
      !!(await until(async () => count(await notes(quiet.ticket.id), `idle-${run}`) === 1, 80000)), JSON.stringify(await notes(quiet.ticket.id)))
    // Своя заметка правила «не менялся» сдвинула время, но второй раз до действия людей оно не срабатывает.
    console.log('… waiting 75 s: the timer rule must not repeat itself')
    await sleep(75000)
    check('no changes: the rule does not repeat without new activity',
      count(await notes(quiet.ticket.id), `idle-${run}`) === 1 && count(await notes(busy.ticket.id), `idle-${run}`) === 1)
    const log = (await call('GET', '/api/automation/rules/log?days=1')).body.filter((e) => e.ruleName === `Idle ${run}`)
    check('execution log shows the timer', log.length === 2 && log.every((e) => e.trigger === 'no_ticket_update 1 min'), log.map((e) => e.trigger).join(' | '))
  } finally {
    for (const t of tickets) if (t) await call('POST', `/api/tickets/${t.ticket.id}/close`)
    for (const r of rules) if (r.body?.id) await call('DELETE', `/api/automation/rules/${r.body.id}`)
    const tags = (await call('GET', '/api/settings/tags')).body ?? []
    for (const t of tags.filter((t) => t.name === `idle-${run}`)) await call('DELETE', `/api/settings/tags/${t.id}`)
  }
  console.log(failed ? `${failed} FAILED` : 'ALL PASSED')
  process.exit(failed ? 1 : 0)
})().catch((e) => { console.error(e); process.exit(1) })
