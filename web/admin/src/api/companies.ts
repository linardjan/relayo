import { api } from './client'
import type { Channel, TicketStatus } from './tickets'

/** Форма компании, как «Редактировать компанию» в Usedesk. Пустая строка — «не указано». */
export interface CompanyInput {
  name: string
  /** Домены почты: example.com. */
  domains: string[]
  phone: string | null
  country: string | null
  city: string | null
  address: string | null
  note: string | null
  isVip: boolean
}

export interface Company extends CompanyInput {
  id: string
  /** Временная ссылка на картинку (закрытый бакет). */
  avatarUrl: string | null
  clientCount: number
  ticketCount: number
  usedeskId: number | null
}

export interface CompanyCard {
  company: Company
  /** Последние запросы клиентов компании. */
  tickets: { id: string; number: number; title: string; channel: Channel; status: TicketStatus }[]
  clients: { id: string; label: string }[]
}

export const companiesApi = {
  search: (search: string, page: number, pageSize: number) => {
    const params = new URLSearchParams({ page: String(page), pageSize: String(pageSize) })
    if (search) params.set('search', search)
    return api<{ items: CompanyCard[]; total: number }>(`/api/companies?${params}`)
  },
  /** Все компании для выбора (карточка клиента, правила). */
  choices: () => api<{ id: string; name: string }[]>('/api/companies/choices'),
  get: (id: string) => api<Company>(`/api/companies/${id}`),
  create: (input: CompanyInput) => api<Company>('/api/companies', json('POST', input)),
  update: (id: string, input: CompanyInput) => api<Company>(`/api/companies/${id}`, json('PUT', input)),
  setAvatar: (id: string, file: File) => {
    const form = new FormData()
    form.append('file', file)
    return api<Company>(`/api/companies/${id}/avatar`, { method: 'POST', body: form })
  },
  removeAvatar: (id: string) => api<Company>(`/api/companies/${id}/avatar`, json('DELETE')),
  remove: (id: string) => api<void>(`/api/companies/${id}`, json('DELETE')),
}

const json = (method: string, body?: unknown): RequestInit => ({ method, body: body === undefined ? undefined : JSON.stringify(body) })
