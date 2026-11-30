// Импорт из Usedesk: подключение к тестовой MySQL (docker compose --profile usedesk up -d usedesk-mysql),
// предпросмотр, перенос групп, сотрудников, почты, Telegram, WhatsApp, виджетов и правил. В конце удаляет созданное и подключение.
const fs = require('fs')
const path = require('path')
const { execFileSync } = require('child_process')
const env = Object.fromEntries(fs.readFileSync(path.join(__dirname, '../..') + '/.env', 'utf8').split('\n')
  .filter((l) => /^[A-Z_]+=/.test(l)).map((l) => { const i = l.indexOf('='); return [l.slice(0, i), l.slice(i + 1).replace(/^"|"$/g, '')] }))
const ADMIN = 'http://localhost:5100'
let failed = 0
const check = (name, ok, extra = '') => { console.log(`${ok ? 'PASS' : 'FAIL'} ${name}${extra ? ' — ' + extra : ''}`); if (!ok) failed++ }
const db = (sql) => execFileSync('node', [path.join(__dirname, 'db.cjs'), sql], { encoding: 'utf8' }).trim()

;(async () => {
  const login = await (await fetch(`${ADMIN}/api/auth/login`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ login: 'admin', password: env.BOOTSTRAP_ADMIN_PASSWORD }) })).json()
  const auth = { authorization: `Bearer ${login.accessToken}`, 'content-type': 'application/json' }
  const request = async (base, method, p, body) => { const r = await fetch(`${ADMIN}/api${base}${p}`, { method, headers: auth, body: body ? JSON.stringify(body) : undefined }); return { status: r.status, body: await r.json().catch(() => null) } }
  const call = (method, p, body) => request('/settings', method, p, body)
  const rulesApi = (method, p, body) => request('/automation/rules', method, p, body)
  const connection = { host: 'localhost', port: Number(env.TEST_USEDESK_MYSQL_PORT), database: 'usedesk', username: 'root', companyId: 7 }
  const siteId = (await call('GET', '/sites')).body[0].id
  const preview = async () => (await call('GET', '/usedesk/preview')).body
  const links = { groups: '/groups', users: '/users', email: '/email-channels', telegram: '/telegram-bots', whatsApp: '/whatsapp-channels', widgets: '/widgets' }
  // Убрать перенесённое (и оставшееся от прерванного прогона): виджеты — раньше ботов и номеров.
  const cleanup = async () => {
    const p = await preview()
    if (!p?.users) return
    for (const row of (p.rules ?? []).filter((r) => r.importedId)) await rulesApi('DELETE', `/${row.importedId}`)
    for (const key of ['widgets', 'email', 'telegram', 'whatsApp', 'users', 'groups'])
      for (const row of p[key].filter((r) => r.importedId)) await call('DELETE', `${links[key]}/${row.importedId}`)
    // Пользователей AD API не удаляет (их убирает синхронизация) — тестовых убираем из БД. Id — из tools/usedesk-mock.
    db("DELETE FROM users WHERE usedesk_id IN (101, 102, 103) AND source = 'ActiveDirectory'")
    // Группа «Продажи», заведённая проверкой вручную, если прогон прервался до импорта групп.
    for (const g of (await call('GET', '/groups')).body ?? []) if (g.name === 'Продажи') await call('DELETE', `/groups/${g.id}`)
  }

  try {
    const bad = await call('PUT', '/usedesk/connection', { ...connection, password: 'wrong-password' })
    check('wrong MySQL password: saved, check failed', bad.status === 200 && bad.body.lastCheckOk === false && /Access denied/i.test(bad.body.lastCheckMessage), bad.body?.lastCheckMessage ?? bad.status)
    const ok = await call('PUT', '/usedesk/connection', { ...connection, password: env.TEST_USEDESK_MYSQL_PASSWORD })
    check('connected, company 7 counted', ok.body?.lastCheckOk === true && /users 5, channels 6, widgets 1/.test(ok.body.lastCheckMessage), ok.body?.lastCheckMessage)
    const got = await call('GET', '/usedesk/connection')
    check('password is not returned', got.body.hasPassword === true && !JSON.stringify(got.body).includes(env.TEST_USEDESK_MYSQL_PASSWORD))
    check('password is encrypted in the DB', !db('SELECT protected_password FROM usedesk_connection').includes(env.TEST_USEDESK_MYSQL_PASSWORD))
    const wrongCompany = await call('PUT', '/usedesk/connection', { ...connection, companyId: 999 })
    check('empty company: check fails', wrongCompany.body?.lastCheckOk === false && /no users and channels/.test(wrongCompany.body.lastCheckMessage), wrongCompany.body?.lastCheckMessage)
    await call('PUT', '/usedesk/connection', connection)

    await cleanup()
    let p = await preview()
    check('preview: only our company', p.users.length === 5 && !p.users.some((u) => u.id === 201) && !p.email.some((c) => c.id === 20), `${p.users.length} users`)
    check('preview: support and bot accounts are not importable', p.users.filter((u) => u.problem).map((u) => u.id).join() === '104,105')
    check('preview: internal mailbox has a problem', /not supported/.test(p.email.find((c) => c.id === 15)?.problem ?? ''))
    check('preview: deleted Pact connection hidden', p.whatsApp.length === 1 && p.whatsApp[0].id === 1)
    check('preview: no token in the response', !JSON.stringify(p).includes('AAAAAAAAAAAAAAAAAAAA') && !JSON.stringify(p).includes('fake-imap-password'))
    check('preview: widget notes', p.widgets[0]?.notes.some((n) => n.includes('VIBER')) && p.widgets[0].notes.some((n) => n.includes('@relayo_fake_bot')), p.widgets[0]?.notes.join(' | '))

    // Сотрудники
    const users = await call('POST', '/usedesk/import', { kind: 'Users', ids: [101, 102, 103, 104] })
    check('users imported, support skipped', users.body?.imported === 3 && users.body.skipped.length === 1 && users.body.skipped[0].id === 104, JSON.stringify(users.body))
    const anna = db("SELECT source, ad_object_guid, alias, is_blocked, login FROM users WHERE usedesk_id = 101")
    check('AD user created by objectGUID with the Usedesk name as alias', /^ActiveDirectory\|3f2504e0-4f89-11d3-9a0c-0305e82c3301\|Анна\|(f|false|0)\|anna\.ivanova@example\.test$/.test(anna), anna)
    const boris = db("SELECT source, is_blocked, password_hash FROM users WHERE usedesk_id = 102")
    check('removed user imported blocked, without a password', /^Local\|(t|true|1)\|$/.test(boris), boris)
    const again = await call('POST', '/usedesk/import', { kind: 'Users', ids: [101] })
    check('second import does not duplicate', again.body?.imported === 0 && /Already imported/.test(again.body.skipped[0]?.reason), JSON.stringify(again.body))

    // Группы — после сотрудников: уже перенесённые сотрудники получают группы при импорте групп
    const agent = async (usedeskId) => (await call('GET', '/users')).body.find((u) => u.id === p2.users.find((r) => r.id === usedeskId)?.importedId)
    let p2 = await preview()
    check('users imported without groups yet', users.body.groupsAssigned === 0 && (await agent(101))?.groupIds.length === 0
      && p2.users.find((u) => u.id === 101).notes.some((n) => /Поддержка, Продажи \(added when the groups are imported\)/.test(n))
      && p2.users.find((u) => u.id === 103).notes.some((n) => /not imported .*: Старый отдел/.test(n)), p2.users.filter((u) => u.id !== 102).map((u) => u.notes.join(' | ')).join(' || '))
    check('preview: groups of our company only', p2.groups.map((g) => g.id).join() === '1,2,3,4,5', p2.groups.map((g) => g.id).join())
    check('preview: deleted, demo and same-name groups are not importable',
      /Deleted/.test(p2.groups[2].problem) && /Demo/.test(p2.groups[3].problem) && /Same name as group #1/.test(p2.groups[4].problem ?? ''),
      p2.groups.map((g) => g.problem).join(' | '))
    check('preview: group notes and members', p2.groups[1].details === '2 agents' && p2.groups[1].notes.some((n) => /working hours/.test(n)) && p2.groups[1].notes.some((n) => /personal data/.test(n)),
      `${p2.groups[1].details}: ${p2.groups[1].notes.join(' | ')}`)
    const manual = await call('POST', '/groups', { name: 'Продажи' })
    p2 = await preview()
    check('preview: group with the same name in Relayo will be linked', p2.groups[1].notes.some((n) => /exists in Relayo/.test(n)), p2.groups[1].notes.join(' | '))
    const groups = await call('POST', '/usedesk/import', { kind: 'Groups', ids: [1, 2, 3, 4, 5] })
    check('groups imported, deleted/demo/same-name skipped', groups.body?.imported === 2 && groups.body.skipped.map((x) => x.id).join() === '3,4,5' && groups.body.groupsAssigned === 2,
      JSON.stringify(groups.body))
    p2 = await preview()
    check('existing group linked, not duplicated', p2.groups[1].importedId === manual.body.id
      && (await call('GET', '/groups')).body.filter((g) => g.name === 'Продажи').length === 1, p2.groups[1].importedId)
    const anna2 = await agent(101), boris2 = await agent(102)
    const support = p2.groups[0].importedId, sales = p2.groups[1].importedId
    check('agents got their Usedesk groups, default from default_group',
      anna2.groupIds.join() === [support, sales].join() && anna2.defaultGroupId === sales && boris2.groupIds.join() === sales && boris2.defaultGroupId === sales,
      JSON.stringify({ anna: [anna2.groupIds, anna2.defaultGroupId], boris: [boris2.groupIds, boris2.defaultGroupId] }))
    const groupsAgain = await call('POST', '/usedesk/import', { kind: 'Groups', ids: [1] })
    check('second group import does not duplicate or reassign', groupsAgain.body?.imported === 0 && groupsAgain.body.groupsAssigned === 0
      && /Already imported/.test(groupsAgain.body.skipped[0]?.reason), JSON.stringify(groupsAgain.body))

    // Каналы
    const noSite = await call('POST', '/usedesk/import', { kind: 'Email', ids: [10] })
    check('channels need a site', noSite.status === 400, String(noSite.status))
    const mail = await call('POST', '/usedesk/import', { kind: 'Email', ids: [10, 15], siteId })
    check('mailbox imported, internal one skipped', mail.body?.imported === 1 && mail.body.skipped[0]?.id === 15, JSON.stringify(mail.body))
    const mailRow = db("SELECT imap_email, imap_host, imap_port, imap_security, smtp_port, smtp_security, quoting, imap_protected_password FROM email_channels WHERE usedesk_channel_id = 10")
    check('mailbox settings mapped', mailRow.startsWith('support@example.test|imap.example.test|993|Ssl|587|StartTls|SendToClient|') && !mailRow.includes('fake-imap-password'), mailRow)

    const tg = await call('POST', '/usedesk/import', { kind: 'Telegram', ids: [1], siteId })
    // Токен фейковый: Telegram его отклоняет (или недоступен) — бот не создаётся, вебхук не трогается.
    check('fake bot token is rejected', tg.body?.imported === 0 && /Telegram/.test(tg.body.skipped[0]?.reason ?? ''), JSON.stringify(tg.body))

    const wa = await call('POST', '/usedesk/import', { kind: 'WhatsApp', ids: [1], siteId })
    const waRow = db("SELECT mode, phone_number, is_connected FROM whatsapp_channels WHERE usedesk_channel_id = 13")
    check('WhatsApp number created for a QR connection', wa.body?.imported === 1 && /^Gateway\|\|(f|false|0)$/.test(waRow), `${JSON.stringify(wa.body)} ${waRow}`)

    const widgets = await call('POST', '/usedesk/import', { kind: 'Widgets', ids: [1], siteId, identificationMode: 'Direct' })
    check('widget imported', widgets.body?.imported === 1, JSON.stringify(widgets.body))
    p = await preview()
    const widget = (await call('GET', '/widgets')).body.find((w) => w.widget.id === p.widgets[0].importedId)?.widget
    check('widget settings mapped', widget && widget.position === 'Left' && widget.defaultLocale === 'ru' && widget.identificationMode === 'Direct'
      && widget.title === 'Напишите нам' && widget.options.tooltipText === 'Нужна помощь?' && widget.publishedVersion === null
      && widget.options.items.map((i) => i.type).join() === 'Chat,Link', JSON.stringify(widget && { ...widget, options: { items: widget.options.items, tooltipText: widget.options.tooltipText } }))
    check('preview shows what is imported', p.users.filter((u) => u.importedId).length === 3 && p.email.find((c) => c.id === 10)?.importedId
      && p.whatsApp[0].importedId && p.widgets[0].importedId && !p.telegram[0].importedId)

    // Правила — последними: ссылаются на сотрудников, группы и каналы
    const rule = (id) => p.rules.find((r) => r.id === id)
    check('preview: rules of our company in the Usedesk order, deleted hidden', p.rules.map((r) => r.id).join() === '302,303,301,304', p.rules.map((r) => r.id).join())
    check('preview: unsupported parts are listed', rule(302).notes.some((n) => /^Not imported — Condition “ticket_field__55.*custom fields/.test(n))
      && rule(302).notes.some((n) => /Action “add_tags.*tags/.test(n)) && rule(302).notes[0].startsWith('Imported disabled'), rule(302).notes.join(' | '))
    check('preview: complete rule has no missing parts', !rule(301).notes.some((n) => n.startsWith('Not imported')) && !rule(303).notes.some((n) => n.startsWith('Not imported')),
      [...rule(301).notes, ...rule(303).notes].join(' | '))
    const before = (await rulesApi('GET', '/')).body.length
    const imported = await call('POST', '/usedesk/import', { kind: 'Rules', ids: [301, 302, 303, 304] })
    check('rules imported without a site', imported.body?.imported === 4 && imported.body.skipped.length === 0, JSON.stringify(imported.body))
    p = await preview()
    const list = (await rulesApi('GET', '/')).body
    const byUsedesk = Object.fromEntries([301, 302, 303, 304].map((id) => [id, list.find((r) => r.id === rule(id).importedId)]))
    check('rules appended in the Usedesk order', list.slice(before).map((r) => r.id).join() === [302, 303, 301, 304].map((id) => rule(id).importedId).join(),
      list.map((r) => r.name).join(' | '))
    check('enabled only when complete and enabled in Usedesk', byUsedesk[301].isEnabled && !byUsedesk[302].isEnabled && byUsedesk[303].isEnabled && !byUsedesk[304].isEnabled,
      JSON.stringify(Object.values(byUsedesk).map((r) => [r.name, r.isEnabled])))
    const r301 = (await rulesApi('GET', `/${rule(301).importedId}`)).body
    check('rule 301: channel, any text, reply and status', r301.useWordForms && r301.description === 'Отвечает в чате сайта'
      && JSON.stringify(r301.definition) === JSON.stringify({
        whenAll: [{ type: 'client_message', minutes: null }], whenAny: [],
        whatAll: [{ field: 'channel', operator: 'eq', value: `widget:${widget.id}` }],
        whatAny: [{ field: 'message_text', operator: 'contains', value: 'оплата' }, { field: 'message_text', operator: 'contains', value: 'платёж' }],
        actions: [{ type: 'send_message', value: 'Здравствуйте!\nПроверим оплату и ответим.' }, { type: 'set_status', value: 'InProgress' }],
      })
      && r301.revisions[0]?.summary === 'Imported from Usedesk (rule #301)', JSON.stringify({ d: r301.definition, rev: r301.revisions }))
    const r303 = (await rulesApi('GET', `/${rule(303).importedId}`)).body
    check('rule 303: timer, group, assign and note', JSON.stringify(r303.definition.whenAll) === JSON.stringify([{ type: 'no_operator_reply', minutes: 15 }])
      && r303.definition.whatAll[0]?.value === support && r303.definition.actions.map((a) => a.type).join() === 'assign,add_note'
      && r303.definition.actions[0].value === anna2.id, JSON.stringify(r303.definition))
    const r302 = (await rulesApi('GET', `/${rule(302).importedId}`)).body
    check('rule 302: what was not imported is in the description', /Not imported from Usedesk:\n- Condition “ticket_field__55/.test(r302.description ?? ''), r302.description)
    const rulesAgain = await call('POST', '/usedesk/import', { kind: 'Rules', ids: [301] })
    check('second rule import does not duplicate', rulesAgain.body?.imported === 0 && /Already imported/.test(rulesAgain.body.skipped[0]?.reason ?? ''), JSON.stringify(rulesAgain.body))
  } finally {
    await cleanup()
    const forget = await call('DELETE', '/usedesk/connection')
    check('connection forgotten', forget.status === 204 && db('SELECT COUNT(*) FROM usedesk_connection') === '0')
    const left = db('SELECT (SELECT COUNT(*) FROM rules WHERE usedesk_id IS NOT NULL) + (SELECT COUNT(*) FROM users WHERE usedesk_id IS NOT NULL) + (SELECT COUNT(*) FROM agent_groups WHERE usedesk_id IS NOT NULL) + (SELECT COUNT(*) FROM widgets WHERE usedesk_channel_id IS NOT NULL) + (SELECT COUNT(*) FROM email_channels WHERE usedesk_channel_id IS NOT NULL) + (SELECT COUNT(*) FROM whatsapp_channels WHERE usedesk_channel_id IS NOT NULL)')
    check('imported data cleaned up', left === '0', left)
  }
  console.log(failed ? `${failed} FAILED` : 'ALL PASSED')
  process.exit(failed ? 1 : 0)
})()
