import { App as AntApp, Button, Card, Checkbox, Form, Input, Popconfirm, Space, Spin, Typography } from 'antd'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate, useParams } from 'react-router'
import { settingsApi, type SlaMetric, type SlaPolicyInput } from '../../api/settings'
import { PRIORITIES, type TicketPriority } from '../../api/tickets'
import { Page } from '../../layout/Page'
import { errorText } from '../../settings/errors'
import { formatDuration, parseDuration } from '../../sla'

const METRICS: SlaMetric[] = ['FirstReply', 'NextReply', 'Resolution']
const NAME_MAX_LENGTH = 255

type Cells = Record<string, string>
const cellKey = (metric: SlaMetric, priority: TicketPriority) => `${metric}:${priority}`

/**
 * Политика SLA — как страница политики в Usedesk: название, флажки, таблица «метрика × приоритет».
 * Время — «15m», «1h 30m», «2d» (или «15м», «2ч»); пусто — метрика не измеряется.
 */
export function SlaPolicyPage() {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const { policyId } = useParams()
  const isNew = !policyId || policyId === 'new'
  const policy = useQuery({ queryKey: ['sla', policyId], queryFn: () => settingsApi.slaPolicy(policyId!), enabled: !isNew })
  const [form] = Form.useForm<Omit<SlaPolicyInput, 'targets'>>()
  const [cells, setCells] = useState<Cells>({})
  const [invalid, setInvalid] = useState<string[]>([])

  useEffect(() => {
    if (isNew) {
      form.setFieldsValue({ name: '', isEnabled: true, isDefault: false, useWorkingHours: false, countNotes: false, byAssignee: false })
      setCells({})
    } else if (policy.data) {
      form.setFieldsValue(policy.data)
      setCells(Object.fromEntries(policy.data.targets.map((x) => [cellKey(x.metric, x.priority), formatDuration(x.seconds, true)])))
    }
  }, [isNew, policy.data, form])

  const save = useMutation({
    mutationFn: (input: SlaPolicyInput) => (isNew ? settingsApi.createSlaPolicy(input) : settingsApi.updateSlaPolicy(policyId!, input)),
    onSuccess: (saved) => {
      void queryClient.invalidateQueries({ queryKey: ['sla'] })
      message.success(t('settings.saved'))
      if (isNew) navigate(`/settings/sla/${saved.id}`, { replace: true })
    },
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })
  const remove = useMutation({
    mutationFn: () => settingsApi.deleteSlaPolicy(policyId!),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['sla'] })
      navigate('/settings/sla')
    },
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })

  const submit = (values: Omit<SlaPolicyInput, 'targets'>) => {
    const bad = Object.entries(cells).filter(([, v]) => v.trim() && parseDuration(v) === null).map(([k]) => k)
    setInvalid(bad)
    if (bad.length) {
      message.error(t('sla.badTime'))
      return
    }
    const targets = METRICS.flatMap((metric) =>
      PRIORITIES.flatMap((priority) => {
        const seconds = parseDuration(cells[cellKey(metric, priority)] ?? '')
        return seconds ? [{ metric, priority, seconds }] : []
      }),
    )
    save.mutate({ ...values, targets })
  }

  const title = isNew ? t('sla.create') : policy.data?.name ?? ''
  const crumbs = [{ title: t('nav.settings') }, { title: t('nav.sla'), to: '/settings/sla' }, { title }]
  if (!isNew && !policy.data) return <Page crumbs={crumbs}>{policy.isLoading ? <Spin /> : null}</Page>

  return (
    <Page crumbs={crumbs}>
      <Card>
        <Form form={form} layout="vertical" onFinish={submit} requiredMark={false}>
          <Form.Item name="name" label={t('sla.name')} rules={[{ required: true, whitespace: true, max: NAME_MAX_LENGTH }]}>
            <Input />
          </Form.Item>
          <Form.Item name="isEnabled" valuePropName="checked" noStyle>
            <Checkbox disabled={policy.data?.isDefault}>{t('sla.enabled')}</Checkbox>
          </Form.Item>
          <div className="sla-checks">
            <Form.Item name="isDefault" valuePropName="checked" noStyle>
              <Checkbox disabled={policy.data?.isDefault}>{t('sla.isDefault')}</Checkbox>
            </Form.Item>
            <Form.Item name="useWorkingHours" valuePropName="checked" noStyle>
              <Checkbox>{t('sla.useWorkingHours')}</Checkbox>
            </Form.Item>
            <Form.Item name="countNotes" valuePropName="checked" noStyle>
              <Checkbox>{t('sla.countNotes')}</Checkbox>
            </Form.Item>
            <Form.Item name="byAssignee" valuePropName="checked" noStyle>
              <Checkbox>{t('sla.byAssignee')}</Checkbox>
            </Form.Item>
          </div>

          <div className="sla-matrix">
            <div />
            {PRIORITIES.map((p) => (
              <Typography.Title key={p} level={4}>
                {t(`ticket.priority.${p}`)}
              </Typography.Title>
            ))}
            {METRICS.map((metric) => (
              <div key={metric} style={{ display: 'contents' }}>
                <div className="sla-metric">
                  <Typography.Title level={4}>{t(`sla.metric.${metric}`)}</Typography.Title>
                  <Typography.Text type="secondary">{t(`sla.metricHelp.${metric}`)}</Typography.Text>
                </div>
                {PRIORITIES.map((priority) => {
                  const key = cellKey(metric, priority)
                  return (
                    <Input
                      key={key}
                      size="large"
                      className="sla-time"
                      placeholder={t('sla.time')}
                      status={invalid.includes(key) ? 'error' : undefined}
                      aria-label={`${t(`sla.metric.${metric}`)}: ${t(`ticket.priority.${priority}`)}`}
                      value={cells[key] ?? ''}
                      onChange={(e) => setCells((c) => ({ ...c, [key]: e.target.value }))}
                    />
                  )
                })}
              </div>
            ))}
          </div>
          <Typography.Paragraph type="secondary" className="sla-time-help">
            {t('sla.timeHelp')}
          </Typography.Paragraph>

          <Space>
            <Button type="primary" htmlType="submit" loading={save.isPending}>
              {t('settings.save')}
            </Button>
            {!isNew && !policy.data?.isDefault && (
              <Popconfirm title={t('sla.deleteConfirm')} onConfirm={() => remove.mutate()} okButtonProps={{ danger: true }}>
                <Button danger loading={remove.isPending}>
                  {t('sla.delete')}
                </Button>
              </Popconfirm>
            )}
          </Space>
        </Form>
      </Card>
    </Page>
  )
}
