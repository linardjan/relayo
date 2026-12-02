import { api } from './client'

/** Уведомление сотруднику (колокольчик): его ставит правило «уведомить исполнителя». */
export interface AgentNotification {
  id: string
  ticketId: string | null
  ticketNumber: number | null
  ticketSubject: string | null
  text: string
  /** Откуда: имя правила. */
  source: string | null
  createdAt: string
  isRead: boolean
}

export interface AgentNotificationList {
  items: AgentNotification[]
  unreadCount: number
}

export const notificationsKey = ['notifications'] as const

export const notificationsApi = {
  list: () => api<AgentNotificationList>('/api/me/notifications'),
  markRead: (id: string) => api<AgentNotificationList>(`/api/me/notifications/${id}/read`, { method: 'POST' }),
  markAllRead: () => api<AgentNotificationList>('/api/me/notifications/read', { method: 'POST' }),
}
