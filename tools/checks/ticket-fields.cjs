// Доп. поля тикета: справочник и проверки, карточка тикета с условиями показа, событие и действие в правилах.
// В конце удаляет созданные правила и поля.
const fs = require('fs')
const path = require('path')
const { execFileSync } = require('child_process')
const env = Object.fromEntries(fs.readFileSync(path.join(__dirname, '../..') + '/.env', 'utf8').split('\n')
  .filter((l) => /^[A-Z_]+=/.test(l)).map((l) => { const i = l.indexOf('='); return [l.slice(0, i), l.slice(i + 1).replace(/^"|"$/g, '')] }))
const ADMIN = 'http://localhost:5100'
const PUB = 'http://localhost:5200'
const W = env.TEST_WIDGET_TOKEN_MODE_ID
const H = { origin: 'http://localhost:5300', 'content-type': 'application/json' }
let failed = 0
const check = (name, ok, extra = '') => { console.log(`${ok ? 'PASS' : 'FAIL'} ${name}${extra ? ' — ' + extra : ''}`); if (!ok) failed++ }
const sleep = (ms) => new Promise((r) => setTimeout(r, ms))
const db = (sql) => execFileSync('node', [path.join(__dirname, 'db.cjs'), sql], { encoding: 'utf8' }).trim()

;(async () => {
  const login = await (await fetch(`${ADMIN}/api/auth/login`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ login: 'admin', password: env.BOOTSTRAP_ADMIN_PASSWORD }) })).json()
  const auth = { authorization: `Bearer ${login.accessToken}`, 'content-type': 'application/json' }
  const call = async (method, p, body) => {
    const r = await fetch(`${ADMIN}${p}`, { method, headers: auth, body: body ? JSON.stringify(body) : undefined })
    return { status: r.status, body: await r.json().catch(() => null) }
  }
  const field = (input) => call('POST', '/api/settings/ticket-fields', {
    isActive: true, isHidden: false, isRequired: false, parentFieldId: null, conditions: { all: [], any: [] }, options: [], ...input,
  })
  const rule = (name, def) => call('POST', '/api/automation/rules', {
    name, description: null, isEnabled: true, isManual: false, useWordForms: false, ignoreHtml: true, stopProcessing: false,
    definition: { whenAll: [], whenAny: [], whatAll: [], whatAny: [], actions: [], ...def },
  })
  const visitor = async () => (await (await fetch(`${PUB}/api/widget/${W}/session`, { method: 'POST', headers: H })).json()).visitorToken
  const say = (token, text) => fetch(`${PUB}/api/widget/${W}/messages`, { method: 'POST', headers: { ...H, 'x-relayo-visitor': token }, body: JSON.stringify({ text, clientMessageId: 'f' + Math.random() }) })
  const history = async (token) => (await (await fetch(`${PUB}/api/widget/${W}/messages`, { headers: { ...H, 'x-relayo-visitor': token } })).json())
  const created = { rules: [], fields: [] }
  const cleanup = async () => {
    for (const id of created.rules) await call('DELETE', `/api/automation/rules/${id}`)
    for (const id of [...created.fields].reverse()) await call('DELETE', `/api/settings/ticket-fields/${id}`)
  }

  try {
    await call('PUT', '/api/me/alias', { alias: 'Anna' })
    const suffix = Date.now() % 100000

    // Справочник
    const topic = (await field({ name: `Topic ${suffix}`, type: 'List', isRequired: true, options: [
      { id: null, name: 'Payment', isHidden: false }, { id: null, name: 'Language', isHidden: false }, { id: null, name: 'Bot only', isHidden: true },
    ] })).body
    created.fields.push(topic.id)
    const opt = (f, name) => f.options.find((o) => o.name === name)?.id
    const subtopic = (await field({ name: `Subtopic ${suffix}`, type: 'List', parentFieldId: topic.id,
      conditions: { all: [{ field: 'channel', operator: 'eq', value: `widget:${W}` }], any: [] },
      options: [{ id: null, name: 'Refund', isHidden: false }] })).body
    created.fields.push(subtopic.id)
    const telegramOnly = (await field({ name: `Telegram only ${suffix}`, type: 'Text',
      conditions: { all: [{ field: 'channel_type', operator: 'eq', value: 'Telegram' }], any: [] } })).body
    created.fields.push(telegramOnly.id)
    const checked = (await field({ name: `Checked ${suffix}`, type: 'Checkbox', isHidden: true })).body
    created.fields.push(checked.id)
    const contract = (await field({ name: `Contract ${suffix}`, type: 'Text' })).body
    created.fields.push(contract.id)
    const external = (await field({ name: `External ${suffix}`, type: 'Text', isReadOnly: true })).body
    created.fields.push(external.id)
    // Администратор видит поле, даже если оно доступно только группе, в которой его нет.
    const groupId = (await call('GET', '/api/settings/groups')).body[0]?.id
    const forGroup = (await field({ name: `For group ${suffix}`, type: 'Checkbox', agentGroupIds: groupId ? [groupId] : [] })).body
    created.fields.push(forGroup.id)
    check('read-only field and agent groups saved', external?.isReadOnly === true && (!groupId || forGroup?.agentGroupIds?.[0] === groupId), JSON.stringify(forGroup))
    const badGroup = await call('PUT', `/api/settings/ticket-fields/${forGroup.id}`, { ...forGroup, agentGroupIds: ['00000000-0000-0000-0000-000000000001'] })
    check('unknown agent group rejected', badGroup.status === 404, badGroup.body?.title)
    check('fields created', [topic, subtopic, telegramOnly, checked, contract].every((f) => f?.id) && topic.options.length === 3,
      JSON.stringify([topic, subtopic].map((f) => f?.title ?? f?.name)))

    const twice = await field({ name: `Twice ${suffix}`, type: 'List', options: [{ id: null, name: 'A', isHidden: false }, { id: null, name: 'a', isHidden: false }] })
    check('duplicate options rejected', twice.status === 400 && /listed twice/.test(twice.body?.title ?? ''), twice.body?.title)
    const retype = await call('PUT', `/api/settings/ticket-fields/${contract.id}`, { ...contract, type: 'List', options: [] })
    check('type cannot be changed', retype.status === 400 && /cannot be changed/.test(retype.body?.title ?? ''), retype.body?.title)
    const cycle = await call('PUT', `/api/settings/ticket-fields/${topic.id}`, { ...topic, parentFieldId: subtopic.id })
    check('parent cycle rejected', cycle.status === 400 && /child of this field/.test(cycle.body?.title ?? ''), cycle.body?.title)
    const byText = await field({ name: `By text ${suffix}`, type: 'Text', conditions: { all: [{ field: 'message_text', operator: 'contains', value: 'x' }], any: [] } })
    check('display condition on the message text rejected', byText.status === 400, byText.body?.title)
    const badRule = await rule('Bad field value', { whenAll: [{ type: 'client_message' }], actions: [{ type: 'set_ticket_field', fieldId: topic.id, value: opt(subtopic, 'Refund') }] })
    check('rule: an option of another field rejected', badRule.status === 400 && /not valid for the field/.test(badRule.body?.title ?? ''), badRule.body?.title)

    // Правила: тема стала «Payment» → флажок и заметка; сообщение клиента при флажке → автоответ
    const r1 = await rule('Payment topic', {
      whenAll: [{ type: 'ticket_field_changed', fieldId: topic.id }],
      whatAll: [{ field: 'ticket_field', operator: 'eq', value: opt(topic, 'Payment'), fieldId: topic.id }],
      actions: [{ type: 'set_ticket_field', fieldId: checked.id, value: 'true' }, { type: 'add_note', value: 'Payment topic' }],
    })
    const r2 = await rule('Checked reply', {
      whenAll: [{ type: 'client_message' }],
      whatAll: [{ field: 'ticket_field', operator: 'eq', value: 'true', fieldId: checked.id }, { field: 'ticket_field', operator: 'contains', value: '15/', fieldId: contract.id }],
      actions: [{ type: 'send_message', value: 'Checked reply' }],
    })
    // «Было → стало» у события поля (как в Usedesk): тема сменилась с Payment на Language; ушла с Payment; флажок
    // отметило правило (цепочка) — «было не отмечено → стало отмечено».
    const r3 = await rule('Payment to language', {
      whenAll: [{ type: 'ticket_field_changed', fieldId: topic.id, from: opt(topic, 'Payment'), to: opt(topic, 'Language') }],
      actions: [{ type: 'add_note', value: 'Payment → Language' }],
    })
    const r4 = await rule('Left payment', {
      whenAny: [{ type: 'ticket_field_changed', fieldId: topic.id, from: opt(topic, 'Payment') }],
      actions: [{ type: 'add_note', value: 'Left Payment' }],
    })
    const r5 = await rule('Checked by rule', {
      whenAll: [{ type: 'ticket_field_changed', fieldId: checked.id, from: 'false', to: 'true' }],
      actions: [{ type: 'add_note', value: 'Checked by rule' }],
    })
    created.rules.push(r1.body?.id, r2.body?.id, r3.body?.id, r4.body?.id, r5.body?.id)
    check('field rules created', [r1, r2, r3, r4, r5].every((r) => r.status === 200), JSON.stringify([r1, r2, r3, r4, r5].map((r) => r.body?.title ?? r.status)))
    check('field event keeps was and now', JSON.stringify(r3.body?.definition?.whenAll?.[0]) === JSON.stringify({
      type: 'ticket_field_changed', minutes: null, fieldId: topic.id, from: opt(topic, 'Payment'), to: opt(topic, 'Language') }), JSON.stringify(r3.body?.definition?.whenAll))
    const badFrom = await rule('Bad was', { whenAll: [{ type: 'ticket_field_changed', fieldId: topic.id, from: opt(subtopic, 'Refund') }], actions: [{ type: 'add_note', value: 'x' }] })
    check('field event: an option of another field rejected', badFrom.status === 400 && /not valid for the field/.test(badFrom.body?.title ?? ''), badFrom.body?.title)
    const anyField = await rule('Any field was', { whenAll: [{ type: 'ticket_field_changed', from: 'none' }], actions: [{ type: 'add_note', value: 'x' }] })
    created.rules.push(anyField.body?.id)
    check('field event without a field: was and now dropped', anyField.status === 200 && anyField.body.definition.whenAll[0].from === null, JSON.stringify(anyField.body?.definition?.whenAll))

    // Карточка тикета
    const v = await visitor()
    const text = `Fields check ${suffix}`
    await say(v, text)
    await sleep(1500)
    const ticket = (await call('GET', '/api/tickets')).body.find((t) => t.lastMessagePreview === text)
    const card = async () => (await call('GET', `/api/tickets/${ticket.id}/fields`)).body ?? []
    const names = (c) => c.map((f) => f.name.replace(` ${suffix}`, '')).join()
    let c = await card()
    check('card: child without parent value, other channel and rules-only fields are hidden', names(c) === 'Topic,Contract,External,For group', names(c))
    check('card: read-only field marked', c.find((f) => f.id === external.id)?.isReadOnly === true)
    const readOnly = await call('PUT', `/api/tickets/${ticket.id}/fields/${external.id}`, { value: 'x' })
    check('agent cannot change a read-only field', readOnly.status === 400, readOnly.body?.title)
    check('card: hidden option not offered', c[0]?.options.map((o) => o.name).join() === 'Payment,Language' && c[0].isRequired)

    const hiddenOption = await call('PUT', `/api/tickets/${ticket.id}/fields/${topic.id}`, { value: opt(topic, 'Bot only') })
    check('agent cannot choose a hidden option', hiddenOption.status === 400, hiddenOption.body?.title)
    const rulesOnly = await call('PUT', `/api/tickets/${ticket.id}/fields/${checked.id}`, { value: 'true' })
    check('agent cannot fill a rules-only field', rulesOnly.status === 400, rulesOnly.body?.title)

    const set = await call('PUT', `/api/tickets/${ticket.id}/fields/${topic.id}`, { value: opt(topic, 'Payment') })
    check('agent sets the topic: the child field appears', set.status === 200 && names(set.body) === 'Topic,Subtopic,Contract,External,For group'
      && set.body[0].value === opt(topic, 'Payment'), names(set.body ?? []))
    await call('PUT', `/api/tickets/${ticket.id}/fields/${contract.id}`, { value: ' 15/2 ' })
    await sleep(2500)
    const details = (await call('GET', `/api/tickets/${ticket.id}`)).body
    check('field event: rule added the note', details.chats.flatMap((ch) => ch.messages).some((m) => m.text === 'Payment topic' && m.visibility === 'Internal'))
    check('field action: rule checked the rules-only field', db(`SELECT text FROM ticket_field_values WHERE ticket_id = '${ticket.id}' AND field_id = '${checked.id}'`) === 'true')
    const notes = async () => (await call('GET', `/api/tickets/${ticket.id}`)).body.chats.flatMap((ch) => ch.messages).filter((m) => m.visibility === 'Internal').map((m) => m.text)
    check('field event was → now: rule change in a chain (unchecked → checked)', (await notes()).includes('Checked by rule'))
    check('field event “was Payment” did not fire on setting Payment', !(await notes()).includes('Left Payment') && !(await notes()).includes('Payment → Language'))
    const unchanged = await call('PUT', `/api/tickets/${ticket.id}/fields/${contract.id}`, { value: '15/2' })
    check('same value: nothing changes', unchanged.status === 200 && unchanged.body.find((f) => f.id === contract.id)?.value === '15/2')

    await say(v, 'One more question')
    await sleep(2500)
    check('field conditions: checked and text contains', (await history(v)).some((m) => m.text === 'Checked reply'))

    // Вариант, выбранный у тикета, при удалении из списка остаётся помеченным удалённым
    await call('PUT', `/api/tickets/${ticket.id}/fields/${topic.id}`, { value: opt(topic, 'Language') })
    await sleep(2500)
    const switched = await notes()
    check('field event was → now: agent changed Payment to Language', switched.includes('Payment → Language') && switched.includes('Left Payment'), switched.join(' | '))
    const fresh = (await call('GET', `/api/settings/ticket-fields/${topic.id}`)).body
    const trimmed = await call('PUT', `/api/settings/ticket-fields/${topic.id}`, { ...fresh, options: fresh.options.filter((o) => o.name !== 'Language') })
    check('used option removed from the list', trimmed.status === 200 && trimmed.body.options.map((o) => o.name).join() === 'Payment,Bot only', JSON.stringify(trimmed.body?.options ?? trimmed.body))
    c = await card()
    check('...but stays on the ticket', c[0]?.value === opt(topic, 'Language') && c[0].options.some((o) => o.name === 'Language'), JSON.stringify(c[0]))
    check('...marked deleted in the DB', db(`SELECT CASE WHEN is_deleted = 1 THEN 'yes' ELSE 'no' END FROM ticket_field_options WHERE id = '${opt(topic, 'Language')}'`) === 'yes')

    const cleared = await call('PUT', `/api/tickets/${ticket.id}/fields/${topic.id}`, { value: null })
    check('cleared topic hides the child field', names(cleared.body ?? []) === 'Topic,Contract,External,For group' && cleared.body[0].value === null, names(cleared.body ?? []))

    const used = await call('DELETE', `/api/settings/ticket-fields/${topic.id}`)
    check('a field used by rules or other fields cannot be deleted', used.status === 409 && /rule “Payment topic”/.test(used.body?.title ?? '') && /field “Subtopic/.test(used.body.title), used.body?.title)
  } finally {
    await cleanup()
    const left = db(`SELECT COUNT(*) FROM ticket_fields WHERE id IN ('${created.fields.join("','")}')`)
    check('created fields deleted with their values', left === '0', left)
  }
  console.log(failed ? `${failed} FAILED` : 'ALL PASSED')
  process.exit(failed ? 1 : 0)
})()
