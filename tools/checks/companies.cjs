// Компании клиентов: форма (проверка ввода, домены), клиент в компании, запросы компании и карточка в списке, фильтр
// клиентов, правило «изменить компанию клиента», аватар в S3, удаление (не из правил; клиенты остаются без компании).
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
// Картинка 1×1 PNG
const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==', 'base64')

;(async () => {
  const login = await (await fetch(`${ADMIN}/api/auth/login`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ login: 'admin', password: env.BOOTSTRAP_ADMIN_PASSWORD }) })).json()
  const auth = { authorization: `Bearer ${login.accessToken}` }
  const call = async (method, p, body) => {
    const r = await fetch(`${ADMIN}${p}`, { method, headers: { ...auth, 'content-type': 'application/json' }, body: body ? JSON.stringify(body) : undefined })
    return { status: r.status, body: r.status === 204 ? null : await r.json().catch(() => null) }
  }
  const companies = []
  const rules = []
  try {
    await call('PUT', '/api/me/alias', { alias: 'Anna' })
    const input = { name: `Alpha ${run}`, domains: ['@Alpha-run.example', 'mail.alpha-run.example', 'alpha-run.example'], phone: '+1 555 0100',
      country: 'США', city: 'New-York', address: null, note: 'Key partner', isVip: true }
    check('empty name rejected', (await call('POST', '/api/companies', { ...input, name: ' ' })).status === 400)
    const badDomain = await call('POST', '/api/companies', { ...input, domains: ['not a domain'] })
    check('bad domain rejected', badDomain.status === 400 && /not a domain/.test(badDomain.body?.title ?? ''), badDomain.body?.title)
    const created = await call('POST', '/api/companies', input)
    const company = created.body
    if (company?.id) companies.push(company.id)
    check('company created, domains normalized', created.status === 200 && company.domains.join() === 'alpha-run.example,mail.alpha-run.example'
      && company.country === 'США' && company.isVip && company.clientCount === 0, JSON.stringify(company))
    const other = (await call('POST', '/api/companies', { ...input, name: `Beta ${run}`, domains: [], isVip: false })).body
    if (other?.id) companies.push(other.id)

    // Клиент с запросом → в компанию (карточка клиента)
    const say = async (text) => {
      const token = (await (await fetch(`${PUB}/api/widget/${W}/session`, { method: 'POST', headers: H })).json()).visitorToken
      await fetch(`${PUB}/api/widget/${W}/messages`, { method: 'POST', headers: { ...H, 'x-relayo-visitor': token }, body: JSON.stringify({ text, clientMessageId: 'c' + Math.random() }) })
      return until(async () => (await call('GET', '/api/tickets')).body.find((t) => t.lastMessagePreview === text))
    }
    const ticket = await say(`Company question ${run}`)
    const profile = { name: null, locale: null, position: null, note: null, isVip: false, isSpammer: false }
    check('unknown company rejected for a client', (await call('PUT', `/api/clients/${ticket.clientId}`, { ...profile, companyId: '00000000-0000-0000-0000-000000000001' })).status === 404)
    const linked = await call('PUT', `/api/clients/${ticket.clientId}`, { ...profile, companyId: company.id })
    check('client put into the company', linked.status === 200 && linked.body.client.companyId === company.id && linked.body.client.companyName === company.name,
      JSON.stringify(linked.body?.client))

    const tickets = (await call('GET', `/api/tickets/search?companyId=${company.id}`)).body
    check('company requests: tickets of its clients', tickets.total === 1 && tickets.items[0].id === ticket.id, JSON.stringify(tickets))
    check('other company has no requests', (await call('GET', `/api/tickets/search?companyId=${other.id}`)).body.total === 0)
    const card = (await call('GET', `/api/companies?search=${encodeURIComponent(`Alpha ${run}`)}`)).body
    check('list card: last requests and clients', card.total === 1 && card.items[0].tickets[0]?.id === ticket.id
      && card.items[0].clients[0]?.id === ticket.clientId && card.items[0].company.clientCount === 1 && card.items[0].company.ticketCount === 1,
      JSON.stringify(card.items[0]))
    const clients = (await call('GET', `/api/clients?companyId=${company.id}&anonymous=true`)).body
    check('clients filtered by company', clients.total === 1 && clients.items[0].id === ticket.clientId, JSON.stringify(clients.total))
    check('company choices', (await call('GET', '/api/companies/choices')).body.some((c) => c.id === company.id))

    // Правило: кодовое слово → компания Beta; «none» — без компании
    const rule = await call('POST', '/api/automation/rules', {
      name: `Set company ${run}`, description: null, isEnabled: true, isManual: false, useWordForms: false, ignoreHtml: true, stopProcessing: false,
      definition: { whenAll: [{ type: 'client_message' }], whenAny: [], whatAll: [{ field: 'message_text', operator: 'contains', value: `beta-${run}` }], whatAny: [],
        actions: [{ type: 'set_company', value: other.id }] },
    })
    if (rule.body?.id) rules.push(rule.body.id)
    check('rule with set_company saved', rule.status === 200, rule.body?.title)
    check('rule: unknown company rejected', (await call('POST', '/api/automation/rules', {
      name: `Bad company ${run}`, description: null, isEnabled: true, isManual: false, useWordForms: false, ignoreHtml: true, stopProcessing: false,
      definition: { whenAll: [{ type: 'client_message' }], whenAny: [], whatAll: [], whatAny: [], actions: [{ type: 'set_company', value: 'x' }] },
    })).status === 400)
    const second = await say(`Moving beta-${run}`)
    const moved = await until(async () => (await call('GET', `/api/clients/${second.clientId}`)).body.client.companyId === other.id)
    check('rule set the client company', !!moved)
    const blocked = await call('DELETE', `/api/companies/${other.id}`)
    check('company set by a rule cannot be deleted', blocked.status === 409 && new RegExp(`Set company ${run}`).test(blocked.body?.title ?? ''), JSON.stringify(blocked.body))

    // Аватар (S3)
    const form = new FormData()
    form.append('file', new Blob([PNG], { type: 'image/png' }), 'a.png')
    const avatar = await fetch(`${ADMIN}/api/companies/${company.id}/avatar`, { method: 'POST', headers: auth, body: form })
    const withAvatar = await avatar.json().catch(() => null)
    check('avatar uploaded', avatar.status === 200 && /^http/.test(withAvatar?.avatarUrl ?? ''), `${avatar.status} ${withAvatar?.title ?? ''}`)
    const noAvatar = await call('DELETE', `/api/companies/${company.id}/avatar`)
    check('avatar removed', noAvatar.status === 200 && noAvatar.body.avatarUrl === null)

    // Правка и удаление: клиенты остаются без компании
    const updated = await call('PUT', `/api/companies/${company.id}`, { ...input, name: `Alpha ${run} Ltd`, domains: [], country: null })
    check('company updated', updated.status === 200 && updated.body.name === `Alpha ${run} Ltd` && updated.body.domains.length === 0 && updated.body.country === null)
    const removed = await call('DELETE', `/api/companies/${company.id}`)
    check('company deleted', removed.status === 204, String(removed.status))
    companies.splice(companies.indexOf(company.id), 1)
    const orphan = (await call('GET', `/api/clients/${ticket.clientId}`)).body.client
    check('its clients stay without a company', orphan.companyId === null && orphan.companyName === null)
    check('deleted company not found', (await call('GET', `/api/companies/${company.id}`)).status === 404)
  } finally {
    for (const id of rules) await call('DELETE', `/api/automation/rules/${id}`)
    for (const id of companies) await call('DELETE', `/api/companies/${id}`)
    const left = (await sql(`SELECT COUNT(*) FROM client_companies WHERE name LIKE '%${run}%'`)).trim()
    check('companies of this run cleaned up', left === '0', left)
    await close()
  }
  console.log(failed ? `${failed} FAILED` : 'ALL PASSED')
  process.exit(failed ? 1 : 0)
})().catch(async (e) => { console.error(e); await close(); process.exit(1) })
