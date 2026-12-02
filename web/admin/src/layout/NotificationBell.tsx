import { Badge, Button, Empty, Popover, Spin, Typography } from 'antd'
import { BellOutlined } from '@ant-design/icons'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate } from 'react-router'
import { notificationsApi, notificationsKey, type AgentNotification } from '../api/notifications'
import { formatDateTime } from '../format'

/**
 * Колокольчик сотрудника в боковой панели: число непрочитанных и список последних уведомлений. Нажатие на уведомление
 * отмечает его прочитанным и открывает тикет. Новые приходят по OperatorHub (useOperatorHub обновляет список).
 */
export function NotificationBell({ collapsed }: { collapsed: boolean }) {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [open, setOpen] = useState(false)
  const list = useQuery({ queryKey: notificationsKey, queryFn: notificationsApi.list })
  const update = { onSuccess: (data: Awaited<ReturnType<typeof notificationsApi.list>>) => queryClient.setQueryData(notificationsKey, data) }
  const markRead = useMutation({ mutationFn: notificationsApi.markRead, ...update })
  const markAll = useMutation({ mutationFn: notificationsApi.markAllRead, ...update })
  const unread = list.data?.unreadCount ?? 0

  const openItem = (n: AgentNotification) => {
    if (!n.isRead) markRead.mutate(n.id)
    if (n.ticketId) {
      setOpen(false)
      navigate(`/requests/${n.ticketId}`)
    }
  }

  const content = (
    <div className="notifications">
      <div className="notifications-head">
        <Typography.Text strong>{t('notifications.title')}</Typography.Text>
        <Button type="link" size="small" disabled={unread === 0} loading={markAll.isPending} onClick={() => markAll.mutate()}>
          {t('notifications.markAllRead')}
        </Button>
      </div>
      {list.isLoading ? (
        <Spin style={{ margin: 24 }} />
      ) : !list.data?.items.length ? (
        <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('notifications.empty')} />
      ) : (
        <ul className="notifications-list">
          {list.data.items.map((n) => (
            <li key={n.id}>
              <button type="button" className={`notification${n.isRead ? '' : ' unread'}`} onClick={() => openItem(n)}>
                <span className="notification-text">{n.text}</span>
                <span className="notification-meta">
                  {n.ticketNumber != null && `#${n.ticketNumber}${n.ticketSubject ? ` · ${n.ticketSubject}` : ''} · `}
                  {formatDateTime(n.createdAt)}
                  {n.source && ` · ${n.source}`}
                </span>
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  )

  return (
    <Popover content={content} trigger="click" placement="rightTop" open={open} onOpenChange={setOpen} arrow={false}>
      {collapsed ? (
        <button type="button" className="sider-bell collapsed" aria-label={t('notifications.title')}>
          <Badge count={unread} size="small" offset={[4, -2]}>
            <BellOutlined />
          </Badge>
        </button>
      ) : (
        <button type="button" className="sider-link" aria-label={t('notifications.title')}>
          {t('notifications.title')} <BellOutlined />
          {unread > 0 && <span className="menu-badge">{unread}</span>}
        </button>
      )}
    </Popover>
  )
}
