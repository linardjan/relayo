import { api } from './client'

export interface RuleTrigger {
  type: string
  minutes?: number | null
  /** У «изменилось доп. поле»: какое поле; пусто — любое. */
  fieldId?: string | null
  /** У того же события с полем: значение до и после изменения (как у условий); пусто — любое. */
  from?: string | null
  to?: string | null
}

export interface RuleCondition {
  field: string
  operator: string
  value: string | null
  /** У условия на доп. поле (field = ticket_field). */
  fieldId?: string | null
}

export interface RuleAction {
  type: string
  value?: string | null
  /** У «установить доп. поле». */
  fieldId?: string | null
}

export interface RuleDefinition {
  whenAll: RuleTrigger[]
  whenAny: RuleTrigger[]
  whatAll: RuleCondition[]
  whatAny: RuleCondition[]
  actions: RuleAction[]
}

export interface RuleInput {
  name: string
  description: string | null
  isEnabled: boolean
  isManual: boolean
  useWordForms: boolean
  ignoreHtml: boolean
  stopProcessing: boolean
  /** Не запускать от изменений, которые сделали другие правила (цепочки). */
  ignoreRuleChanges: boolean
  definition: RuleDefinition
}

export interface Rule extends RuleInput {
  id: string
  createdAt: string
  updatedAt: string
  revisions: { id: string; userName: string; summary: string; createdAt: string }[]
}

export interface RuleSummary {
  id: string
  name: string
  isEnabled: boolean
  isManual: boolean
  position: number
  updatedAt: string
}

const json = (method: string, body?: unknown): RequestInit => ({ method, body: body === undefined ? undefined : JSON.stringify(body) })

export const rulesApi = {
  list: () => api<RuleSummary[]>('/api/automation/rules'),
  get: (id: string) => api<Rule>(`/api/automation/rules/${id}`),
  create: (input: RuleInput) => api<Rule>('/api/automation/rules', json('POST', input)),
  update: (id: string, input: RuleInput) => api<Rule>(`/api/automation/rules/${id}`, json('PUT', input)),
  remove: (id: string) => api<void>(`/api/automation/rules/${id}`, json('DELETE')),
  reorder: (order: string[]) => api<RuleSummary[]>('/api/automation/rules/order', json('PUT', order)),
  log: (days: number) =>
    api<{ createdAt: string; ruleName: string; ticketNumber: number; trigger: string; applied: boolean; details: string }[]>(
      `/api/automation/rules/log?days=${days}`,
    ),
}

// Справочник событий, условий и действий. Совпадает с RuleCatalog на сервере.
export type ValueKind =
  | 'None' | 'Text' | 'ChannelType' | 'Channel' | 'Site' | 'Status' | 'User' | 'Boolean' | 'Group' | 'TicketField' | 'Agents' | 'Http' | 'Company'
  | 'Priority' | 'Reminder' | 'Tag' | 'MessageAuthor' | 'SlaPolicy'

/** Кто написал последнее сообщение, видное клиенту. */
export const MESSAGE_AUTHORS = ['client', 'operator', 'rule'] as const

/** Событие, условие и действие доп. поля: само поле выбирается в том же списке. */
export const fieldChanged = 'ticket_field_changed'
export const fieldCondition = 'ticket_field'
export const setField = 'set_ticket_field'

/**
 * HTTP-запрос правила. Из сервера приходит без секретов: адрес — «https://host/***», у заголовков — «Имя: ***».
 * Оставленное «***» при сохранении означает «как было».
 */
export interface HttpRequestConfig {
  id?: string
  method: 'GET' | 'POST'
  url: string
  headers?: string[] | null
  body?: Record<string, string> | null
}

export const triggerTypes: { type: string; hasMinutes: boolean }[] = [
  { type: 'client_message', hasMinutes: false },
  { type: 'ticket_created', hasMinutes: false },
  { type: 'status_changed', hasMinutes: false },
  { type: 'operator_replied', hasMinutes: false },
  { type: 'ticket_assigned', hasMinutes: false },
  { type: 'ticket_closed', hasMinutes: false },
  { type: 'out_of_hours_message', hasMinutes: false },
  { type: 'returning_client', hasMinutes: false },
  { type: fieldChanged, hasMinutes: false },
  { type: 'priority_changed', hasMinutes: false },
  { type: 'reminder_fired', hasMinutes: false },
  { type: 'tags_changed', hasMinutes: false },
  { type: 'note_added', hasMinutes: false },
  { type: 'no_operator_reply', hasMinutes: true },
  { type: 'no_client_reply', hasMinutes: true },
  { type: 'no_ticket_update', hasMinutes: true },
  { type: 'ticket_age', hasMinutes: true },
  { type: 'sla_due_soon', hasMinutes: true },
  { type: 'sla_breached', hasMinutes: true },
]

const equality = ['eq', 'neq']
export const conditionFields: { field: string; operators: string[]; value: ValueKind }[] = [
  { field: 'channel_type', operators: equality, value: 'ChannelType' },
  { field: 'channel', operators: equality, value: 'Channel' },
  { field: 'site', operators: equality, value: 'Site' },
  { field: 'status', operators: equality, value: 'Status' },
  { field: 'assignee', operators: equality, value: 'User' },
  { field: 'group', operators: equality, value: 'Group' },
  { field: 'priority', operators: equality, value: 'Priority' },
  { field: 'has_reminder', operators: ['eq'], value: 'Boolean' },
  // Статус «в сети», как у распределения: исполнитель; кто-то из групп и сотрудников (eq) или никто (neq).
  { field: 'assignee_online', operators: ['eq'], value: 'Boolean' },
  { field: 'agents_online', operators: ['eq', 'neq'], value: 'Agents' },
  { field: 'tag', operators: equality, value: 'Tag' },
  { field: 'tag_name', operators: ['contains', 'not_contains'], value: 'Text' },
  { field: 'last_message_from', operators: equality, value: 'MessageAuthor' },
  { field: 'sla_policy', operators: equality, value: 'SlaPolicy' },
  { field: 'client_verified', operators: ['eq'], value: 'Boolean' },
  { field: 'message_text', operators: ['contains', 'not_contains', 'eq', 'neq', 'regex'], value: 'Text' },
  { field: 'client_locale', operators: equality, value: 'Text' },
  { field: fieldCondition, operators: ['eq', 'neq', 'contains', 'not_contains'], value: 'TicketField' },
]

export const actionTypes: { type: string; value: ValueKind }[] = [
  { type: 'send_message', value: 'Text' },
  { type: 'set_status', value: 'Status' },
  { type: 'assign', value: 'User' },
  { type: 'unassign', value: 'None' },
  { type: 'close_ticket', value: 'None' },
  { type: 'add_note', value: 'Text' },
  { type: 'notify_assignee', value: 'Text' },
  { type: 'set_company', value: 'Company' },
  { type: 'set_vip', value: 'Boolean' },
  { type: 'assign_least_busy', value: 'Agents' },
  { type: 'assign_round_robin', value: 'Agents' },
  { type: 'http_request', value: 'Http' },
  { type: 'set_group', value: 'Group' },
  { type: 'set_subject', value: 'Text' },
  { type: setField, value: 'TicketField' },
  { type: 'set_priority', value: 'Priority' },
  { type: 'set_reminder', value: 'Reminder' },
  { type: 'clear_reminder', value: 'None' },
  { type: 'add_tag', value: 'Tag' },
  { type: 'remove_tag', value: 'Tag' },
  { type: 'set_sla_policy', value: 'SlaPolicy' },
]
