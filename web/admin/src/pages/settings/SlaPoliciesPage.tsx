import { App as AntApp, Button, Card, Empty, Spin, Tag, Typography } from 'antd'
import { EditOutlined, HolderOutlined } from '@ant-design/icons'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useNavigate } from 'react-router'
import { settingsApi, type SlaPolicy } from '../../api/settings'
import { Page } from '../../layout/Page'
import { errorText } from '../../settings/errors'

/**
 * Политики SLA — как раздел «SLA» в Usedesk: описание, «Создать», политика по умолчанию отдельно и остальные
 * политики списком (порядок — перетаскиванием).
 */
export function SlaPoliciesPage() {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const policies = useQuery({ queryKey: ['sla'], queryFn: settingsApi.slaPolicies })
  const [dragged, setDragged] = useState<string | null>(null)
  const reorder = useMutation({
    mutationFn: settingsApi.reorderSlaPolicies,
    onSuccess: (list) => queryClient.setQueryData(['sla'], list),
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })

  const all = policies.data ?? []
  const byDefault = all.filter((p) => p.isDefault)
  const others = all.filter((p) => !p.isDefault)

  const drop = (target: SlaPolicy) => {
    if (!dragged || dragged === target.id) return
    const ids = others.map((p) => p.id).filter((id) => id !== dragged)
    ids.splice(ids.indexOf(target.id), 0, dragged)
    setDragged(null)
    reorder.mutate(ids)
  }

  const row = (p: SlaPolicy, draggable: boolean) => (
    <div
      key={p.id}
      className="sla-policy-row"
      draggable={draggable}
      onDragStart={() => setDragged(p.id)}
      onDragOver={(e) => draggable && e.preventDefault()}
      onDrop={() => draggable && drop(p)}
    >
      <span className="sla-policy-handle">{draggable && <HolderOutlined />}</span>
      <Link to={`/settings/sla/${p.id}`} className="sla-policy-name">
        {p.name}
      </Link>
      {!p.isEnabled && <Tag>{t('sla.disabled')}</Tag>}
      <Button type="text" size="small" icon={<EditOutlined />} aria-label={t('sla.edit')} onClick={() => navigate(`/settings/sla/${p.id}`)} />
    </div>
  )

  return (
    <Page
      crumbs={[{ title: t('nav.settings') }, { title: t('nav.sla') }]}
      extra={
        <Button type="primary" onClick={() => navigate('/settings/sla/new')}>
          {t('sla.create')}
        </Button>
      }
    >
      <Card>
        <Typography.Paragraph type="secondary" className="sla-description">
          {t('sla.description')}
        </Typography.Paragraph>
        {policies.isLoading ? (
          <Spin />
        ) : (
          <>
            <Typography.Title level={4}>{t('sla.defaultPolicy')}</Typography.Title>
            {byDefault.length ? byDefault.map((p) => row(p, false)) : <Typography.Text type="warning">{t('sla.noDefault')}</Typography.Text>}
            <Typography.Title level={4} style={{ marginTop: 24 }}>
              {t('sla.otherPolicies')}
            </Typography.Title>
            {others.length ? others.map((p) => row(p, true)) : <Empty description={t('sla.noPolicies')} />}
          </>
        )}
      </Card>
    </Page>
  )
}
