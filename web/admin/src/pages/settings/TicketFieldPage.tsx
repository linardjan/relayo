import { App as AntApp, Button, Checkbox, Empty, Form, Input, Popconfirm, Select, Space, Spin, Tooltip, Typography } from 'antd'
import { HolderOutlined, MinusOutlined, PlusOutlined, SortAscendingOutlined, SortDescendingOutlined } from '@ant-design/icons'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate, useParams } from 'react-router'
import { fieldsApi, type TicketFieldInput } from '../../api/fields'
import { settingsApi } from '../../api/settings'
import { Page, SectionCard, SoonTag } from '../../layout/Page'
import { errorText } from '../../settings/errors'
import { ConditionGroup } from '../automation/RulePage'

/** Вид поля в форме. Вложенный список — список с родительским списком. */
type Kind = 'Text' | 'List' | 'Checkbox' | 'Nested'
type Option = TicketFieldInput['options'][number]

const blank: TicketFieldInput = {
  name: '',
  type: 'List',
  isActive: true,
  isHidden: false,
  isRequired: false,
  isReadOnly: false,
  agentGroupIds: [],
  parentFieldId: null,
  conditions: { all: [], any: [] },
  options: [],
}

/**
 * Доп. поле — раскладка Usedesk «Редактирование поля»: вид и ID, заголовок, маска (у текста) или значения (у списка),
 * флажки с пояснениями, группы агентов, «Enable if» с «All conditions» и «Any condition», «Save» и «Delete».
 */
export function TicketFieldPage() {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const { fieldId } = useParams()
  const isNew = fieldId === undefined
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const field = useQuery({ queryKey: ['ticket-field', fieldId], queryFn: () => fieldsApi.get(fieldId!), enabled: !isNew })
  const all = useQuery({ queryKey: ['ticket-fields'], queryFn: fieldsApi.list })
  const groups = useQuery({ queryKey: ['groups'], queryFn: settingsApi.groups })
  const [draft, setDraft] = useState<TicketFieldInput>(blank)
  const [kind, setKind] = useState<Kind>('List')

  useEffect(() => {
    if (field.data) {
      const f = field.data
      setDraft({
        name: f.name,
        type: f.type,
        isActive: f.isActive,
        isHidden: f.isHidden,
        isRequired: f.isRequired,
        isReadOnly: f.isReadOnly,
        agentGroupIds: f.agentGroupIds,
        parentFieldId: f.parentFieldId,
        conditions: f.conditions,
        options: f.options.map((o) => ({ id: o.id, name: o.name, isHidden: o.isHidden })),
      })
      setKind(f.type === 'List' && f.parentFieldId ? 'Nested' : f.type)
    }
  }, [field.data])

  const set = (patch: Partial<TicketFieldInput>) => setDraft((d) => ({ ...d, ...patch }))
  const chooseKind = (k: Kind) => {
    setKind(k)
    set({ type: k === 'Nested' ? 'List' : k, parentFieldId: k === 'Nested' ? draft.parentFieldId : null })
  }

  const save = useMutation({
    mutationFn: () => {
      if (kind === 'Nested' && !draft.parentFieldId) throw new Error(t('fields.parentRequired'))
      return isNew ? fieldsApi.create(draft) : fieldsApi.update(fieldId, draft)
    },
    onSuccess: (saved) => {
      void queryClient.invalidateQueries({ queryKey: ['ticket-fields'] })
      queryClient.setQueryData(['ticket-field', saved.id], saved)
      message.success(t('settings.saved'))
      if (isNew) navigate(`/settings/fields/${saved.id}`, { replace: true })
    },
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })
  const remove = useMutation({
    mutationFn: () => fieldsApi.remove(fieldId!),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['ticket-fields'] })
      message.success(t('fields.deleted'))
      navigate('/settings/fields')
    },
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })

  const crumbs = [
    { title: t('nav.settings') },
    { title: t('nav.fields'), to: '/settings/fields' },
    { title: isNew ? t('fields.new') : (field.data?.name ?? t('fields.edit')) },
  ]
  if (!isNew && field.isLoading) return <Page crumbs={crumbs}><Spin style={{ margin: 48 }} /></Page>
  if (!isNew && !field.data) return <Page crumbs={crumbs}><Empty description={t('fields.notFound')} /></Page>

  const isList = kind === 'List' || kind === 'Nested'
  // Родителем вложенного списка может быть только список (и не само поле).
  const parents = (all.data ?? []).filter((f) => f.id !== fieldId && f.type === 'List')
  // Тип хранится у значений тикетов: у созданного поля меняется только «список» ↔ «вложенный список».
  const kinds: Kind[] = isNew ? ['Text', 'List', 'Checkbox', 'Nested'] : isList ? ['List', 'Nested'] : [kind]

  return (
    <Page crumbs={crumbs}>
      <SectionCard title={isNew ? t('fields.new') : t('fields.edit')}>
        <Form layout="vertical" colon={false} style={{ maxWidth: 900 }}>
          <div className="field-meta">
            {field.data?.usedeskId && <span>Usedesk ID: {field.data.usedeskId} – </span>}
            <Select
              variant="borderless"
              value={kind}
              disabled={kinds.length === 1}
              onChange={chooseKind}
              options={kinds.map((k) => ({ value: k, label: t(`fields.types.${k}`) }))}
              popupMatchSelectWidth={false}
              aria-label={t('fields.type')}
            />
          </div>

          {fieldId && (
            <Typography.Paragraph type="secondary" style={{ fontSize: 12, marginTop: -4 }}>
              {t('fields.variable')} <Typography.Text code copyable>{`{field:${fieldId}}`}</Typography.Text>
            </Typography.Paragraph>
          )}

          <Form.Item label={t(isList ? 'fields.listTitle' : 'fields.title')} required>
            <Input value={draft.name} maxLength={255} onChange={(e) => set({ name: e.target.value })} />
          </Form.Item>

          {kind === 'Nested' && (
            <Form.Item label={t('fields.parent')} required extra={t('fields.parentHelp')}>
              <Select
                showSearch
                optionFilterProp="label"
                placeholder={t('fields.chooseParent')}
                value={draft.parentFieldId ?? undefined}
                onChange={(v: string) => set({ parentFieldId: v })}
                options={parents.map((f) => ({ value: f.id, label: f.name }))}
              />
            </Form.Item>
          )}

          {kind === 'Text' && (
            <Form.Item label={<>{t('fields.mask')} <SoonTag /></>}>
              <Input disabled />
            </Form.Item>
          )}

          {isList && <OptionsEditor options={draft.options} onChange={(options) => set({ options })} />}

          <div className="field-checks">
            <Check checked={draft.isActive} onChange={(isActive) => set({ isActive })} label={t('fields.active')} />
            <Check checked={draft.isRequired} onChange={(isRequired) => set({ isRequired })} label={t('fields.required')} hint={t('fields.requiredHint')} />
            <Check label={t('fields.addTag')} hint={t('fields.addTagHint')} soon />
            <Check label={t('fields.asFilter')} hint={t('fields.asFilterHint')} soon />
            <Check checked={draft.isHidden} onChange={(isHidden) => set({ isHidden })} label={t('fields.hidden')} hint={t('fields.hiddenHint')} />
            <Check checked={draft.isReadOnly} onChange={(isReadOnly) => set({ isReadOnly })} label={t('fields.readOnly')} hint={t('fields.readOnlyHint')} />
            <Check label={t('fields.inTicketInterface')} soon />
          </div>

          <Form.Item label={t('fields.groups')} tooltip={t('fields.groupsHelp')}>
            <Select
              mode="multiple"
              allowClear
              style={{ maxWidth: 420 }}
              placeholder={t('fields.allGroups')}
              value={draft.agentGroupIds}
              onChange={(agentGroupIds: string[]) => set({ agentGroupIds })}
              options={(groups.data ?? [])
                .filter((g) => !g.isDeleted || draft.agentGroupIds.includes(g.id))
                .map((g) => ({ value: g.id, label: g.name }))}
              optionFilterProp="label"
            />
          </Form.Item>
        </Form>

        <Typography.Title level={5} style={{ fontWeight: 400, marginTop: 8 }}>
          {t('fields.enableIf')}
        </Typography.Title>
        <ConditionGroup
          title={t('rules.allConditions')}
          items={draft.conditions.all}
          onChange={(items) => set({ conditions: { ...draft.conditions, all: items } })}
          exclude={['message_text']}
          excludeFieldId={fieldId}
        />
        <ConditionGroup
          title={t('rules.anyCondition')}
          items={draft.conditions.any}
          onChange={(items) => set({ conditions: { ...draft.conditions, any: items } })}
          exclude={['message_text']}
          excludeFieldId={fieldId}
        />
      </SectionCard>

      <Space>
        <Button type="primary" onClick={() => save.mutate()} loading={save.isPending}>
          {t('settings.save')}
        </Button>
        {!isNew && (
          <Popconfirm title={t('fields.deleteConfirm')} description={t('fields.deleteHelp')} onConfirm={() => remove.mutate()} okButtonProps={{ danger: true }}>
            <Button danger type="primary" loading={remove.isPending}>
              {t('fields.delete')}
            </Button>
          </Popconfirm>
        )}
        <Button onClick={() => navigate('/settings/fields')}>{t('settings.cancel')}</Button>
      </Space>
    </Page>
  )
}

/** Флажок с пояснением под ним; ещё не сделанное — выключено и с пометкой «Coming soon». */
function Check({ label, hint, checked, onChange, soon }: { label: string; hint?: string; checked?: boolean; onChange?: (v: boolean) => void; soon?: boolean }) {
  return (
    <div className="field-check">
      <Checkbox checked={!!checked} disabled={soon} onChange={(e) => onChange?.(e.target.checked)}>
        {label} {soon && <SoonTag />}
      </Checkbox>
      {hint && <div className="field-check-hint">{hint}</div>}
    </div>
  )
}

/**
 * Значения списка, как в Usedesk: «+» и сортировка по алфавиту в заголовке, строки перетаскиваются за ручку.
 * Скрытое значение не предлагается сотрудникам, но остаётся у тикетов и доступно правилам.
 */
function OptionsEditor({ options, onChange }: { options: Option[]; onChange: (options: Option[]) => void }) {
  const { t } = useTranslation()
  const [dragged, setDragged] = useState<number | null>(null)
  const update = (i: number, patch: Partial<Option>) => onChange(options.map((o, j) => (j === i ? { ...o, ...patch } : o)))
  const sort = (direction: 1 | -1) => onChange([...options].sort((a, b) => direction * a.name.localeCompare(b.name, 'ru')))
  const move = (from: number, to: number) => {
    const next = [...options]
    next.splice(to, 0, ...next.splice(from, 1))
    onChange(next)
  }
  const heading: ReactNode = (
    <div className="field-values-heading">
      <span>
        {t('fields.values')} <span className="ticket-field-required">*</span>{' '}
        <Button type="text" size="small" icon={<PlusOutlined />} onClick={() => onChange([...options, { id: null, name: '', isHidden: false }])} aria-label={t('fields.addOption')} title={t('fields.addOption')} />
      </span>
      <Space size={4}>
        <Tooltip title={t('fields.sortAsc')}>
          <Button size="small" icon={<SortAscendingOutlined />} onClick={() => sort(1)} aria-label={t('fields.sortAsc')} />
        </Tooltip>
        <Tooltip title={t('fields.sortDesc')}>
          <Button size="small" icon={<SortDescendingOutlined />} onClick={() => sort(-1)} aria-label={t('fields.sortDesc')} />
        </Tooltip>
      </Space>
    </div>
  )
  return (
    <div className="field-values">
      {heading}
      {options.map((o, i) => (
        <div
          key={o.id ?? `new-${i}`}
          className={`field-option${dragged === i ? ' dragging' : ''}`}
          onDragOver={(e) => e.preventDefault()}
          onDrop={(e) => {
            e.preventDefault()
            if (dragged !== null && dragged !== i) move(dragged, i)
            setDragged(null)
          }}
        >
          <span className="field-option-handle" draggable onDragStart={() => setDragged(i)} onDragEnd={() => setDragged(null)} title={t('fields.dragOption')}>
            <HolderOutlined />
          </span>
          <Input value={o.name} maxLength={255} placeholder={t('fields.optionName')} onChange={(e) => update(i, { name: e.target.value })} />
          <Checkbox checked={o.isHidden} onChange={(e) => update(i, { isHidden: e.target.checked })}>
            {t('fields.optionHidden')}
          </Checkbox>
          <Button type="text" icon={<MinusOutlined />} onClick={() => onChange(options.filter((_, j) => j !== i))} aria-label={t('fields.removeOption')} title={t('fields.removeOption')} />
        </div>
      ))}
      <Typography.Text type="secondary" style={{ fontSize: 12 }}>
        {t('fields.optionsHelp')}
      </Typography.Text>
    </div>
  )
}
