import { App as AntApp, Button, DatePicker, Popover, Select, Space, Typography } from 'antd'
import { BellOutlined, CloseOutlined } from '@ant-design/icons'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import dayjs, { type Dayjs } from 'dayjs'
import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { PRIORITIES, ticketsApi, type TicketDetails, type TicketPriority, type TicketSummary } from '../api/tickets'
import { formatDateTime } from '../format'
import { errorText } from '../settings/errors'

/** После изменения тикета: обновить карточку и списки. */
function useTicketUpdate() {
  const queryClient = useQueryClient()
  return (summary: TicketSummary) => {
    queryClient.setQueryData<TicketDetails>(['ticket', summary.id], (old) => (old ? { ...old, ticket: summary } : old))
    void queryClient.invalidateQueries({ queryKey: ['tickets'] })
  }
}

/** Приоритет запроса: Low, Medium, Urgent, Extreme (как в Usedesk). */
export function PrioritySelect({ ticket, size, className }: { ticket: TicketSummary; size?: 'small'; className?: string }) {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const update = useTicketUpdate()
  const setPriority = useMutation({
    mutationFn: (p: TicketPriority) => ticketsApi.setPriority(ticket.id, p),
    onSuccess: update,
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })
  return (
    <Select
      size={size}
      className={className}
      value={ticket.priority}
      loading={setPriority.isPending}
      onChange={(p) => setPriority.mutate(p)}
      popupMatchSelectWidth={false}
      aria-label={t('ticket.priorityLabel')}
      options={PRIORITIES.map((p) => ({ value: p, label: t(`ticket.priority.${p}`) }))}
    />
  )
}

/** Быстрый выбор: через час, завтра в 09:00 и т. п. */
const presets: { key: string; at: () => Dayjs }[] = [
  { key: 'in1h', at: () => dayjs().add(1, 'hour') },
  { key: 'in3h', at: () => dayjs().add(3, 'hour') },
  { key: 'tomorrow9', at: () => dayjs().add(1, 'day').hour(9).minute(0).second(0) },
  { key: 'in1d', at: () => dayjs().add(1, 'day') },
]

/**
 * Напоминание запроса: когда время придёт, запрос, ждущий клиента, вернётся в работу, а правила получат событие
 * «Reminder fired». Время — в часовом поясе браузера сотрудника. У закрытого запроса напоминания нет.
 */
export function ReminderControl({ ticket, size }: { ticket: TicketSummary; size?: 'small' }) {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const update = useTicketUpdate()
  const [open, setOpen] = useState(false)
  const setReminder = useMutation({
    mutationFn: (at: string | null) => ticketsApi.setReminder(ticket.id, at),
    onSuccess: (s) => {
      update(s)
      setOpen(false)
    },
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })
  const closed = ticket.status === 'Closed'
  const set = (at: Dayjs | null) => at && setReminder.mutate(at.toISOString())

  const content = (
    <Space direction="vertical" style={{ width: 260 }}>
      <Typography.Text type="secondary" style={{ fontSize: 12 }}>
        {t('ticket.reminderHelp')}
      </Typography.Text>
      <Select
        placeholder={t('ticket.reminderQuick')}
        value={null}
        onChange={(key: string) => set(presets.find((p) => p.key === key)!.at())}
        options={presets.map((p) => ({ value: p.key, label: t(`ticket.reminderPresets.${p.key}`) }))}
        style={{ width: '100%' }}
      />
      <DatePicker
        showTime={{ format: 'HH:mm', minuteStep: 5 }}
        format="DD.MM.YYYY HH:mm"
        placeholder={t('ticket.reminderPick')}
        disabledDate={(d) => d.isBefore(dayjs(), 'day')}
        onOk={set}
        style={{ width: '100%' }}
      />
      {ticket.reminderAt && (
        <Button danger block icon={<CloseOutlined />} loading={setReminder.isPending} onClick={() => setReminder.mutate(null)}>
          {t('ticket.reminderClear')}
        </Button>
      )}
    </Space>
  )

  return (
    <Popover trigger="click" open={open && !closed} onOpenChange={setOpen} content={content} title={t('ticket.reminder')}>
      <Button size={size} icon={<BellOutlined />} disabled={closed} type={ticket.reminderAt ? 'primary' : 'default'} ghost={!!ticket.reminderAt}>
        {ticket.reminderAt ? formatDateTime(ticket.reminderAt) : t('ticket.reminderSet')}
      </Button>
    </Popover>
  )
}
