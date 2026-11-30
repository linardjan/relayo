import { App as AntApp, Checkbox, Input, Select, Typography } from 'antd'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { fieldsApi, type TicketFieldCard } from '../api/fields'
import { errorText } from '../settings/errors'

/** Ключ запроса полей тикета: его же перечитывает realtime при изменении тикета. */
export const ticketFieldsKey = (ticketId: string) => ['ticket-card-fields', ticketId]

/**
 * Доп. поля тикета: подходящие тикету по условиям показа. Значение сохраняется сразу (текст — по Enter или уходу
 * из поля); ответ сервера — новый набор полей: выбор в родительском поле может открыть дочернее.
 */
export function TicketFields({ ticketId, inline }: { ticketId: string; inline?: boolean }) {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const queryClient = useQueryClient()
  const { data } = useQuery({ queryKey: ticketFieldsKey(ticketId), queryFn: () => fieldsApi.card(ticketId) })
  const save = useMutation({
    mutationFn: ({ fieldId, value }: { fieldId: string; value: string | null }) => fieldsApi.setValue(ticketId, fieldId, value),
    onSuccess: (fields) => queryClient.setQueryData(ticketFieldsKey(ticketId), fields),
    onError: (e) => {
      message.error(errorText(e, t('fields.saveFailed')))
      void queryClient.invalidateQueries({ queryKey: ticketFieldsKey(ticketId) })
    },
  })

  if (!data?.length) return inline ? <Typography.Text type="secondary">{t('fields.noneForTicket')}</Typography.Text> : null
  return (
    <div className={inline ? 'ticket-fields inline' : 'ticket-fields'}>
      {data.map((field) => (
        <label key={field.id} className="ticket-field">
          <span className="ticket-field-label">
            {field.name}
            {field.isRequired && <span className="ticket-field-required">*</span>}
          </span>
          <FieldControl field={field} onChange={(value) => save.mutate({ fieldId: field.id, value })} />
        </label>
      ))}
    </div>
  )
}

function FieldControl({ field, onChange }: { field: TicketFieldCard; onChange: (value: string | null) => void }) {
  const { t } = useTranslation()
  switch (field.type) {
    case 'Checkbox':
      return <Checkbox disabled={field.isReadOnly} checked={field.value === 'true'} onChange={(e) => onChange(e.target.checked ? 'true' : null)} />
    case 'Text':
      // key: после сохранения или правки другим сотрудником поле показывает новое значение.
      return <TextControl key={field.value ?? ''} value={field.value} onChange={onChange} disabled={field.isReadOnly} />
    default:
      return (
        <Select
          size="small"
          allowClear
          showSearch
          optionFilterProp="label"
          placeholder={t('fields.notSet')}
          disabled={field.isReadOnly}
          value={field.value ?? undefined}
          onChange={(v?: string) => onChange(v ?? null)}
          options={field.options.map((o) => ({ value: o.id, label: o.name }))}
          popupMatchSelectWidth={false}
          style={{ width: '100%' }}
        />
      )
  }
}

function TextControl({ value, onChange, disabled }: { value: string | null; onChange: (value: string | null) => void; disabled: boolean }) {
  const { t } = useTranslation()
  const [text, setText] = useState(value ?? '')
  const commit = () => {
    if (text.trim() !== (value ?? '')) onChange(text.trim() || null)
  }
  return (
    <Input
      size="small"
      value={text}
      maxLength={255}
      disabled={disabled}
      placeholder={t('fields.notSet')}
      onChange={(e) => setText(e.target.value)}
      onBlur={commit}
      onPressEnter={commit}
    />
  )
}
