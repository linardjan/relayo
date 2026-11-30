import { App as AntApp, Button, Card, Empty, Spin, Typography } from 'antd'
import { BarsOutlined, CheckSquareOutlined, FontSizeOutlined, HolderOutlined, UnorderedListOutlined } from '@ant-design/icons'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate } from 'react-router'
import { fieldsApi, type TicketField } from '../../api/fields'
import { Page } from '../../layout/Page'
import { errorText } from '../../settings/errors'

/** Значок вида поля в списке, как в Usedesk: текст, список, флажок, вложенный список. */
export function FieldTypeIcon({ field }: { field: Pick<TicketField, 'type' | 'parentFieldId'> }) {
  if (field.type === 'Text') return <FontSizeOutlined />
  if (field.type === 'Checkbox') return <CheckSquareOutlined />
  return field.parentFieldId ? <BarsOutlined /> : <UnorderedListOutlined />
}

/**
 * Доп. поля — раскладка Usedesk «Дополнительные поля»: пояснение о видах полей, заголовок «Active fields» с кнопкой
 * «Create», ниже поля в порядке карточки тикета (порядок — перетаскиванием).
 */
export function TicketFieldsPage() {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const { data, isLoading } = useQuery({ queryKey: ['ticket-fields'], queryFn: fieldsApi.list })
  const [dragged, setDragged] = useState<string | null>(null)
  const [over, setOver] = useState<string | null>(null)

  const reorder = useMutation({
    mutationFn: fieldsApi.reorder,
    onMutate: (order) =>
      queryClient.setQueryData<TicketField[]>(['ticket-fields'], (old) =>
        old ? order.map((id) => old.find((f) => f.id === id)!).filter(Boolean) : old,
      ),
    onSuccess: (fields) => queryClient.setQueryData(['ticket-fields'], fields),
    onError: (e) => {
      message.error(errorText(e, t('settings.saveFailed')))
      void queryClient.invalidateQueries({ queryKey: ['ticket-fields'] })
    },
  })

  const move = (from: string, to: string) => {
    const ids = (data ?? []).map((f) => f.id)
    ids.splice(ids.indexOf(to), 0, ...ids.splice(ids.indexOf(from), 1))
    reorder.mutate(ids)
  }

  return (
    <Page crumbs={[{ title: t('nav.settings') }, { title: t('nav.fields') }]}>
      <Card>
        <div className="fields-intro">
          <p>{t('fields.intro')}</p>
          <ol>
            {(['Text', 'List', 'Checkbox', 'Nested'] as const).map((k) => (
              <li key={k}>{t(`fields.introTypes.${k}`)}</li>
            ))}
          </ol>
          <p>{t('fields.introRequired')}</p>
        </div>

        <div className="fields-heading">
          <Typography.Title level={4} style={{ margin: 0, fontWeight: 400 }}>
            {t('fields.activeFields')}
          </Typography.Title>
          <Button type="primary" onClick={() => navigate('/settings/fields/new')}>
            {t('fields.create')}
          </Button>
        </div>

        {isLoading ? (
          <Spin style={{ margin: 24 }} />
        ) : !data?.length ? (
          <Empty description={t('fields.empty')} />
        ) : (
          data.map((field) => (
            <div
              key={field.id}
              className={`field-row${field.isActive ? '' : ' muted'}${over === field.id && dragged !== field.id ? ' drop-target' : ''}`}
              draggable
              onDragStart={(e) => {
                setDragged(field.id)
                e.dataTransfer.effectAllowed = 'move'
              }}
              onDragOver={(e) => {
                e.preventDefault()
                setOver(field.id)
              }}
              onDragLeave={() => setOver((v) => (v === field.id ? null : v))}
              onDrop={(e) => {
                e.preventDefault()
                if (dragged && dragged !== field.id) move(dragged, field.id)
                setDragged(null)
                setOver(null)
              }}
              onDragEnd={() => {
                setDragged(null)
                setOver(null)
              }}
            >
              <span className="field-row-handle" title={t('fields.dragHint')}>
                <HolderOutlined />
              </span>
              <span className="field-row-type" title={t(`fields.types.${field.type === 'List' && field.parentFieldId ? 'Nested' : field.type}`)}>
                <FieldTypeIcon field={field} />
              </span>
              <button type="button" className="field-row-name" onClick={() => navigate(`/settings/fields/${field.id}`)}>
                {field.name}
                {field.isRequired && <span className="ticket-field-required"> *</span>}
                {!field.isActive && <span className="field-row-note"> ({t('fields.inactive')})</span>}
                {field.isHidden && <span className="field-row-note"> ({t('fields.hiddenShort')})</span>}
                {field.usedeskId && <span className="field-row-note"> (Usedesk ID: {field.usedeskId})</span>}
              </button>
            </div>
          ))
        )}
      </Card>
    </Page>
  )
}
