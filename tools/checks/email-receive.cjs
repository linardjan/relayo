// Приём писем в тикеты (тестовый почтовый сервер: docker compose --profile mail up -d mail; EMAIL_POLL_SECONDS=5 в .env).
// Письма до включения канала не забираются; новое письмо — новый тикет с темой; ответ (In-Reply-To, «[#номер]» в теме) — в тот
// же тикет; ответ на закрытый — новый тикет; «Fwd:» — новый тикет (настройка канала); повтор Message-ID — без дубля; цитата
// убирается; вложение, HTML и копия (CC) сохраняются; правило с условием на почтовый канал; ответ оператора письмом
// (кому, копия, тема с [#номер], цепочка, цитата) и ответ клиента на него — в тот же тикет; автоответ правила письмом
// (Auto-Submitted) и молчание на письмо автоответчика; выключенный канал писем не берёт. Около 2 минут.
const net = require('net')
const { sql, close, env } = require('./db.cjs')
const ADMIN = 'http://localhost:5100'
const run = Date.now() % 100000
const MAILBOX = 'support@relayo.test'
const SMTP_PORT = Number(env.TEST_MAIL_SMTP_PORT || 3025)
const IMAP_PORT = Number(env.TEST_MAIL_IMAP_PORT || 3143)
const MAIL_API = `http://localhost:${env.TEST_MAIL_API_PORT || 8083}/api`
/** Письма адресата в тестовом сервере (REST API GreenMail): исходный текст, quoted-printable раскодирован. */
const inbox = async (address) => {
  // Адресата, которому ещё не писали, API не знает и отвечает ошибкой, а не пустым списком.
  const list = await (await fetch(`${MAIL_API}/user/${encodeURIComponent(address)}/messages/`)).json().catch(() => [])
  return (Array.isArray(list) ? list : []).map((m) => ({ ...m, raw: decodeQp(m.mimeMessage) }))
}
const decodeQp = (raw) => Buffer.from(raw.replace(/=\r\n/g, '').replace(/=([0-9A-F]{2})/g, (_, h) => String.fromCharCode(parseInt(h, 16))), 'latin1').toString('utf8')
let failed = 0
const check = (name, ok, extra = '') => { console.log(`${ok ? 'PASS' : 'FAIL'} ${name}${extra ? ' — ' + extra : ''}`); if (!ok) failed++ }
const sleep = (ms) => new Promise((r) => setTimeout(r, ms))
const until = async (fn, ms = 30000) => { const end = Date.now() + ms; while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(500) } return null }

/** Письмо в тестовый ящик по SMTP (без внешних библиотек). */
function send({ from, fromName, subject, text, html, messageId, inReplyTo, cc, attachment, headers: extra = [] }) {
  const boundary = `b${run}${Math.random().toString(16).slice(2)}`
  const headers = [
    `From: ${fromName ? `"${fromName}" ` : ''}<${from}>`, `To: <${MAILBOX}>`, ...(cc ? [`Cc: <${cc}>`] : []),
    `Subject: =?UTF-8?B?${Buffer.from(subject).toString('base64')}?=`, `Message-ID: <${messageId}>`,
    ...(inReplyTo ? [`In-Reply-To: <${inReplyTo}>`, `References: <${inReplyTo}>`] : []),
    `Date: ${new Date().toUTCString()}`, 'MIME-Version: 1.0', `Content-Type: multipart/mixed; boundary="${boundary}"`, ...extra,
  ]
  const parts = [
    [`Content-Type: multipart/alternative; boundary="${boundary}a"`, '', `--${boundary}a`, 'Content-Type: text/plain; charset=utf-8',
      'Content-Transfer-Encoding: base64', '', Buffer.from(text).toString('base64'),
      ...(html ? [`--${boundary}a`, 'Content-Type: text/html; charset=utf-8', 'Content-Transfer-Encoding: base64', '', Buffer.from(html).toString('base64')] : []),
      `--${boundary}a--`].join('\r\n'),
    ...(attachment ? [[`Content-Type: text/plain; name="${attachment.name}"`, `Content-Disposition: attachment; filename="${attachment.name}"`,
      'Content-Transfer-Encoding: base64', '', Buffer.from(attachment.content).toString('base64')].join('\r\n')] : []),
  ]
  const body = [...headers, '', ...parts.flatMap((p) => [`--${boundary}`, p]), `--${boundary}--`, ''].join('\r\n')
  const commands = ['EHLO relayo.test', `MAIL FROM:<${from}>`, `RCPT TO:<${MAILBOX}>`, 'DATA', `${body.replace(/\r\n\./g, '\r\n..')}\r\n.`, 'QUIT']
  return new Promise((resolve, reject) => {
    const socket = net.connect(SMTP_PORT, '127.0.0.1')
    let step = -1
    let buffer = ''
    socket.on('data', (data) => {
      buffer += data.toString()
      // Ответ сервера может прийти кусками: обрабатываем целые строки; ответ закончен строкой «код пробел».
      while (buffer.includes('\r\n')) {
        const line = buffer.slice(0, buffer.indexOf('\r\n'))
        buffer = buffer.slice(buffer.indexOf('\r\n') + 2)
        if (line[3] === '-') continue
        if (/^[45]/.test(line)) return reject(new Error(`SMTP: ${line}`))
        step++
        if (step < commands.length) socket.write(commands[step] + '\r\n')
        else socket.end()
      }
    })
    socket.on('end', resolve)
    socket.on('error', reject)
  })
}

;(async () => {
  const login = await (await fetch(`${ADMIN}/api/auth/login`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ login: 'admin', password: env.BOOTSTRAP_ADMIN_PASSWORD }) })).json()
  const auth = { authorization: `Bearer ${login.accessToken}`, 'content-type': 'application/json' }
  const call = async (method, p, body) => {
    const r = await fetch(`${ADMIN}${p}`, { method, headers: auth, body: body ? JSON.stringify(body) : undefined })
    return { status: r.status, body: r.status === 204 ? null : await r.json().catch(() => null) }
  }
  const client = (n) => `client${n}-${run}@example.test`
  const id = (n) => `m${n}-${run}@example.test`
  const detailsByText = async (text) => until(async () => {
    for (const t of (await call('GET', `/api/tickets/search?search=${encodeURIComponent(text)}&pageSize=10`)).body.items) {
      const d = (await call('GET', `/api/tickets/${t.id}`)).body
      if (d.chats.some((c) => c.messages.some((m) => m.text.includes(text)))) return d
    }
    return null
  })
  let channelId
  const rules = []
  try {
    // Письмо до подключения канала — не забирается
    await send({ from: client(0), subject: `Before ${run}`, text: `Old email ${run}`, messageId: id(0) })
    const siteId = (await call('GET', '/api/settings/sites')).body[0].id
    const server = (port) => ({ email: MAILBOX, host: '127.0.0.1', port, security: 'None', username: null, password: env.TEST_MAIL_PASSWORD || 'mail-test-password' })
    const created = await call('POST', '/api/settings/email-channels', { name: `Mail ${run}`, siteId, isEnabled: true, forwardCreatesTicket: true,
      quoting: 'SendToClient', imap: server(IMAP_PORT), smtp: server(SMTP_PORT) })
    channelId = created.body?.id
    check('email channel created', created.status === 200, `${created.status} ${created.body?.title ?? ''}`)
    const channelView = async () => (await call('GET', '/api/settings/email-channels')).body.find((c) => c.id === channelId)
    const polled = await until(async () => (await channelView())?.lastPollAt)
    const channel = await channelView()
    check('mailbox read, no error', !!polled && channel.lastPollError === null, channel.lastPollError)

    // Правило: письмо на этот ящик → заметка (ключ канала email:<id>)
    const rule = await call('POST', '/api/automation/rules', { name: `Mail rule ${run}`, description: null, isEnabled: true, isManual: false, useWordForms: false,
      ignoreHtml: true, stopProcessing: false, definition: { whenAll: [{ type: 'client_message' }], whenAny: [],
        whatAll: [{ field: 'channel', operator: 'eq', value: `email:${channelId}` }], whatAny: [], actions: [{ type: 'add_note', value: `mail-rule-${run}` }] } })
    if (rule.body?.id) rules.push(rule.body.id)
    const auto = await call('POST', '/api/automation/rules', { name: `Mail autoreply ${run}`, description: null, isEnabled: true, isManual: false,
      useWordForms: false, ignoreHtml: true, stopProcessing: false, definition: { whenAll: [{ type: 'client_message' }], whenAny: [],
        whatAll: [{ field: 'message_text', operator: 'contains', value: `autoreply-${run}` }], whatAny: [], actions: [{ type: 'send_message', value: `We got it ${run}` }] } })
    if (auto.body?.id) rules.push(auto.body.id)
    await call('PUT', '/api/me/alias', { alias: 'Anna' })

    // 1. Новое письмо: тикет с темой, клиент, вложение, HTML, CC, цитата убрана
    await send({ from: client(1), fromName: 'Анна Клиент', subject: `Заказ ${run}`, messageId: id(1), cc: `boss-${run}@example.test`,
      text: `Где мой заказ ${run}?\n\nOn Mon, 1 Dec 2026 at 10:00, Support <${MAILBOX}> wrote:\n> Старая переписка`,
      html: `<p>Где мой заказ ${run}?</p>`, attachment: { name: 'order.txt', content: 'order 42' } })
    const first = await detailsByText(`Где мой заказ ${run}`)
    const msg = first?.chats[0].messages.find((m) => m.author === 'Client')
    check('new email → new ticket with the subject', first?.ticket.subject === `Заказ ${run}` && first.ticket.lastClientChannel === 'Email', JSON.stringify(first?.ticket?.subject))
    check('client named after the sender', /Анна Клиент/.test(first?.ticket.clientLabel ?? ''), first?.ticket.clientLabel)
    check('quoted reply removed', msg && !msg.text.includes('Старая переписка') && msg.text.includes(`Где мой заказ ${run}`), msg?.text)
    check('attachment saved', msg?.attachments?.some((a) => a.fileName === 'order.txt'), JSON.stringify(msg?.attachments))
    const stored = (await sql(`SELECT cc, CASE WHEN html IS NULL THEN 'no' ELSE 'yes' END, direction FROM email_messages WHERE ticket_id = '${first?.ticket.id}'`)).trim()
    check('email headers stored: CC, HTML', stored.startsWith(`boss-${run}@example.test|yes|Incoming`), stored)
    check('rule with the email channel condition ran', !!(await until(async () =>
      (await call('GET', `/api/tickets/${first.ticket.id}`)).body.chats.flatMap((c) => c.messages).some((m) => m.text === `mail-rule-${run}`), 15000)))
    // Ответ оператора письмом: клиенту, копия — остальным адресатам, тема с номером, цепочка, цитата, псевдоним
    const reply = await call('POST', `/api/tickets/${first.ticket.id}/messages`, { chatId: first.chats[0].id, text: `Operator reply ${run}` })
    check('operator reply accepted', reply.status === 200, `${reply.status} ${reply.body?.title ?? ''}`)
    const sent = await until(async () => (await inbox(client(1))).find((m) => m.raw.includes(`Operator reply ${run}`)), 30000)
    const raw = sent?.raw ?? ''
    check('reply delivered to the client', !!sent, client(1))
    check('reply: subject with the ticket number', new RegExp(`\\[#${first.ticket.number}\\]`).test(sent?.subject ?? ''), sent?.subject)
    check('reply: from the mailbox with the alias, CC kept', /^From: "?Anna"? <support@relayo\.test>/m.test(raw) && new RegExp(`^Cc: .*boss-${run}@example\\.test`, 'm').test(raw), raw.match(/^(From|Cc):.*$/gim)?.join(' | '))
    check('reply: In-Reply-To the client email', new RegExp(`^In-Reply-To: <${id(1)}>`, 'im').test(raw), raw.match(/^In-Reply-To:.*$/im)?.[0])
    // Текстовая часть бывает в base64 — цитату проверяем по HTML-части.
    check('reply: quote of the client email', raw.includes('<blockquote') && raw.includes(`${client(1)}&gt;:`) && raw.includes(`Где мой заказ ${run}?`), raw.match(/<blockquote.{0,120}/)?.[0])
    check('reply: not marked automatic', !/^Auto-Submitted:/im.test(raw))
    const ourId = raw.match(/^Message-ID: <([^>]+)>/im)?.[1]
    check('reply has its own Message-ID', /^relayo\./.test(ourId ?? ''), ourId)
    await send({ from: client(1), subject: sent?.subject ?? 'Re', text: `Клиент ответил на письмо ${run}`, messageId: id(10), inReplyTo: ourId })
    const onOurs = await detailsByText(`Клиент ответил на письмо ${run}`)
    check('client reply to our email → same ticket', onOurs?.ticket.id === first.ticket.id, onOurs?.ticket.number)

    // 2. Ответ клиента: по In-Reply-To и по «[#номер]» в теме — тот же тикет
    await send({ from: client(1), subject: `Re: Заказ ${run}`, text: `Ответ по заголовку ${run}`, messageId: id(2), inReplyTo: id(1) })
    const threaded = await detailsByText(`Ответ по заголовку ${run}`)
    check('reply (In-Reply-To) → same ticket', threaded?.ticket.id === first.ticket.id, threaded?.ticket.number)
    await send({ from: client(1), subject: `Re: [#${first.ticket.number}] Заказ ${run}`, text: `Ответ по номеру ${run}`, messageId: id(3) })
    const byNumber = await detailsByText(`Ответ по номеру ${run}`)
    check('reply with [#number] in the subject → same ticket', byNumber?.ticket.id === first.ticket.id, byNumber?.ticket.number)

    // 3. Повтор того же письма (тот же Message-ID) — без дубля
    await send({ from: client(1), subject: `Re: Заказ ${run}`, text: `Ответ по заголовку ${run}`, messageId: id(2), inReplyTo: id(1) })
    await sleep(8000)
    const count = (await call('GET', `/api/tickets/${first.ticket.id}`)).body.chats[0].messages.filter((m) => m.text.includes(`Ответ по заголовку ${run}`)).length
    check('same Message-ID again: no duplicate', count === 1, String(count))

    // 4. Новое письмо того же клиента без цепочки — новый тикет; «Fwd:» — новый тикет, даже с In-Reply-To
    await send({ from: client(1), subject: `Другой вопрос ${run}`, text: `Новый вопрос ${run}`, messageId: id(4) })
    const another = await detailsByText(`Новый вопрос ${run}`)
    check('new email of the same client → new ticket', another && another.ticket.id !== first.ticket.id && another.ticket.clientId === first.ticket.clientId)
    await send({ from: client(1), subject: `Fwd: Заказ ${run}`, text: `Пересылаю ${run}`, messageId: id(5), inReplyTo: id(1) })
    const forwarded = await detailsByText(`Пересылаю ${run}`)
    check('forward (Fwd:) → new ticket', forwarded && forwarded.ticket.id !== first.ticket.id, forwarded?.ticket.subject)

    // 5. Ответ на закрытый тикет — новый тикет
    await call('POST', `/api/tickets/${first.ticket.id}/close`)
    await send({ from: client(1), subject: `Re: Заказ ${run}`, text: `После закрытия ${run}`, messageId: id(6), inReplyTo: id(1) })
    const afterClose = await detailsByText(`После закрытия ${run}`)
    check('reply to a closed ticket → new ticket', afterClose && afterClose.ticket.id !== first.ticket.id && afterClose.ticket.status !== 'Closed', afterClose?.ticket.number)

    // 5a. Автоответ правила письмом — с Auto-Submitted; на письмо автоответчика правило не отвечает
    await send({ from: client(3), subject: `Вопрос ${run}`, text: `Нужна помощь autoreply-${run}`, messageId: id(11) })
    const autoSent = await until(async () => (await inbox(client(3))).find((m) => m.raw.includes(`We got it ${run}`)), 30000)
    check('rule auto-reply sent by email with Auto-Submitted', !!autoSent && /^Auto-Submitted: auto-replied/im.test(autoSent.raw), autoSent?.subject)
    await send({ from: client(4), subject: `Out of office ${run}`, text: `Я в отпуске autoreply-${run}`, messageId: id(12), headers: ['Auto-Submitted: auto-replied'] })
    const ooo = await detailsByText(`Я в отпуске autoreply-${run}`)
    await sleep(5000)
    const oooLog = (await call('GET', '/api/automation/rules/log?days=1')).body.find((e) => e.ticketNumber === ooo?.ticket.number && e.ruleName === `Mail autoreply ${run}`)
    check('no auto-reply to an autoresponder email', !!ooo && /sent automatically/.test(oooLog?.details ?? '') && !(await inbox(client(4))).length, oooLog?.details)

    // 6. Выключенный канал писем не берёт
    const view = await channelView()
    const disabled = await call('PUT', `/api/settings/email-channels/${channelId}`, { name: view.name, siteId, isEnabled: false, forwardCreatesTicket: true, quoting: 'SendToClient',
      imap: { ...server(IMAP_PORT), password: null }, smtp: { ...server(SMTP_PORT), password: null } })
    check('channel disabled', disabled.status === 200 && disabled.body.isEnabled === false, `${disabled.status} ${disabled.body?.title ?? ''}`)
    await send({ from: client(2), subject: `Disabled ${run}`, text: `Канал выключен ${run}`, messageId: id(7) })
    await sleep(10000)
    check('disabled channel: email not received', !(await call('GET', `/api/tickets/search?search=${encodeURIComponent(`Канал выключен ${run}`)}`)).body.items.length)
    check('email sent before the channel was enabled: not received',
      !(await call('GET', `/api/tickets/search?search=${encodeURIComponent(`Old email ${run}`)}`)).body.items.length)
    const used = await call('DELETE', `/api/settings/email-channels/${channelId}`)
    check('channel with emails cannot be deleted', used.status === 409, `${used.status} ${used.body?.title ?? ''}`)
  } finally {
    for (const r of rules) await call('DELETE', `/api/automation/rules/${r}`)
    if (channelId) {
      // Тикеты этого прогона остаются (как у других проверок); письма — удалить, чтобы удалить канал.
      await sql(`DELETE FROM email_messages WHERE channel_id = '${channelId}'`)
      const del = await call('DELETE', `/api/settings/email-channels/${channelId}`)
      check('test channel deleted', del.status === 204, String(del.status))
    }
    await close()
  }
  console.log(failed ? `${failed} FAILED` : 'ALL PASSED')
  process.exit(failed ? 1 : 0)
})().catch(async (e) => { console.error(e); await close(); process.exit(1) })
