import { Tag, Tooltip } from 'antd'
import { PauseCircleOutlined } from '@ant-design/icons'
import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import type { SlaTimer, TicketSla } from '../api/tickets'
import { formatDateTime } from '../format'
import { formatDuration } from '../sla'

/** Текущее время, обновляется раз в 30 секунд: сроки SLA идут без событий с сервера. */
export function useNow(intervalMs = 30_000) {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const id = window.setInterval(() => setNow(Date.now()), intervalMs)
    return () => window.clearInterval(id)
  }, [intervalMs])
  return now
}

/** Срок SLA: «осталось 12m» (жёлтый — меньше четверти цели), «просрочено 5m» (красный), «на паузе». */
export function SlaTimerTag({ timer, now, short }: { timer: SlaTimer; now: number; short?: boolean }) {
  const { t } = useTranslation()
  const label = t(`sla.metricShort.${timer.metric}`)
  if (timer.pausedAt)
    return (
      <Tooltip title={t('sla.pausedHelp')}>
        <Tag icon={<PauseCircleOutlined />}>{short ? t('sla.paused') : `${label}: ${t('sla.paused')}`}</Tag>
      </Tooltip>
    )
  const left = (new Date(timer.dueAt).getTime() - now) / 1000
  const color = left < 0 ? 'red' : left < timer.targetSeconds / 4 ? 'gold' : 'green'
  const text = left < 0 ? t('sla.overdue', { time: formatDuration(-left) }) : t('sla.left', { time: formatDuration(left) })
  return (
    <Tooltip title={`${label} · ${t('sla.due')} ${formatDateTime(timer.dueAt)}`}>
      <Tag color={color}>{short ? text : `${label}: ${text}`}</Tag>
    </Tooltip>
  )
}

/** SLA в карточке тикета: политика и сроки по метрикам. */
export function TicketSlaBlock({ sla }: { sla: TicketSla | null }) {
  const { t } = useTranslation()
  const now = useNow()
  if (!sla?.policyName) return <span className="muted">{t('sla.none')}</span>
  return (
    <div className="ticket-sla">
      <div>{sla.policyName}</div>
      {sla.timers.length === 0 ? (
        <span className="muted">{t('sla.nothingDue')}</span>
      ) : (
        sla.timers.map((timer) => <SlaTimerTag key={timer.metric} timer={timer} now={now} />)
      )}
    </div>
  )
}
