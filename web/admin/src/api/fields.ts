import { api } from './client'
import type { RuleCondition } from './automation'

export type TicketFieldType = 'Text' | 'List' | 'Checkbox'

/** Когда поле показывается в карточке тикета: «все условия» и «одно из условий», как у правил. */
export interface TicketFieldConditions {
  all: RuleCondition[]
  any: RuleCondition[]
}

export interface TicketFieldOption {
  id: string
  name: string
  isHidden: boolean
  isDeleted: boolean
}

export interface TicketField {
  id: string
  name: string
  type: TicketFieldType
  position: number
  isActive: boolean
  /** Скрыто от сотрудников: заполняют только правила. */
  isHidden: boolean
  isRequired: boolean
  /** «Нельзя редактировать»: сотрудники видят значение, ставят его правила и интеграции. */
  isReadOnly: boolean
  /** Группы агентов, которым доступно поле; пусто — всем. */
  agentGroupIds: string[]
  /** Показывается, когда у родительского поля есть значение. */
  parentFieldId: string | null
  conditions: TicketFieldConditions
  usedeskId: number | null
  options: TicketFieldOption[]
}

export interface TicketFieldInput {
  name: string
  type: TicketFieldType
  isActive: boolean
  isHidden: boolean
  isRequired: boolean
  isReadOnly: boolean
  agentGroupIds: string[]
  parentFieldId: string | null
  conditions: TicketFieldConditions
  /** id пусто — новый вариант; пропавшие из списка удаляются. */
  options: { id: string | null; name: string; isHidden: boolean }[]
}

/** Поле в карточке тикета. value — id варианта, текст или «true» у флажка. */
export interface TicketFieldCard {
  id: string
  name: string
  type: TicketFieldType
  isRequired: boolean
  parentFieldId: string | null
  options: { id: string; name: string }[]
  value: string | null
  /** Сотрудник видит значение, но поменять не может. */
  isReadOnly: boolean
}

const json = (method: string, body?: unknown): RequestInit => ({ method, body: body === undefined ? undefined : JSON.stringify(body) })

export const fieldsApi = {
  list: () => api<TicketField[]>('/api/settings/ticket-fields'),
  get: (id: string) => api<TicketField>(`/api/settings/ticket-fields/${id}`),
  create: (input: TicketFieldInput) => api<TicketField>('/api/settings/ticket-fields', json('POST', input)),
  update: (id: string, input: TicketFieldInput) => api<TicketField>(`/api/settings/ticket-fields/${id}`, json('PUT', input)),
  remove: (id: string) => api<void>(`/api/settings/ticket-fields/${id}`, json('DELETE')),
  reorder: (order: string[]) => api<TicketField[]>('/api/settings/ticket-fields/order', json('PUT', order)),
  /** Поля карточки тикета: только подходящие тикету по условиям показа. */
  card: (ticketId: string) => api<TicketFieldCard[]>(`/api/tickets/${ticketId}/fields`),
  /** null — стереть значение. */
  setValue: (ticketId: string, fieldId: string, value: string | null) =>
    api<TicketFieldCard[]>(`/api/tickets/${ticketId}/fields/${fieldId}`, json('PUT', { value })),
}
