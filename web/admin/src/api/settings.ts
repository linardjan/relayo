import type { TicketPriority } from './tickets'
import { api, type Role } from './client'

export interface SiteKey {
  id: string
  keyId: string
  createdAt: string
  revokedAt: string | null
}

export interface Site {
  id: string
  code: string
  name: string
  allowedOrigins: string[]
  createdAt: string
  keys: SiteKey[]
  widgetCount: number
}

export type IdentificationMode = 'SignedToken' | 'Direct'
export type WidgetPosition = 'Right' | 'Left'

export type LauncherItemType = 'Chat' | 'Telegram' | 'Link' | 'WhatsApp'

export interface LauncherItem {
  type: LauncherItemType
  label: string
  url?: string | null
}

/** Внешний вид и поведение виджета на сайте (страница канала). */
export interface WidgetOptions {
  caption: string
  allowAttachments: boolean
  zIndex: number
  hideOnOutsideClick: boolean
  visibility: 'Always' | 'Never'
  buttonDelaySeconds: number
  buttonColor: string | null
  /** Имя файла своей картинки кнопки; меняется загрузкой, в форме его можно только убрать. */
  buttonIcon: string | null
  tooltipMode: 'Never' | 'Always' | 'Hover'
  tooltipText: string
  tooltipBackground: string
  tooltipColor: string
  tooltipTextSize: number
  sound: 'None' | 'Beep'
  operatorName: string | null
  items: LauncherItem[]
}

export interface WidgetInput {
  name: string
  identificationMode: IdentificationMode
  title: string
  greeting: string
  accentColor: string
  position: WidgetPosition
  defaultLocale: string
  telegramBotId: string | null
  /** Канал WhatsApp, на номер которого ведёт кнопка WhatsApp. */
  whatsAppChannelId: string | null
  options: WidgetOptions
}

export interface Widget extends WidgetInput {
  id: string
  siteId: string
  siteCode: string
  createdAt: string
  /** Ключ в имени файла widget_<ключ>.js */
  publicKey: string
  publishedVersion: number | null
  publishedAt: string | null
  updatedAt: string
  hasUnpublishedChanges: boolean
}

export interface WidgetRow {
  widget: Widget
  embedCode: string
  /** Адрес опубликованного файла в S3; null — хранилище не настроено. */
  fileUrl: string | null
  /** Адрес своей картинки кнопки для предпросмотра. */
  buttonIconUrl: string | null
}

export interface WidgetVersion {
  version: number
  publishedAt: string
  publishedBy: string
  note: string | null
}

export interface TelegramBot {
  id: string
  name: string
  username: string
  siteId: string
  siteCode: string
  isEnabled: boolean
  createdAt: string
  widgetCount: number
}

export interface TelegramBotInput {
  name: string
  siteId: string
  isEnabled: boolean
  /** Пусто при изменении — оставить прежний токен. */
  token?: string
}

/** LinkOnly — виджет только открывает wa.me; Gateway — номер подключён по QR, переписка идёт в Relayo. */
export type WhatsAppMode = 'LinkOnly' | 'Gateway'

export interface WhatsAppChannel {
  id: string
  name: string
  mode: WhatsAppMode
  /** Только цифры с кодом страны: 79001234567. В режиме QR — из WhatsApp после подключения. */
  phoneNumber: string | null
  siteId: string
  siteCode: string
  isEnabled: boolean
  isConnected: boolean
  accountName: string | null
  connectedAt: string | null
  createdAt: string
  widgetCount: number
}

export interface WhatsAppChannelInput {
  name: string
  mode: WhatsAppMode
  phoneNumber?: string | null
  siteId: string
  isEnabled: boolean
}

/** Состояние подключения в шлюзе. unavailable — шлюз не отвечает; configured=false — шлюз не настроен в .env. */
export interface WhatsAppConnection {
  configured: boolean
  status: 'starting' | 'qr' | 'connected' | 'disconnected' | 'unavailable'
  qr: string | null
  qrExpiresAt: string | null
  phone: string | null
  name: string | null
  /** logged_out, qr_timeout, replaced */
  reason: string | null
}

/** Шифрование соединения с почтовым сервером. */
export type MailSecurity = 'Ssl' | 'StartTls' | 'None'
export type EmailQuoting = 'SendToClient' | 'DoNotSend'

export interface MailServer {
  email: string
  host: string
  port: number
  security: MailSecurity
  /** null — входить по адресу. */
  username: string | null
  hasPassword: boolean
}

export interface EmailChannel {
  id: string
  name: string
  siteId: string
  siteCode: string
  isEnabled: boolean
  forwardCreatesTicket: boolean
  quoting: EmailQuoting
  imap: MailServer
  smtp: MailServer
  /** Оба подключения с сервером и паролем; иначе (например, перенесён из Usedesk без пароля) включить нельзя. */
  isConfigured: boolean
  lastCheckAt: string | null
  lastCheckOk: boolean | null
  lastCheckMessage: string | null
  createdAt: string
  /** Когда Relayo последний раз читал ящик и почему не смог (null — прочитал). */
  lastPollAt: string | null
  lastPollError: string | null
}

export interface MailServerInput {
  email: string
  host: string
  port: number
  security: MailSecurity
  username?: string | null
  /** Пусто при изменении — оставить сохранённый пароль. */
  password?: string
}

export interface EmailChannelInput {
  name: string
  siteId: string
  isEnabled: boolean
  forwardCreatesTicket: boolean
  quoting: EmailQuoting
  imap: MailServerInput
  smtp: MailServerInput
}

export interface StaffUser {
  id: string
  login: string
  fullName: string
  alias: string | null
  role: Role
  source: 'Local' | 'ActiveDirectory'
  isBlocked: boolean
  /** Заблокирован синхронизацией: пропал из папки AD или отключён там. */
  blockedByDirectory: boolean
  createdAt: string
  email: string | null
  position: string | null
  phone: string | null
  locale: string
  status: OperatorStatus
  groupIds: string[]
  defaultGroupId: string | null
}

export type OperatorStatus = 'Offline' | 'Online' | 'Break'

export interface UserProfileInput {
  email?: string | null
  position?: string | null
  phone?: string | null
  locale?: string
  groupIds?: string[]
  defaultGroupId?: string | null
}

export interface TagItem {
  id: string
  name: string
  ticketCount: number
  createdAt: string
}

export interface AgentGroup {
  id: string
  name: string
  memberCount: number
  /** Удалена в Usedesk, перенесена для истории: не предлагается для выбора. */
  isDeleted?: boolean
}

/** День графика работы офиса (с понедельника): начало и конец «ЧЧ:ММ», «23:59» — до полуночи. */
export interface WorkingDay {
  enabled: boolean
  start: string
  end: string
  hasBreak: boolean
  breakStart?: string | null
  breakEnd?: string | null
}

/** Общие настройки компании. timeZone — id IANA (Asia/Nicosia): по нему «напомнить в 09:00» в правилах и рабочее время. */
export interface CompanySettings {
  timeZone: string
  /** 7 дней с понедельника; без него при сохранении — график не меняется. */
  workingHours?: WorkingDay[]
}

export type SlaMetric = 'FirstReply' | 'NextReply' | 'Resolution'

/** Цель политики SLA: метрика × приоритет → секунды. */
export interface SlaTarget {
  metric: SlaMetric
  priority: TicketPriority
  seconds: number
}

export interface SlaPolicyInput {
  name: string
  isEnabled: boolean
  isDefault: boolean
  useWorkingHours: boolean
  countNotes: boolean
  byAssignee: boolean
  targets: SlaTarget[]
}

export interface SlaPolicy extends SlaPolicyInput {
  id: string
  position: number
  isDeleted: boolean
  usedeskId: number | null
}

export type LdapSecurity = 'Ldaps' | 'StartTls'
export type DirectoryProvider = 'ActiveDirectory' | 'OpenLdap'

export interface LdapSettingsInput {
  isEnabled: boolean
  host: string
  port: number
  security: LdapSecurity
  verifyCertificate: boolean
  provider: DirectoryProvider
  bindDn: string
  /** Пусто — оставить сохранённый пароль. */
  bindPassword?: string
  usersDn: string
  guidAttribute: string
  loginAttribute: string
  fullNameAttribute: string
  mailAttribute?: string | null
  phoneAttribute?: string | null
  positionAttribute?: string | null
  defaultRole: Role
  syncIntervalMinutes: number
}

export interface LdapSettings extends Omit<LdapSettingsInput, 'bindPassword'> {
  hasBindPassword: boolean
  lastCheckAt: string | null
  lastCheckOk: boolean | null
  lastCheckMessage: string | null
  lastSyncAt: string | null
  lastSyncOk: boolean | null
  lastSyncMessage: string | null
}

const json = (method: string, body?: unknown): RequestInit => ({ method, body: body === undefined ? undefined : JSON.stringify(body) })

export const settingsApi = {
  sites: () => api<Site[]>('/api/settings/sites'),
  createSite: (code: string, name: string, allowedOrigins: string[]) =>
    api<Site>('/api/settings/sites', json('POST', { code, name, allowedOrigins })),
  updateSite: (id: string, name: string, allowedOrigins: string[]) =>
    api<Site>(`/api/settings/sites/${id}`, json('PUT', { name, allowedOrigins })),
  createKey: (siteId: string) => api<{ key: SiteKey; secret: string }>(`/api/settings/sites/${siteId}/keys`, json('POST')),
  revokeKey: (siteId: string, keyId: string) => api<SiteKey>(`/api/settings/sites/${siteId}/keys/${keyId}/revoke`, json('POST')),

  widgets: () => api<WidgetRow[]>('/api/settings/widgets'),
  createWidget: (siteId: string, input: WidgetInput) => api<WidgetRow>('/api/settings/widgets', json('POST', { siteId, ...input })),
  updateWidget: (id: string, input: WidgetInput) => api<WidgetRow>(`/api/settings/widgets/${id}`, json('PUT', input)),
  publishWidget: (id: string) => api<WidgetRow>(`/api/settings/widgets/${id}/publish`, json('POST')),
  widgetVersions: (id: string) => api<WidgetVersion[]>(`/api/settings/widgets/${id}/versions`),
  rollbackWidget: (id: string, version: number) =>
    api<WidgetRow>(`/api/settings/widgets/${id}/versions/${version}/rollback`, json('POST')),
  deleteWidget: (id: string) => api<void>(`/api/settings/widgets/${id}`, json('DELETE')),
  uploadButtonIcon: (id: string, file: File) => {
    const form = new FormData()
    form.append('file', file, file.name)
    return api<WidgetRow>(`/api/settings/widgets/${id}/button-icon`, { method: 'POST', body: form })
  },

  telegramBots: () => api<TelegramBot[]>('/api/settings/telegram-bots'),
  createTelegramBot: (input: TelegramBotInput) => api<TelegramBot>('/api/settings/telegram-bots', json('POST', input)),
  updateTelegramBot: (id: string, input: TelegramBotInput) =>
    api<TelegramBot>(`/api/settings/telegram-bots/${id}`, json('PUT', input)),
  deleteTelegramBot: (id: string) => api<void>(`/api/settings/telegram-bots/${id}`, json('DELETE')),

  whatsAppChannels: () => api<WhatsAppChannel[]>('/api/settings/whatsapp-channels'),
  createWhatsAppChannel: (input: WhatsAppChannelInput) =>
    api<WhatsAppChannel>('/api/settings/whatsapp-channels', json('POST', input)),
  updateWhatsAppChannel: (id: string, input: WhatsAppChannelInput) =>
    api<WhatsAppChannel>(`/api/settings/whatsapp-channels/${id}`, json('PUT', input)),
  deleteWhatsAppChannel: (id: string) => api<void>(`/api/settings/whatsapp-channels/${id}`, json('DELETE')),
  whatsAppConnection: (id: string) => api<WhatsAppConnection>(`/api/settings/whatsapp-channels/${id}/connection`),
  connectWhatsApp: (id: string) => api<WhatsAppConnection>(`/api/settings/whatsapp-channels/${id}/connect`, json('POST')),
  disconnectWhatsApp: (id: string) =>
    api<WhatsAppChannel>(`/api/settings/whatsapp-channels/${id}/disconnect`, json('POST')),
  emailChannels: () => api<EmailChannel[]>('/api/settings/email-channels'),
  createEmailChannel: (input: EmailChannelInput) => api<EmailChannel>('/api/settings/email-channels', json('POST', input)),
  updateEmailChannel: (id: string, input: EmailChannelInput) =>
    api<EmailChannel>(`/api/settings/email-channels/${id}`, json('PUT', input)),
  checkEmailChannel: (id: string) => api<EmailChannel>(`/api/settings/email-channels/${id}/check`, json('POST')),
  deleteEmailChannel: (id: string) => api<void>(`/api/settings/email-channels/${id}`, json('DELETE')),
  channelCounts: () =>
    api<{ widgets: Record<string, number>; telegramBots: Record<string, number>; whatsAppChannels: Record<string, number> }>(
      '/api/settings/channels/counts',
    ),

  company: () => api<CompanySettings>('/api/settings/company'),
  slaPolicies: () => api<SlaPolicy[]>('/api/settings/sla'),
  slaPolicy: (id: string) => api<SlaPolicy>(`/api/settings/sla/${id}`),
  createSlaPolicy: (input: SlaPolicyInput) => api<SlaPolicy>('/api/settings/sla', json('POST', input)),
  updateSlaPolicy: (id: string, input: SlaPolicyInput) => api<SlaPolicy>(`/api/settings/sla/${id}`, json('PUT', input)),
  reorderSlaPolicies: (order: string[]) => api<SlaPolicy[]>('/api/settings/sla/order', json('PUT', order)),
  deleteSlaPolicy: (id: string) => api<void>(`/api/settings/sla/${id}`, json('DELETE')),
  saveCompany: (input: CompanySettings) => api<CompanySettings>('/api/settings/company', json('PUT', input)),

  ldap: () => api<LdapSettings>('/api/settings/ldap'),
  saveLdap: (input: LdapSettingsInput) => api<LdapSettings>('/api/settings/ldap', json('PUT', input)),
  checkLdap: () => api<LdapSettings>('/api/settings/ldap/check', json('POST')),
  syncLdap: () => api<LdapSettings>('/api/settings/ldap/sync', json('POST')),

  users: () => api<StaffUser[]>('/api/settings/users'),
  createUser: (input: { login: string; fullName: string; role: Role; alias?: string; password: string; profile?: UserProfileInput }) =>
    api<StaffUser>('/api/settings/users', json('POST', input)),
  updateUser: (
    id: string,
    input: { fullName: string; alias: string | null; role: Role; isBlocked: boolean; profile?: UserProfileInput; password?: string },
  ) => api<StaffUser>(`/api/settings/users/${id}`, json('PUT', input)),
  setUserStatus: (id: string, status: OperatorStatus) => api<StaffUser>(`/api/settings/users/${id}/status`, json('PUT', { status })),
  deleteUser: (id: string) => api<void>(`/api/settings/users/${id}`, json('DELETE')),

  groups: () => api<AgentGroup[]>('/api/settings/groups'),
  createGroup: (name: string) => api<AgentGroup>('/api/settings/groups', json('POST', { name })),
  renameGroup: (id: string, name: string) => api<AgentGroup>(`/api/settings/groups/${id}`, json('PUT', { name })),
  deleteGroup: (id: string) => api<void>(`/api/settings/groups/${id}`, json('DELETE')),
  tags: () => api<TagItem[]>('/api/settings/tags'),
  createTag: (name: string) => api<TagItem>('/api/settings/tags', json('POST', { name })),
  renameTag: (id: string, name: string) => api<TagItem>(`/api/settings/tags/${id}`, json('PUT', { name })),
  deleteTag: (id: string) => api<void>(`/api/settings/tags/${id}`, json('DELETE')),
  setPassword: (id: string, password: string) => api<void>(`/api/settings/users/${id}/password`, json('POST', { password })),
}
