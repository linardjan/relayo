// Импорт из Usedesk: подключение к тестовой MySQL (docker compose --profile usedesk up -d usedesk-mysql),
// предпросмотр, перенос групп, сотрудников, почты, Telegram, WhatsApp, виджетов, доп. полей, политик SLA и правил. В конце удаляет созданное и подключение.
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
  const rule0 = (p, id) => p.rules.find((r) => r.id === id)
  const links = { groups: '/groups', users: '/users', email: '/email-channels', telegram: '/telegram-bots', whatsApp: '/whatsapp-channels', widgets: '/widgets' }
  // Убрать перенесённое (и оставшееся от прерванного прогона): виджеты — раньше ботов и номеров.
  const cleanup = async () => {
    const p = await preview()
    if (!p?.users) return
    for (const row of (p.rules ?? []).filter((r) => r.importedId)) await rulesApi('DELETE', `/${row.importedId}`)
    // Поля: дочернее нельзя оставить без родителя — удаляем в два прохода.
    for (let pass = 0; pass < 2; pass++)
      for (const row of (p.fields ?? []).filter((r) => r.importedId)) await call('DELETE', `/ticket-fields/${row.importedId}`)
    // Компании — после правил (правило может ставить компанию): удаляет администратор через API.
    for (const row of (p.companies ?? []).filter((r) => r.importedId)) await request('', 'DELETE', `/companies/${row.importedId}`)
    // Политики SLA API только помечает удалёнными (на них ссылаются тикеты): перенесённые проверкой — из БД.
    db('DELETE FROM sla_policies WHERE usedesk_id IS NOT NULL')
    for (const key of ['widgets', 'email', 'telegram', 'whatsApp', 'users', 'groups'])
      for (const row of p[key].filter((r) => r.importedId)) await call('DELETE', `${links[key]}/${row.importedId}`)
    // Пользователей AD API не удаляет (их убирает синхронизация) — тестовых убираем из БД. Id — из tools/usedesk-mock.
    db("DELETE FROM users WHERE usedesk_id IN (101, 102, 103) AND source = 'ActiveDirectory'")
    // Группа «Продажи», заведённая проверкой вручную, если прогон прервался до импорта групп.
    for (const g of (await call('GET', '/groups')).body ?? []) if (g.name === 'Продажи') await call('DELETE', `/groups/${g.id}`)
    // Теги, созданные импортом правил и условий показа полей (tools/usedesk-mock).
    for (const tag of (await call('GET', '/tags')).body ?? []) if (['ru', 'vip'].includes(tag.name)) await call('DELETE', `/tags/${tag.id}`)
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
    const inner = p.email.find((c) => c.id === 15)
    check('preview: internal mailbox is importable disabled, with what to enter', inner && !inner.problem
      && inner.notes.some((n) => /Imported disabled/.test(n)) && inner.notes.some((n) => /internal mailbox/.test(n)), JSON.stringify(inner))
    check('preview: deleted Pact connection shown as deleted', p.whatsApp.length === 2 && !p.whatsApp[0].deleted && p.whatsApp[1].deleted
      && /Deleted in Usedesk/.test(p.whatsApp[1].notes[0]), JSON.stringify(p.whatsApp.map((w) => [w.id, w.deleted, w.notes[0]])))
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
    check('preview: deleted group is imported marked, demo and same-name are not importable',
      !p2.groups[2].problem && p2.groups[2].deleted && p2.groups[2].name === 'Старый отдел (deleted)' && p2.groups[2].notes.some((n) => /Deleted in Usedesk/.test(n))
      && /Demo/.test(p2.groups[3].problem) && /Same name as group #1/.test(p2.groups[4].problem ?? ''),
      p2.groups.map((g) => `${g.name}: ${g.problem}`).join(' | '))
    check('preview: group notes and members', p2.groups[1].details === '2 agents' && p2.groups[1].notes.some((n) => /working hours/.test(n)) && p2.groups[1].notes.some((n) => /personal data/.test(n)),
      `${p2.groups[1].details}: ${p2.groups[1].notes.join(' | ')}`)
    const manual = await call('POST', '/groups', { name: 'Продажи' })
    p2 = await preview()
    check('preview: group with the same name in Relayo will be linked', p2.groups[1].notes.some((n) => /exists in Relayo/.test(n)), p2.groups[1].notes.join(' | '))
    const groups = await call('POST', '/usedesk/import', { kind: 'Groups', ids: [1, 2, 3, 4, 5] })
    check('groups imported with the deleted one, demo/same-name skipped', groups.body?.imported === 3 && groups.body.skipped.map((x) => x.id).join() === '4,5' && groups.body.groupsAssigned === 2,
      JSON.stringify(groups.body))
    const oldGroup = (await call('GET', '/groups')).body.find((g) => g.name === 'Старый отдел (deleted)')
    check('deleted group is marked and not given to agents', oldGroup?.isDeleted === true && oldGroup.memberCount === 0, JSON.stringify(oldGroup))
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
    check('mailbox and internal mailbox imported', mail.body?.imported === 2 && !mail.body.skipped.length, JSON.stringify(mail.body))
    const mailRow = db("SELECT imap_email, imap_host, imap_port, imap_security, smtp_port, smtp_security, quoting, is_enabled, imap_protected_password FROM email_channels WHERE usedesk_channel_id = 10")
    // Выключенным, как боты: до дня переключения ящик читает Usedesk
    check('mailbox settings mapped, imported disabled', /^support@example\.test\|imap\.example\.test\|993\|Ssl\|587\|StartTls\|SendToClient\|(f|false|0)\|/.test(mailRow) && !mailRow.includes('fake-imap-password'), mailRow)
    // Внутренний ящик: адрес есть, серверов и паролей нет — выключен и «не настроен»; включить нельзя, проверку не запустить
    const innerView = (await call('GET', '/email-channels')).body.find((c) => c.imap.email === 'inner@example.test')
    check('internal mailbox: disabled, not configured', innerView && !innerView.isEnabled && !innerView.isConfigured && innerView.imap.host === ''
      && !innerView.imap.hasPassword, JSON.stringify(innerView && { ...innerView, lastCheckMessage: undefined }))
    const enable = await call('PUT', `/email-channels/${innerView?.id}`, { ...innerView, isEnabled: true, imap: { ...innerView?.imap, password: '' }, smtp: { ...innerView?.smtp, password: '' } })
    check('not configured mailbox cannot be enabled', enable.status === 400 && /passwords to enable/.test(enable.body?.title ?? ''), `${enable.status} ${enable.body?.title}`)
    const checkInner = await call('POST', `/email-channels/${innerView?.id}/check`)
    check('not configured mailbox: no connection check', checkInner.status === 400 && /not configured/.test(checkInner.body?.title ?? ''), `${checkInner.status} ${checkInner.body?.title}`)
    const rename = await call('PUT', `/email-channels/${innerView?.id}`, { ...innerView, name: 'Inner renamed', imap: { ...innerView?.imap, password: '' }, smtp: { ...innerView?.smtp, password: '' } })
    check('not configured mailbox can be saved disabled', rename.status === 200 && rename.body.name === 'Inner renamed' && rename.body.lastCheckAt === null, `${rename.status} ${rename.body?.title ?? ''}`)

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

    // Доп. поля — до правил: правила их проверяют и ставят
    const fieldRow = (id) => p.fields.find((f) => f.id === id)
    check('preview: fields of our company in the card order, with the deleted one', p.fields.map((f) => f.id).join() === '55,56,57,58,59'
      && fieldRow(59).deleted && fieldRow(59).name === 'Удалённое поле (deleted)', p.fields.map((f) => `${f.id} ${f.name}`).join())
    check('preview: rules wait for fields', rule0(p, 307).notes.some((n) => /ticket field #55 is not imported yet/.test(n)), rule0(p, 307).notes.join(' | '))
    check('preview: connected list notes', fieldRow(56).notes[0] === 'Shown when “Тематики бота” has a value'
      && !fieldRow(56).notes.some((n) => n.startsWith('Not imported')), fieldRow(56).notes.join(' | '))
    const fieldsImported = await call('POST', '/usedesk/import', { kind: 'Fields', ids: [55, 56, 57, 58, 59] })
    check('fields imported without a site', fieldsImported.body?.imported === 5 && fieldsImported.body.skipped.length === 0, JSON.stringify(fieldsImported.body))
    const fields = Object.fromEntries((await call('GET', '/ticket-fields')).body.filter((f) => f.usedeskId).map((f) => [f.usedeskId, f]))
    check('field 55: list without the deleted option, hidden option kept, required', fields[55]?.type === 'List' && fields[55].isRequired
      && fields[55].options.map((o) => `${o.name}${o.isHidden ? ' (hidden)' : ''}`).join() === 'Выбор языка,Оплата,Только для бота (hidden)', JSON.stringify(fields[55]))
    // Условие на тег переносится: тег «vip» создаётся при импорте.
    const tagId = async (name) => (await call('GET', '/tags')).body.find((t) => t.name === name)?.id
    const vipTag = await tagId('vip')
    check('field 56: child of 55, shown only in the widget channel with the tag', fields[56]?.parentFieldId === fields[55]?.id && !!vipTag
      && JSON.stringify(fields[56].conditions) === JSON.stringify({ all: [{ field: 'channel', operator: 'eq', value: `widget:${widget.id}`, fieldId: null },
        { field: 'tag', operator: 'eq', value: vipTag, fieldId: null }], any: [] }),
      JSON.stringify(fields[56]))
    check('deleted field 59: disabled and hidden', fields[59] && !fields[59].isActive && fields[59].isHidden && fields[59].name === 'Удалённое поле (deleted)',
      JSON.stringify(fields[59]))
    check('fields 57 and 58: read-only text, checkbox for rules only', fields[57]?.type === 'Text' && fields[57].isReadOnly && !fields[55].isReadOnly
      && fields[58]?.type === 'Checkbox' && fields[58].isHidden)
    const fieldsAgain = await call('POST', '/usedesk/import', { kind: 'Fields', ids: [55] })
    check('second field import does not duplicate', fieldsAgain.body?.imported === 0 && /Already imported/.test(fieldsAgain.body.skipped[0]?.reason ?? ''), JSON.stringify(fieldsAgain.body))
    p = await preview()
    const option = (field, usedeskName) => fields[field].options.find((o) => o.name === usedeskName).id

    // Политики SLA — до правил: правила ставят и проверяют политику
    const slaRow = (id) => p.sla.find((x) => x.id === id)
    check('preview: SLA policies of our company, deleted last', p.sla.map((x) => x.id).join() === '1,2,3,4' && slaRow(4).deleted
      && slaRow(4).name === 'Старая (deleted)', p.sla.map((x) => `${x.id} ${x.name}`).join())
    check('preview: SLA details and notes', slaRow(1).details === '8 targets · default'
      && slaRow(2).notes.some((n) => /set twice/.test(n)) && slaRow(2).notes.some((n) => /without a priority/.test(n))
      && slaRow(2).notes.some((n) => /Office hours/.test(n)) && slaRow(2).notes.some((n) => /channel #11/.test(n))
      && slaRow(3).notes.some((n) => /No targets/.test(n)), JSON.stringify(p.sla.map((x) => [x.details, x.notes])))
    check('preview: rules wait for SLA policies', rule0(p, 313).notes.some((n) => /SLA policy #2 is not imported yet/.test(n)), rule0(p, 313).notes.join(' | '))
    const hadDefault = (await call('GET', '/sla')).body.some((x) => x.isDefault)
    const slaImported = await call('POST', '/usedesk/import', { kind: 'Sla', ids: [1, 2, 3, 4] })
    check('SLA policies imported without a site', slaImported.body?.imported === 4 && slaImported.body.skipped.length === 0, JSON.stringify(slaImported.body))
    const policies = Object.fromEntries((await call('GET', '/sla')).body.filter((x) => x.usedeskId).map((x) => [x.usedeskId, x]))
    const target = (x, metric, priority) => x?.targets.find((t) => t.metric === metric && t.priority === priority)?.seconds
    check('SLA 1: targets in seconds, zero target dropped, default if Relayo had none', policies[1]?.targets.length === 8
      && target(policies[1], 'FirstReply', 'Low') === 1200 && target(policies[1], 'Resolution', 'Medium') === 86400
      && target(policies[1], 'NextReply', 'Extreme') === undefined && policies[1].isDefault === !hadDefault, JSON.stringify(policies[1]))
    check('SLA 2: first of two targets, office hours, notes count, by assignee', JSON.stringify(policies[2]?.targets) === JSON.stringify([
      { metric: 'FirstReply', priority: 'Medium', seconds: 60 }, { metric: 'NextReply', priority: 'Medium', seconds: 180 }])
      && policies[2].useWorkingHours && policies[2].countNotes && policies[2].byAssignee && !policies[2].isDefault, JSON.stringify(policies[2]))
    check('SLA 3: disabled; SLA 4: deleted, not listed', policies[3] && !policies[3].isEnabled && !policies[4]
      && db('SELECT is_deleted FROM sla_policies WHERE usedesk_id = 4') === 't', JSON.stringify(policies[3]))
    const slaAgain = await call('POST', '/usedesk/import', { kind: 'Sla', ids: [1] })
    check('second SLA import does not duplicate', slaAgain.body?.imported === 0 && /Already imported/.test(slaAgain.body.skipped[0]?.reason ?? ''), JSON.stringify(slaAgain.body))
    p = await preview()

    // Компании клиентов — до правил: правила ставят компанию клиента
    const companyRow = (id) => p.companies.find((x) => x.id === id)
    check('preview: client companies of our company by name', p.companies.map((x) => x.id).join() === '22,23', p.companies.map((x) => `${x.id} ${x.name}`).join())
    check('preview: company details and notes', companyRow(22).details === '3 clients · VIP · alpha.example, mail.alpha.example'
      && companyRow(22).notes.some((n) => /avatar is not imported/.test(n)), JSON.stringify(companyRow(22)))
    check('preview: rule waits for companies', rule0(p, 317).notes.some((n) => /company #22 is not imported yet/.test(n)), rule0(p, 317).notes.join(' | '))
    const companiesImported = await call('POST', '/usedesk/import', { kind: 'Companies', ids: [22, 23] })
    check('companies imported without a site', companiesImported.body?.imported === 2 && companiesImported.body.skipped.length === 0, JSON.stringify(companiesImported.body))
    p = await preview()
    const alpha = (await request('', 'GET', `/companies/${companyRow(22).importedId}`)).body
    check('company 22: address from PHP serialize, domains, phone, note, VIP', alpha?.country === 'США' && alpha.city === 'New-York' && alpha.address === null
      && alpha.domains.join() === 'alpha.example,mail.alpha.example' && alpha.phone === '+1 555 0100' && alpha.note === 'Ключевой партнёр' && alpha.isVip
      && alpha.usedeskId === 22, JSON.stringify(alpha))
    const beta = (await request('', 'GET', `/companies/${companyRow(23).importedId}`)).body
    check('company 23: empty serialized address', beta && beta.country === null && beta.city === null && beta.address === null && !beta.isVip, JSON.stringify(beta))
    const companiesAgain = await call('POST', '/usedesk/import', { kind: 'Companies', ids: [22] })
    check('second company import does not duplicate', companiesAgain.body?.imported === 0 && /Already imported/.test(companiesAgain.body.skipped[0]?.reason ?? ''), JSON.stringify(companiesAgain.body))

    // Правила — последними: ссылаются на сотрудников, группы, каналы и поля
    const rule = (id) => p.rules.find((r) => r.id === id)
    check('preview: rules of our company in the Usedesk order, deleted last', p.rules.map((r) => r.id).join() === '302,303,301,304,307,308,309,310,311,312,313,314,315,316,317,305'
      && rule(305).deleted && rule(305).name === 'Удалённое (deleted)', p.rules.map((r) => r.id).join())
    check('preview: unsupported parts are listed', rule(312).notes.some((n) => /Action “post_query/.test(n)) && rule(312).notes[0].startsWith('Imported disabled')
      && !rule(302).notes.some((n) => n.startsWith('Not imported')), [...rule(302).notes, ...rule(312).notes].join(' | '))
    check('preview: complete rule has no missing parts', !rule(301).notes.some((n) => n.startsWith('Not imported')) && !rule(303).notes.some((n) => n.startsWith('Not imported')),
      [...rule(301).notes, ...rule(303).notes].join(' | '))
    const before = (await rulesApi('GET', '/')).body.length
    const imported = await call('POST', '/usedesk/import', { kind: 'Rules', ids: [301, 302, 303, 304, 307, 308, 309, 310, 311, 312, 313, 314, 315, 316, 317] })
    check('rules imported without a site', imported.body?.imported === 15 && imported.body.skipped.length === 0, JSON.stringify(imported.body))
    p = await preview()
    const list = (await rulesApi('GET', '/')).body
    const byUsedesk = Object.fromEntries([301, 302, 303, 304].map((id) => [id, list.find((r) => r.id === rule(id).importedId)]))
    check('rules appended in the Usedesk order', list.slice(before).map((r) => r.id).join() === [302, 303, 301, 304, 307, 308, 309, 310, 311, 312, 313, 314, 315, 316, 317].map((id) => rule(id).importedId).join(),
      list.map((r) => r.name).join(' | '))
    check('enabled only when complete and enabled in Usedesk', byUsedesk[301].isEnabled && byUsedesk[302].isEnabled && byUsedesk[303].isEnabled && !byUsedesk[304].isEnabled,
      JSON.stringify(Object.values(byUsedesk).map((r) => [r.name, r.isEnabled])))
    const deletedRule = await call('POST', '/usedesk/import', { kind: 'Rules', ids: [305] })
    const r305 = (await rulesApi('GET', '/')).body.find((r) => r.name === 'Удалённое (deleted)')
    check('deleted rule imported disabled and marked', deletedRule.body?.imported === 1 && r305 && !r305.isEnabled, JSON.stringify(deletedRule.body))
    p = await preview()
    const r301 = (await rulesApi('GET', `/${rule(301).importedId}`)).body
    check('rule 301: channel, any text, reply and status', r301.useWordForms && r301.description === 'Отвечает в чате сайта'
      && JSON.stringify(r301.definition) === JSON.stringify({
        whenAll: [{ type: 'client_message', minutes: null, fieldId: null, from: null, to: null }], whenAny: [],
        whatAll: [{ field: 'channel', operator: 'eq', value: `widget:${widget.id}`, fieldId: null }],
        whatAny: [{ field: 'message_text', operator: 'contains', value: 'оплата', fieldId: null }, { field: 'message_text', operator: 'contains', value: 'платёж', fieldId: null }],
        actions: [{ type: 'send_message', value: 'Здравствуйте!\nПроверим оплату и ответим.', fieldId: null }, { type: 'set_status', value: 'InProgress', fieldId: null }],
      })
      && r301.revisions[0]?.summary === 'Imported from Usedesk (rule #301)', JSON.stringify({ d: r301.definition, rev: r301.revisions }))
    const r303 = (await rulesApi('GET', `/${rule(303).importedId}`)).body
    check('rule 303: timer, group, assign and note', JSON.stringify(r303.definition.whenAll) === JSON.stringify([{ type: 'no_operator_reply', minutes: 15, fieldId: null, from: null, to: null }])
      && r303.definition.whatAll[0]?.value === support && r303.definition.actions.map((a) => a.type).join() === 'assign,add_note'
      && r303.definition.actions[0].value === anna2.id, JSON.stringify(r303.definition))
    const r302 = (await rulesApi('GET', `/${rule(302).importedId}`)).body
    const ruTag = await tagId('ru')
    check('rule 302: field condition and the tag action imported, the tag created', r302.description === null && !!ruTag
      && JSON.stringify(r302.definition.whatAll) === JSON.stringify([{ field: 'ticket_field', operator: 'eq', value: option(55, 'Выбор языка'), fieldId: fields[55].id }])
      && JSON.stringify(r302.definition.actions[0]) === JSON.stringify({ type: 'add_tag', value: ruTag, fieldId: null }),
      JSON.stringify({ d: r302.description, what: r302.definition.whatAll, do: r302.definition.actions }))
    const r307 = (await rulesApi('GET', `/${rule(307).importedId}`)).body
    check('rule 307: field event, condition and action', r307.isEnabled
      && JSON.stringify(r307.definition.whenAll) === JSON.stringify([{ type: 'ticket_field_changed', minutes: null, fieldId: fields[55].id, from: null, to: null }])
      && JSON.stringify(r307.definition.whatAll) === JSON.stringify([{ field: 'ticket_field', operator: 'eq', value: option(55, 'Оплата'), fieldId: fields[55].id }])
      && JSON.stringify(r307.definition.actions[0]) === JSON.stringify({ type: 'set_ticket_field', value: 'true', fieldId: fields[58].id }), JSON.stringify(r307.definition))
    const r308 = (await rulesApi('GET', `/${rule(308).importedId}`)).body
    check('rule 308: client message with a field', r308.isEnabled && r308.definition.whenAll[0]?.type === 'client_message'
      && JSON.stringify(r308.definition.whatAll) === JSON.stringify([{ field: 'ticket_field', operator: 'eq', value: 'true', fieldId: fields[58].id }]), JSON.stringify(r308.definition))
    const r309 = (await rulesApi('GET', `/${rule(309).importedId}`)).body
    check('rule 309: group assignment and subject', r309.isEnabled
      && JSON.stringify(r309.definition.actions) === JSON.stringify([{ type: 'set_group', value: support, fieldId: null }, { type: 'set_subject', value: 'Чат {ticket.number}', fieldId: null }]),
      JSON.stringify(r309.definition.actions))
    const r310 = (await rulesApi('GET', `/${rule(310).importedId}`)).body
    const agentId = (id) => db(`SELECT LOWER(CAST(id AS nvarchar(36))) FROM users WHERE usedesk_id = ${id}`)
    check('rule 310: distribution by group and by agents of the group', r310.isEnabled
      && JSON.stringify(r310.definition.actions.map((a) => [a.type, a.value])) === JSON.stringify([
        ['assign_least_busy', `group:${support}`], ['assign_round_robin', `user:${agentId(101)},user:${agentId(102)}`]]),
      JSON.stringify(r310.definition.actions))
    const r311 = (await rulesApi('GET', `/${rule(311).importedId}`)).body
    const request311 = JSON.parse(r311.definition.actions[0]?.value ?? '{}')
    check('rule 311: HTTP request with Relayo variables, URL masked', r311.isEnabled && r311.definition.actions[0].type === 'http_request'
      && request311.method === 'POST' && request311.url === 'https://script.google.com/***'
      && JSON.stringify(request311.body) === JSON.stringify({ 'Ссылка на обращение': '{ticket.url}', 'ФИО оператора': '{operator.name}' })
      && !JSON.stringify(r311).includes('fake-script-id'), JSON.stringify(request311))
    const r312 = (await rulesApi('GET', `/${rule(312).importedId}`)).body
    check('rule 312: Usedesk API request imported disabled', !r312.isEnabled && /calls the Usedesk API/.test(r312.description ?? '') && !/fake-token/.test(JSON.stringify(r312)),
      r312.description)
    const sla = (id) => policies[id].id
    const r313 = (await rulesApi('GET', `/${rule(313).importedId}`)).body
    check('rule 313: SLA policy condition and action', r313.isEnabled
      && JSON.stringify(r313.definition.whatAll) === JSON.stringify([{ field: 'sla_policy', operator: 'neq', value: sla(2), fieldId: null }])
      && JSON.stringify(r313.definition.actions) === JSON.stringify([{ type: 'set_sla_policy', value: sla(2), fieldId: null }]), JSON.stringify(r313.definition))
    const r314 = (await rulesApi('GET', `/${rule(314).importedId}`)).body
    check('rule 314: 10 minutes before an SLA deadline', r314.isEnabled
      && JSON.stringify(r314.definition.whenAll) === JSON.stringify([{ type: 'sla_due_soon', minutes: 10, fieldId: null, from: null, to: null }])
      && rule(314).notes.some((n) => /calendar minutes/.test(n)), JSON.stringify(r314.definition.whenAll))
    const r315 = (await rulesApi('GET', `/${rule(315).importedId}`)).body
    check('rule 315: an hour after the deadline, policy from JSON', r315.isEnabled
      && JSON.stringify(r315.definition.whenAll) === JSON.stringify([{ type: 'sla_breached', minutes: 60, fieldId: null, from: null, to: null }])
      && r315.definition.whatAll[0]?.value === sla(2) && r315.definition.actions[0]?.value === sla(1), JSON.stringify(r315.definition))
    const r316 = (await rulesApi('GET', `/${rule(316).importedId}`)).body
    check('rule 316: pair that never fires in Usedesk — disabled', !r316.isEnabled && /never fires in Usedesk/.test(r316.description ?? ''), r316.description)
    const r317 = (await rulesApi('GET', `/${rule(317).importedId}`)).body
    check('rule 317: set the client company', r317.isEnabled
      && JSON.stringify(r317.definition.actions) === JSON.stringify([{ type: 'set_company', value: alpha.id, fieldId: null }]), JSON.stringify(r317.definition.actions))
    const usedCompany = await request('', 'DELETE', `/companies/${alpha.id}`)
    check('a company set by rules cannot be deleted', usedCompany.status === 409 && /rule “Клиенты Alpha”/.test(usedCompany.body?.title ?? ''), JSON.stringify(usedCompany.body))
    const usedPolicy = await call('DELETE', `/sla/${sla(2)}`)
    check('an SLA policy used by rules cannot be deleted', usedPolicy.status === 409, `${usedPolicy.status} ${usedPolicy.body?.title ?? ''}`)
    const usedField = await call('DELETE', `/ticket-fields/${fields[55].id}`)
    check('a field used by rules cannot be deleted', usedField.status === 409 && /rule “Бот выбора языка”/.test(usedField.body?.title ?? ''), JSON.stringify(usedField.body))
    const rulesAgain = await call('POST', '/usedesk/import', { kind: 'Rules', ids: [301] })
    check('second rule import does not duplicate', rulesAgain.body?.imported === 0 && /Already imported/.test(rulesAgain.body.skipped[0]?.reason ?? ''), JSON.stringify(rulesAgain.body))
  } finally {
    await cleanup()
    const forget = await call('DELETE', '/usedesk/connection')
    check('connection forgotten', forget.status === 204 && db('SELECT COUNT(*) FROM usedesk_connection') === '0')
    const left = db('SELECT (SELECT COUNT(*) FROM rules WHERE usedesk_id IS NOT NULL) + (SELECT COUNT(*) FROM sla_policies WHERE usedesk_id IS NOT NULL) + (SELECT COUNT(*) FROM client_companies WHERE usedesk_id IS NOT NULL) + (SELECT COUNT(*) FROM ticket_fields WHERE usedesk_id IS NOT NULL) + (SELECT COUNT(*) FROM users WHERE usedesk_id IS NOT NULL) + (SELECT COUNT(*) FROM agent_groups WHERE usedesk_id IS NOT NULL) + (SELECT COUNT(*) FROM widgets WHERE usedesk_channel_id IS NOT NULL) + (SELECT COUNT(*) FROM email_channels WHERE usedesk_channel_id IS NOT NULL) + (SELECT COUNT(*) FROM whatsapp_channels WHERE usedesk_channel_id IS NOT NULL)')
    check('imported data cleaned up', left === '0', left)
  }
  console.log(failed ? `${failed} FAILED` : 'ALL PASSED')
  process.exit(failed ? 1 : 0)
})()
