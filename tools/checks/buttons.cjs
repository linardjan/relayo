// Кнопки в ответах правил (меню бота, как {{button:…}} в Usedesk): виджет получает текст без разметки и кнопки,
// нажатие — сообщение с текстом кнопки, на него срабатывает следующее правило; сотрудник видит кнопки в переписке.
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
  const token = (await (await fetch(`${PUB}/api/widget/${W}/session`, { method: 'POST', headers: H })).json()).visitorToken
  const say = (text) => fetch(`${PUB}/api/widget/${W}/messages`, { method: 'POST', headers: { ...H, 'x-relayo-visitor': token }, body: JSON.stringify({ text, clientMessageId: 'b' + Math.random() }) })
  const history = async () => (await (await fetch(`${PUB}/api/widget/${W}/messages`, { headers: { ...H, 'x-relayo-visitor': token } })).json())
  const menu = `Main menu ${run}`
  const rules = []

  try {
    rules.push(await rule('Menu', {
      whenAll: [{ type: 'client_message' }], whatAll: [{ field: 'message_text', operator: 'contains', value: `menu-${run}` }],
      actions: [{ type: 'send_message', value: `Choose the next step:\n{{button:${menu};;blank}}\n{{button:Site;https://example.com;blank}}` }],
    }))
    rules.push(await rule('Menu item', {
      whenAll: [{ type: 'client_message' }], whatAll: [{ field: 'message_text', operator: 'eq', value: menu }],
      actions: [{ type: 'send_message', value: `main-${run}` }],
    }))
    check('rules with buttons saved', rules.every((r) => r.status === 200), rules.map((r) => r.status + ' ' + (r.body?.title ?? '')).join(','))

    // 1. Ответ с кнопками: текст без разметки, кнопки отдельно (история виджета через Public и gRPC)
    await say(`Show menu-${run}`)
    const reply = await until(async () => (await history()).find((m) => m.author === 'operator' && m.buttons?.length))
    check('widget gets the text without button markup', reply?.text === 'Choose the next step:', JSON.stringify(reply?.text))
    check('widget gets the buttons', JSON.stringify(reply?.buttons) === JSON.stringify([{ text: menu, url: null }, { text: 'Site', url: 'https://example.com/' }]),
      JSON.stringify(reply?.buttons))

    // 2. Нажатие = сообщение с текстом кнопки: срабатывает правило пункта меню
    await say(menu)
    check('button press starts the next rule', !!(await until(async () => (await history()).some((m) => m.text === `main-${run}`))))

    // 3. Сотрудник видит кнопки в переписке
    const ticket = (await call('GET', '/api/tickets')).body.find((t) => t.lastMessagePreview === `main-${run}` || t.lastMessagePreview === menu)
    const details = ticket && (await call('GET', `/api/tickets/${ticket.id}`)).body
    const seen = details?.chats.flatMap((c) => c.messages).find((m) => m.buttons?.length)
    check('agent sees the buttons', seen?.automated && seen.buttons.length === 2 && seen.text === 'Choose the next step:', JSON.stringify(seen?.buttons))
    if (ticket) await call('POST', `/api/tickets/${ticket.id}/close`)
  } finally {
    for (const r of rules) if (r.body?.id) await call('DELETE', `/api/automation/rules/${r.body.id}`)
  }
  console.log(failed ? `${failed} FAILED` : 'ALL PASSED')
  process.exit(failed ? 1 : 0)
})().catch((e) => { console.error(e); process.exit(1) })
