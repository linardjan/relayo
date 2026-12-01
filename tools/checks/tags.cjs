// Теги: справочник (создание, переименование, удаление), теги в карточке и фильтр списка, правила — событие «теги
// изменились», условие «тег есть / нет», действия «добавить / убрать тег» и цепочка (правило ставит тег, другое снимает).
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
  const tagsOf = async (id) => (await call('GET', `/api/tickets/${id}`)).body.ticket.tags.map((t) => t.name)
  const until = async (fn, ms = 20000) => { const end = Date.now() + ms; while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(500) } return null }
  await call('PUT', '/api/me/alias', { alias: 'Anna' })
  const rules = []
  const tagIds = []

  try {
    // 1. Справочник: создание, повтор имени (без учёта регистра), переименование, пустое имя
    const distribute = await call('POST', '/api/settings/tags', { name: `  Distribute   ${run} ` })
    check('tag created, spaces collapsed', distribute.status === 200 && distribute.body.name === `Distribute ${run}`, distribute.body?.name)
    tagIds.push(distribute.body.id)
    check('same name in other case rejected', (await call('POST', '/api/settings/tags', { name: `distribute ${run}` })).status === 409)
    check('empty name rejected', (await call('POST', '/api/settings/tags', { name: '  ' })).status === 400)
    const vip = await call('POST', '/api/settings/tags', { name: `vip ${run}` })
    tagIds.push(vip.body.id)
    const renamed = await call('PUT', `/api/settings/tags/${vip.body.id}`, { name: `VIP ${run}` })
    check('tag renamed (case only)', renamed.status === 200 && renamed.body.name === `VIP ${run}`, renamed.body?.title)
    const choices = (await call('GET', '/api/tickets/tags')).body
    check('tag choices for agents', choices.some((t) => t.id === distribute.body.id))

    // 2. Правила: сообщение клиента ставит тег; на «теги изменились» с тегом — заметка и снятие тега (цепочка)
    rules.push(await rule('Tag on message', {
      whenAll: [{ type: 'client_message' }], whatAll: [{ field: 'message_text', operator: 'contains', value: `tagme-${run}` }],
      actions: [{ type: 'add_tag', value: distribute.body.id }],
    }))
    rules.push(await rule('Distribute by tag', {
      whenAll: [{ type: 'tags_changed' }], whatAll: [{ field: 'tag', operator: 'eq', value: distribute.body.id }],
      actions: [{ type: 'add_note', value: `chained-${run}` }, { type: 'remove_tag', value: distribute.body.id }],
    }))
    rules.push(await rule('VIP by agent', {
      whenAll: [{ type: 'tags_changed' }],
      whatAll: [{ field: 'tag', operator: 'eq', value: vip.body.id }, { field: 'tag', operator: 'neq', value: distribute.body.id }],
      actions: [{ type: 'add_note', value: `vip-${run}` }],
    }))
    check('rules with tags saved', rules.every((r) => r.status === 200), rules.map((r) => r.status + ' ' + (r.body?.title ?? '')).join(','))
    const bad = await rule('Unknown tag', { whenAll: [{ type: 'client_message' }], actions: [{ type: 'add_tag', value: '00000000-0000-0000-0000-000000000001' }] })
    check('unknown tag in rule rejected', bad.status === 400)
    if (bad.body?.id) rules.push(bad)

    // 3. Клиент пишет кодовое слово: правило ставит тег, второе по цепочке пишет заметку и снимает его
    const token = (await (await fetch(`${PUB}/api/widget/${W}/session`, { method: 'POST', headers: H })).json()).visitorToken
    const text = `Tag check tagme-${run}`
    await fetch(`${PUB}/api/widget/${W}/messages`, { method: 'POST', headers: { ...H, 'x-relayo-visitor': token }, body: JSON.stringify({ text, clientMessageId: 't' + run }) })
    const ticket = await until(async () => (await call('GET', '/api/tickets')).body.find((t) => t.lastMessagePreview === text))
    check('ticket created', !!ticket)
    check('chain: tag added by one rule, handled and removed by another', !!(await until(async () =>
      (await notes(ticket.id)).includes(`chained-${run}`) && !(await tagsOf(ticket.id)).includes(`Distribute ${run}`))))
    const log = (await call('GET', '/api/automation/rules/log?days=1')).body.filter((e) => e.ticketNumber === ticket.number)
    check('rule log shows the chained run', log.some((e) => e.trigger.startsWith('tags_changed (by rule')), log.map((e) => e.trigger).join(' | '))

    // 4. Сотрудник ставит теги: имеющийся и новый — новый становится тегом, правило на «теги изменились»
    const set = await call('PUT', `/api/tickets/${ticket.id}/tags`, { tags: [`vip ${run}`, `new-${run}`, `NEW-${run}`] })
    check('agent sets tags, new name creates a tag, duplicates merged', set.status === 200
      && JSON.stringify(set.body.tags.map((t) => t.name).sort()) === JSON.stringify([`VIP ${run}`, `new-${run}`].sort()), JSON.stringify(set.body?.tags))
    const created = set.body.tags.find((t) => t.name === `new-${run}`)
    if (created) tagIds.push(created.id)
    check('tags_changed rule ran for the agent change', !!(await until(async () => (await notes(ticket.id)).includes(`vip-${run}`))))
    const same = await call('PUT', `/api/tickets/${ticket.id}/tags`, { tags: [`VIP ${run}`, `new-${run}`] })
    check('same tags: nothing changes', same.status === 200 && same.body.tags.length === 2)

    // 5. Список: фильтр по тегу и теги в строках
    const found = (await call('GET', `/api/tickets/search?tag=${vip.body.id}&search=${ticket.number}`)).body
    const notFound = (await call('GET', `/api/tickets/search?tag=${distribute.body.id}&search=${ticket.number}`)).body
    check('filter by tag', found.items.some((t) => t.id === ticket.id) && !notFound.items.some((t) => t.id === ticket.id))
    check('tags in the list rows', found.items.find((t) => t.id === ticket.id)?.tags?.length === 2)
    const list = (await call('GET', '/api/settings/tags')).body
    check('ticket count on the tags page', list.find((t) => t.id === vip.body.id)?.ticketCount === 1)

    // 6. Удаление: тег из правил — нельзя; свободный — снимается с тикетов
    const used = await call('DELETE', `/api/settings/tags/${distribute.body.id}`)
    check('tag used by rules cannot be deleted', used.status === 409, used.body?.title)
    check('free tag deleted', (await call('DELETE', `/api/settings/tags/${created.id}`)).status === 204)
    check('deleted tag removed from the ticket', JSON.stringify(await tagsOf(ticket.id)) === JSON.stringify([`VIP ${run}`]))
    check('tags of a missing ticket: 404', (await call('PUT', '/api/tickets/00000000-0000-0000-0000-000000000001/tags', { tags: ['x'] })).status === 404)

    await call('POST', `/api/tickets/${ticket.id}/close`)
  } finally {
    // Уборка: правила, затем теги этого прогона
    for (const r of rules) if (r.body?.id) await call('DELETE', `/api/automation/rules/${r.body.id}`)
    for (const id of tagIds) await call('DELETE', `/api/settings/tags/${id}`)
  }
  console.log(failed ? `${failed} FAILED` : 'ALL PASSED')
  process.exit(failed ? 1 : 0)
})().catch((e) => { console.error(e); process.exit(1) })
