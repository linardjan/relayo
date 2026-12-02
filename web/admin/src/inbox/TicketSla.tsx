import { Tag, Tooltip } from 'antd'
import { PauseCircleOutlined } from '@ant-design/icons'
import { useTranslation } from 'react-i18next'
import type { SlaTimer, TicketSla } from '../api/tickets'
import { formatDateTime } from '../format'
import { formatDuration } from '../sla'
import { useNow } from './visuals'

/** Сроки SLA идут без событий с сервера: обновлять раз в 30 секунд. */
export const SLA_TICK_MS = 30_000

type SlaState = 'paused' | 'overdue' | 'soon' | 'ok'

/** Состояние срока: просрочен, меньше четверти цели (скоро), на паузе или в порядке. */
function slaState(timer: SlaTimer, now: number): { state: SlaState; left: number } {
  const left = (new Date(timer.dueAt).getTime() - now) / 1000
  if (timer.pausedAt) return { state: 'paused', left }
  return { state: left < 0 ? 'overdue' : left < timer.targetSeconds / 4 ? 'soon' : 'ok', left }
}

const tagColor: Record<SlaState, string | undefined> = { paused: undefined, overdue: 'red', soon: 'gold', ok: 'green' }

/** Срок SLA: «осталось 12m» (жёлтый — меньше четверти цели), «просрочено 5m» (красный), «на паузе». */
export function SlaTimerTag({ timer, now, short }: { timer: SlaTimer; now: number; short?: boolean }) {
  const { t } = useTranslation()
  const label = t(`sla.metricShort.${timer.metric}`)
  const { state, left } = slaState(timer, now)
  if (state === 'paused')
    return (
      <Tooltip title={t('sla.pausedHelp')}>
        <Tag icon={<PauseCircleOutlined />}>{short ? t('sla.paused') : `${label}: ${t('sla.paused')}`}</Tag>
      </Tooltip>
    )
  const text = left < 0 ? t('sla.overdue', { time: formatDuration(-left) }) : t('sla.left', { time: formatDuration(left) })
  return (
    <Tooltip title={`${label} · ${t('sla.due')} ${formatDateTime(timer.dueAt)}`}>
      <Tag color={tagColor[state]}>{short ? text : `${label}: ${text}`}</Tag>
    </Tooltip>
  )
}

/** SLA в карточке тикета: политика и сроки по метрикам. */
export function TicketSlaBlock({ sla }: { sla: TicketSla | null }) {
  const { t } = useTranslation()
  const now = useNow(SLA_TICK_MS)
  if (!sla?.policyName) return <span className="ticket-sla-empty">{t('sla.none')}</span>
  return (
    <div className="ticket-sla">
      <span className="ticket-sla-policy">{sla.policyName}</span>
      {sla.timers.length === 0 ? (
        <span className="ticket-sla-empty">{t('sla.nothingDue')}</span>
      ) : (
        sla.timers.map((timer) => <SlaTimerTag key={timer.metric} timer={timer} now={now} />)
      )}
    </div>
  )
}

/**
 * Плашка SLA в шапке запроса (как тёмная кнопка «SLA» в Usedesk): ближайший срок, цвет по состоянию;
 * в подсказке — политика и все сроки.
 */
export function SlaBadge({ sla }: { sla: TicketSla | null }) {
  const { t } = useTranslation()
  const now = useNow(SLA_TICK_MS)
  if (!sla?.policyName) return <span className="request-sla">{t('requests.noSla')}</span>
  const active = sla.timers.filter((x) => !x.pausedAt)
  const nearest = active[0] ?? sla.timers[0]
  const { state, left } = nearest ? slaState(nearest, now) : { state: 'ok' as SlaState, left: 0 }
  const text = !nearest
    ? t('sla.nothingDue')
    : state === 'paused'
      ? t('sla.paused')
      : `${t(`sla.metricShort.${nearest.metric}`)}: ${left < 0 ? t('sla.overdue', { time: formatDuration(-left) }) : t('sla.left', { time: formatDuration(left) })}`
  return (
    <Tooltip title={<TicketSlaBlock sla={sla} />} color="#fff">
      <span className={`request-sla request-sla-${nearest ? state : 'none'}`} tabIndex={0}>
        {state === 'paused' && <PauseCircleOutlined />} SLA · {text}
      </span>
    </Tooltip>
  )
}
