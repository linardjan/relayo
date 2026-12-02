import { Alert, App as AntApp, Button, Checkbox, Collapse, Empty, Form, Input, InputNumber, Popconfirm, Select, Space, Spin, TimePicker, Typography } from 'antd'
import dayjs from 'dayjs'
import { MinusOutlined, PlusOutlined } from '@ant-design/icons'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate, useParams } from 'react-router'
import {
  actionTypes,
  conditionFields,
  fieldChanged,
  fieldCondition,
  MESSAGE_AUTHORS,
  rulesApi,
  setField,
  triggerTypes,
  type RuleAction,
  type RuleCondition,
  type RuleInput,
  type HttpRequestConfig,
  type RuleTrigger,
  type ValueKind,
} from '../../api/automation'
import { fieldsApi, type TicketField } from '../../api/fields'
import { companiesApi } from '../../api/companies'
import { settingsApi } from '../../api/settings'
import { PRIORITIES, ticketsApi } from '../../api/tickets'
import { formatDateTime } from '../../format'
import { Page, SectionCard } from '../../layout/Page'
import { errorText } from '../../settings/errors'

const blank: RuleInput = {
  name: '',
  description: null,
  isEnabled: true,
  isManual: false,
  useWordForms: false,
  ignoreHtml: true,
  stopProcessing: false,
  ignoreRuleChanges: false,
  definition: { whenAll: [{ type: 'client_message' }], whenAny: [], whatAll: [], whatAny: [], actions: [{ type: 'send_message', value: '' }] },
}

const newCondition = (): RuleCondition => ({ field: 'channel_type', operator: 'eq', value: null })

/**
 * Правило: «When» — события, «What» — условия, «Do» — действия (п. 3.6 ТЗ).
 * В «All conditions» должны выполниться все строки, в «Any condition» — хотя бы одна.
 */
export function RulePage() {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const { ruleId } = useParams()
  const isNew = ruleId === undefined
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const rule = useQuery({ queryKey: ['rule', ruleId], queryFn: () => rulesApi.get(ruleId!), enabled: !isNew })
  const [draft, setDraft] = useState<RuleInput>(blank)

  useEffect(() => {
    if (rule.data) {
      const { id: _id, createdAt: _c, updatedAt: _u, revisions: _r, ...input } = rule.data
      setDraft(input)
    }
  }, [rule.data])

  const set = (patch: Partial<RuleInput>) => setDraft((d) => ({ ...d, ...patch }))
  const setDef = (patch: Partial<RuleInput['definition']>) => setDraft((d) => ({ ...d, definition: { ...d.definition, ...patch } }))

  const save = useMutation({
    mutationFn: () => (isNew ? rulesApi.create(draft) : rulesApi.update(ruleId, draft)),
    onSuccess: (saved) => {
      void queryClient.invalidateQueries({ queryKey: ['rules'] })
      queryClient.setQueryData(['rule', saved.id], saved)
      message.success(t('settings.saved'))
      if (isNew) navigate(`/automation/rules/${saved.id}`, { replace: true })
    },
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })
  const remove = useMutation({
    mutationFn: () => rulesApi.remove(ruleId!),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['rules'] })
      message.success(t('rules.deleted'))
      navigate('/automation/rules')
    },
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })

  const crumbs = [
    { title: t('nav.automation') },
    { title: t('nav.rules'), to: '/automation/rules' },
    { title: isNew ? t('rules.new') : t('rules.edit') },
  ]
  if (!isNew && rule.isLoading) return <Page crumbs={crumbs}><Spin style={{ margin: 48 }} /></Page>
  if (!isNew && !rule.data) return <Page crumbs={crumbs}><Empty description={t('rules.notFound')} /></Page>

  const d = draft.definition
  return (
    <Page crumbs={crumbs}>
      <Alert type="info" showIcon title={t('rules.engineNote')} />

      <div className="rule-top">
        <Form layout="horizontal" labelCol={{ flex: '110px' }} wrapperCol={{ flex: 1 }} colon={false}>
          <Form.Item label={t('rules.name')} required>
            <Input value={draft.name} maxLength={200} onChange={(e) => set({ name: e.target.value })} />
          </Form.Item>
          <Form.Item label={t('rules.description')}>
            <Input.TextArea
              value={draft.description ?? ''}
              autoSize={{ minRows: 3, maxRows: 10 }}
              maxLength={4000}
              onChange={(e) => set({ description: e.target.value })}
            />
          </Form.Item>
          <Form.Item label=" ">
            <div className="rule-flags">
              <Checkbox checked={draft.isEnabled} onChange={(e) => set({ isEnabled: e.target.checked })}>
                {t('rules.enabled')}
              </Checkbox>
              <Checkbox checked={draft.isManual} onChange={(e) => set({ isManual: e.target.checked })}>
                {t('rules.manual')}
              </Checkbox>
              <Checkbox checked={draft.stopProcessing} onChange={(e) => set({ stopProcessing: e.target.checked })}>
                {t('rules.stopProcessing')}
              </Checkbox>
              <Checkbox checked={draft.ignoreRuleChanges} onChange={(e) => set({ ignoreRuleChanges: e.target.checked })}>
                {t('rules.ignoreRuleChanges')}
              </Checkbox>
              <Checkbox checked={draft.useWordForms} onChange={(e) => set({ useWordForms: e.target.checked })}>
                {t('rules.useWordForms')}
              </Checkbox>
              <Checkbox checked={draft.ignoreHtml} onChange={(e) => set({ ignoreHtml: e.target.checked })}>
                {t('rules.ignoreHtml')}
              </Checkbox>
            </div>
          </Form.Item>
        </Form>
      </div>

      <SectionCard title={t('rules.when')}>
        <TriggerGroup title={t('rules.allConditions')} items={d.whenAll} onChange={(whenAll) => setDef({ whenAll })} />
        <TriggerGroup title={t('rules.anyCondition')} items={d.whenAny} onChange={(whenAny) => setDef({ whenAny })} />
      </SectionCard>

      <SectionCard title={t('rules.what')}>
        <ConditionGroup title={t('rules.allConditions')} items={d.whatAll} onChange={(whatAll) => setDef({ whatAll })} />
        <ConditionGroup title={t('rules.anyCondition')} items={d.whatAny} onChange={(whatAny) => setDef({ whatAny })} />
      </SectionCard>

      <SectionCard title={t('rules.do')}>
        {d.actions.map((action, i) => (
          <Row key={i} onRemove={() => setDef({ actions: d.actions.filter((_, j) => j !== i) })}>
            <ActionEditor
              action={action}
              onChange={(a) => setDef({ actions: d.actions.map((x, j) => (j === i ? a : x)) })}
            />
          </Row>
        ))}
        <AddButton onClick={() => setDef({ actions: [...d.actions, { type: 'send_message', value: '' }] })}>
          {t('rules.addAction')}
        </AddButton>
      </SectionCard>

      {rule.data && (
        <Collapse
          className="rule-history"
          items={[
            {
              key: 'history',
              label: t('rules.history'),
              children: rule.data.revisions.length ? (
                rule.data.revisions.map((r) => (
                  <div key={r.id} className="rule-revision">
                    <Typography.Text type="secondary">{formatDateTime(r.createdAt)}</Typography.Text>
                    <Typography.Text strong>{r.userName}</Typography.Text>
                    <Typography.Text>{r.summary}</Typography.Text>
                  </div>
                ))
              ) : (
                <Typography.Text type="secondary">{t('rules.noHistory')}</Typography.Text>
              ),
            },
          ]}
        />
      )}

      <Space>
        <Button type="primary" onClick={() => save.mutate()} loading={save.isPending}>
          {t('settings.save')}
        </Button>
        {!isNew && (
          <Popconfirm title={t('rules.deleteConfirm')} onConfirm={() => remove.mutate()} okButtonProps={{ danger: true }}>
            <Button danger type="primary" loading={remove.isPending}>
              {t('rules.delete')}
            </Button>
          </Popconfirm>
        )}
        <Button onClick={() => navigate('/automation/rules')}>{t('settings.cancel')}</Button>
      </Space>
    </Page>
  )
}

function Row({ children, onRemove }: { children: React.ReactNode; onRemove: () => void }) {
  const { t } = useTranslation()
  return (
    <div className="rule-item">
      <div className="rule-item-fields">{children}</div>
      <Button color="gold" variant="solid" icon={<MinusOutlined />} onClick={onRemove} aria-label={t('rules.remove')} title={t('rules.remove')} />
    </div>
  )
}

function AddButton({ onClick, children }: { onClick: () => void; children: React.ReactNode }) {
  return (
    <Button color="green" variant="solid" icon={<PlusOutlined />} onClick={onClick}>
      {children}
    </Button>
  )
}

/** Доп. поля для выбора в событиях, условиях и действиях (одни и те же данные, кэш общий). */
function useTicketFields() {
  return useQuery({ queryKey: ['ticket-fields'], queryFn: fieldsApi.list, staleTime: 30_000 }).data ?? []
}

/** Доп. поле в общем списке типов: «tf:<id>». */
const fieldKey = (id?: string | null) => `tf:${id ?? ''}`
const parseFieldKey = (v: string) => (v.startsWith('tf:') ? v.slice(3) || null : undefined)

function TriggerGroup({ title, items, onChange }: { title: string; items: RuleTrigger[]; onChange: (items: RuleTrigger[]) => void }) {
  const { t } = useTranslation()
  const fields = useTicketFields()
  return (
    <div className="rule-group">
      <div className="rule-subhead">{title}</div>
      {items.map((item, i) => {
        const type = triggerTypes.find((x) => x.type === item.type)
        const update = (patch: Partial<RuleTrigger>) => onChange(items.map((x, j) => (j === i ? { ...x, ...patch } : x)))
        return (
          <Row key={i} onRemove={() => onChange(items.filter((_, j) => j !== i))}>
            <Select
              value={item.type}
              onChange={(v) =>
                update({ type: v, minutes: triggerTypes.find((x) => x.type === v)?.hasMinutes ? (item.minutes ?? 15) : null, fieldId: null, from: null, to: null })
              }
              options={triggerTypes.map((x) => ({ value: x.type, label: t(`rules.triggers.${x.type}`) }))}
            />
            {type?.hasMinutes ? (
              <Space.Compact>
                <InputNumber min={1} max={10080} value={item.minutes ?? undefined} onChange={(v) => update({ minutes: v ?? null })} style={{ width: 120 }} />
                <Button disabled tabIndex={-1} style={{ color: 'rgba(0,0,0,0.65)', cursor: 'default' }}>
                  {t('ldap.minutes')}
                </Button>
              </Space.Compact>
            ) : item.type === fieldChanged ? (
              <Select
                value={item.fieldId ?? ''}
                onChange={(v) => update({ fieldId: v || null, from: null, to: null })}
                showSearch
                optionFilterProp="label"
                options={[{ value: '', label: t('rules.anyField') }, ...fields.map((f) => ({ value: f.id, label: f.name }))]}
              />
            ) : (
              <span />
            )}
            {item.type === fieldChanged && item.fieldId ? (
              // «Было» и «стало» (как в Usedesk): пусто — любое значение.
              <div className="rule-field-change">
                {(['from', 'to'] as const).map((key) => (
                  <FieldValueInput
                    key={key}
                    field={fields.find((f) => f.id === item.fieldId)}
                    value={item[key] ?? null}
                    onChange={(v) => update({ [key]: v || null })}
                    noneLabel={t('rules.fieldEmpty')}
                    prefix={t(`rules.field${key === 'from' ? 'From' : 'To'}`)}
                    anyLabel={t('rules.anyValue')}
                  />
                ))}
              </div>
            ) : (
              <span />
            )}
          </Row>
        )
      })}
      <AddButton onClick={() => onChange([...items, { type: 'client_message' }])}>{t('rules.addCondition')}</AddButton>
    </div>
  )
}

/**
 * Условия «What». Доп. поля — прямо в списке условий («Ticket field: Topic»). Используется и для условий показа
 * доп. поля: там <paramref name="exclude"/> убирает условия на текст сообщения, а <paramref name="excludeFieldId"/> — само поле.
 */
export function ConditionGroup({
  title,
  items,
  onChange,
  exclude = [],
  excludeFieldId,
}: {
  title: string
  items: RuleCondition[]
  onChange: (items: RuleCondition[]) => void
  exclude?: string[]
  excludeFieldId?: string
}) {
  const { t } = useTranslation()
  const fields = useTicketFields().filter((f) => f.id !== excludeFieldId)
  const plain = conditionFields.filter((x) => x.field !== fieldCondition && !exclude.includes(x.field))
  const choices = [
    ...plain.map((x) => ({ value: x.field, label: t(`rules.fields.${x.field}`) })),
    ...(fields.length
      ? [{ label: t('rules.ticketFields'), options: fields.map((f) => ({ value: fieldKey(f.id), label: `${t('rules.fieldPrefix')}: ${f.name}` })) }]
      : []),
  ]
  return (
    <div className="rule-group">
      <div className="rule-subhead">{title}</div>
      {items.map((item, i) => {
        const update = (patch: Partial<RuleCondition>) => onChange(items.map((x, j) => (j === i ? { ...x, ...patch } : x)))
        const ticketField = item.field === fieldCondition ? fields.find((f) => f.id === item.fieldId) : undefined
        const field = conditionFields.find((x) => x.field === item.field)!
        const operators = item.field === fieldCondition && ticketField?.type !== 'Text' ? ['eq', 'neq'] : field.operators
        return (
          <Row key={i} onRemove={() => onChange(items.filter((_, j) => j !== i))}>
            <Select
              value={item.field === fieldCondition ? fieldKey(item.fieldId) : item.field}
              showSearch
              optionFilterProp="label"
              onChange={(v: string) => {
                const fieldId = parseFieldKey(v)
                if (fieldId !== undefined) update({ field: fieldCondition, fieldId, operator: 'eq', value: null })
                else update({ field: v, fieldId: null, operator: conditionFields.find((x) => x.field === v)!.operators[0]!, value: null })
              }}
              options={choices}
            />
            <Select
              value={item.operator}
              onChange={(v) => update({ operator: v })}
              // У некоторых условий свои подписи операторов («кто-то в сети» / «никого»).
              options={operators.map((o) => ({ value: o, label: t([`rules.operatorsFor.${item.field}.${o}`, `rules.operators.${o}`]) }))}
            />
            {item.field === fieldCondition ? (
              <FieldValueInput field={ticketField} value={item.value} onChange={(value) => update({ value })} noneLabel={t('rules.fieldEmpty')} />
            ) : (
              <ValueInput kind={field.value} value={item.value} onChange={(value) => update({ value })} allowNone />
            )}
          </Row>
        )
      })}
      <AddButton onClick={() => onChange([...items, newCondition()])}>{t('rules.addCondition')}</AddButton>
    </div>
  )
}

function ActionEditor({ action, onChange }: { action: RuleAction; onChange: (a: RuleAction) => void }) {
  const { t } = useTranslation()
  const fields = useTicketFields().filter((f) => f.isActive)
  const kind = actionTypes.find((x) => x.type === action.type)?.value ?? 'None'
  const choices = [
    ...actionTypes.filter((x) => x.type !== setField).map((x) => ({ value: x.type, label: t(`rules.actions.${x.type}`) })),
    ...(fields.length
      ? [{ label: t('rules.ticketFields'), options: fields.map((f) => ({ value: fieldKey(f.id), label: `${t('rules.actions.set_ticket_field')}: ${f.name}` })) }]
      : []),
  ]
  return (
    <>
      <Select
        value={action.type === setField ? fieldKey(action.fieldId) : action.type}
        showSearch
        optionFilterProp="label"
        onChange={(v: string) => {
          const fieldId = parseFieldKey(v)
          onChange(fieldId !== undefined ? { type: setField, fieldId, value: null } : { type: v, value: null, fieldId: null })
        }}
        options={choices}
      />
      {action.type === 'set_subject' ? (
        <div className="rule-message">
          <Input value={action.value ?? ''} maxLength={255} placeholder={t('rules.subjectPlaceholder')} onChange={(e) => onChange({ ...action, value: e.target.value })} />
          <Typography.Text type="secondary" style={{ fontSize: 12 }}>
            {t('rules.subjectHelp')}
          </Typography.Text>
        </div>
      ) : kind === 'Text' ? (
        <div className="rule-message">
          <Input.TextArea
            value={action.value ?? ''}
            autoSize={{ minRows: 4, maxRows: 12 }}
            maxLength={10000}
            placeholder={t('rules.messagePlaceholder')}
            onChange={(e) => onChange({ ...action, value: e.target.value })}
          />
          <Typography.Text type="secondary" style={{ fontSize: 12 }}>
            {action.type === 'add_note'
              ? t('rules.noteHelp')
              : action.type === 'notify_assignee'
                ? t('rules.notifyHelp')
                : t('rules.messageHelp', {
                  menu: '{{button:Main menu}}',
                  link: '{{button:Open site;https://example.com}}',
                  interpolation: { escapeValue: false },
                })}
          </Typography.Text>
        </div>
      ) : kind === 'None' ? (
        <span />
      ) : kind === 'Reminder' ? (
        <ReminderEditor value={action.value ?? null} onChange={(value) => onChange({ ...action, value })} />
      ) : kind === 'Http' ? (
        <HttpRequestEditor value={action.value ?? null} onChange={(value) => onChange({ ...action, value })} />
      ) : kind === 'TicketField' ? (
        <FieldValueInput
          field={fields.find((f) => f.id === action.fieldId)}
          value={action.value ?? null}
          onChange={(value) => onChange({ ...action, value })}
          noneLabel={t('rules.fieldClear')}
          forAction
        />
      ) : (
        <ValueInput kind={kind} value={action.value ?? null} onChange={(value) => onChange({ ...action, value })} allowNone={action.type === 'set_group'} />
      )}
    </>
  )
}

const minutesPer = { minutes: 1, hours: 60, days: 1440 } as const
type ReminderUnit = keyof typeof minutesPer

/**
 * Когда напомнить: «через N минут / часов / дней» (after:минуты) или «в ЧЧ:ММ» (at:ЧЧ:ММ) — ближайшее такое время
 * по часовому поясу компании.
 */
function ReminderEditor({ value, onChange }: { value: string | null; onChange: (v: string) => void }) {
  const { t } = useTranslation()
  const at = value?.startsWith('at:') ? value.slice(3) : null
  const total = value?.startsWith('after:') ? Number(value.slice(6)) : null
  const [unit, setUnit] = useState<ReminderUnit>(() =>
    total && total % 1440 === 0 ? 'days' : total && total % 60 === 0 ? 'hours' : total ? 'minutes' : 'hours',
  )
  const amount = total ? total / minutesPer[unit] : null
  return (
    <div className="rule-message">
      <Space wrap>
        <Select
          value={at !== null ? 'at' : 'after'}
          onChange={(mode) => onChange(mode === 'at' ? 'at:09:00' : `after:${minutesPer[unit]}`)}
          options={[
            { value: 'after', label: t('rules.reminderAfter') },
            { value: 'at', label: t('rules.reminderAt') },
          ]}
          style={{ width: 120 }}
        />
        {at !== null ? (
          <TimePicker
            format="HH:mm"
            minuteStep={5}
            allowClear={false}
            needConfirm={false}
            value={dayjs().startOf('day').hour(Number(at.slice(0, 2))).minute(Number(at.slice(3, 5)))}
            onChange={(v) => v && onChange(`at:${v.format('HH:mm')}`)}
          />
        ) : (
          <Space.Compact>
            <InputNumber
              min={1}
              value={amount ?? undefined}
              onChange={(v) => v && onChange(`after:${Math.round(v * minutesPer[unit])}`)}
              style={{ width: 100 }}
            />
            <Select
              value={unit}
              onChange={(u: ReminderUnit) => {
                setUnit(u)
                if (amount) onChange(`after:${Math.round(amount * minutesPer[u])}`)
              }}
              options={(Object.keys(minutesPer) as ReminderUnit[]).map((u) => ({ value: u, label: t(`rules.units.${u}`) }))}
              style={{ width: 110 }}
            />
          </Space.Compact>
        )}
      </Space>
      <Typography.Text type="secondary" style={{ fontSize: 12 }}>
        {t(at !== null ? 'rules.reminderAtHelp' : 'rules.reminderHelp')}
      </Typography.Text>
    </div>
  )
}

/** Строки «поле → значение» тела запроса: держим массивом, чтобы поле можно было переименовать и оставить пустым. */
type BodyRow = { key: string; value: string }

/**
 * HTTP-запрос: метод, адрес, заголовки «Имя: значение» и (у POST) поля тела, которое уходит JSON-ом.
 * В адресе, заголовках и значениях — переменные. Сохранённые адрес и заголовки показываются замаскированными.
 */
function HttpRequestEditor({ value, onChange }: { value: string | null; onChange: (v: string) => void }) {
  const { t } = useTranslation()
  const parsed: HttpRequestConfig = (() => {
    try {
      return value ? (JSON.parse(value) as HttpRequestConfig) : { method: 'POST', url: '' }
    } catch {
      return { method: 'POST', url: '' }
    }
  })()
  const [rows, setRows] = useState<BodyRow[]>(Object.entries(parsed.body ?? {}).map(([key, v]) => ({ key, value: v })))
  const save = (patch: Partial<HttpRequestConfig>, bodyRows = rows) => {
    const next = { ...parsed, ...patch }
    const body = next.method === 'POST' ? Object.fromEntries(bodyRows.filter((r) => r.key.trim()).map((r) => [r.key.trim(), r.value])) : null
    onChange(JSON.stringify({ ...next, body }))
  }
  const setBody = (next: BodyRow[]) => {
    setRows(next)
    save({}, next)
  }
  const headers = parsed.headers ?? []
  return (
    <div className="rule-message http-request">
      <Space.Compact style={{ width: '100%' }}>
        <Select value={parsed.method} onChange={(method) => save({ method })} options={[{ value: 'GET' }, { value: 'POST' }].map((o) => ({ ...o, label: o.value }))} style={{ width: 100 }} />
        <Input value={parsed.url} placeholder="https://…" maxLength={8000} onChange={(e) => save({ url: e.target.value })} />
      </Space.Compact>
      <div className="http-subhead">{t('rules.httpHeaders')}</div>
      {headers.map((h, i) => (
        <div key={i} className="http-row">
          <Input value={h} placeholder="Authorization: Bearer …" onChange={(e) => save({ headers: headers.map((x, j) => (j === i ? e.target.value : x)) })} />
          <Button type="text" icon={<MinusOutlined />} onClick={() => save({ headers: headers.filter((_, j) => j !== i) })} aria-label={t('rules.remove')} />
        </div>
      ))}
      <Button size="small" icon={<PlusOutlined />} onClick={() => save({ headers: [...headers, ''] })}>
        {t('rules.httpAddHeader')}
      </Button>
      {parsed.method === 'POST' && (
        <>
          <div className="http-subhead">{t('rules.httpBody')}</div>
          {rows.map((r, i) => (
            <div key={i} className="http-row body">
              <Input value={r.key} placeholder={t('rules.httpField')} onChange={(e) => setBody(rows.map((x, j) => (j === i ? { ...x, key: e.target.value } : x)))} />
              <Input value={r.value} placeholder={t('rules.valuePlaceholder')} onChange={(e) => setBody(rows.map((x, j) => (j === i ? { ...x, value: e.target.value } : x)))} />
              <Button type="text" icon={<MinusOutlined />} onClick={() => setBody(rows.filter((_, j) => j !== i))} aria-label={t('rules.remove')} />
            </div>
          ))}
          <Button size="small" icon={<PlusOutlined />} onClick={() => setBody([...rows, { key: '', value: '' }])}>
            {t('rules.httpAddField')}
          </Button>
        </>
      )}
      <Typography.Text type="secondary" style={{ fontSize: 12 }}>
        {t('rules.httpHelp')}
      </Typography.Text>
    </div>
  )
}

/**
 * Значение доп. поля: вариант списка, да / нет у флажка, текст. «none» — значения нет (в действии — стереть).
 * Удалённые варианты в списке не предлагаются.
 */
function FieldValueInput({
  field,
  value,
  onChange,
  noneLabel,
  forAction,
  prefix,
  anyLabel,
}: {
  field: TicketField | undefined
  value: string | null
  onChange: (v: string | null) => void
  noneLabel: string
  forAction?: boolean
  /** Подпись перед значением («Was», «Now»). */
  prefix?: string
  /** Значение можно не выбирать: пусто — любое (подсказка в пустом поле). */
  anyLabel?: string
}) {
  const { t } = useTranslation()
  if (!field) return <Select disabled placeholder={t('rules.chooseField')} />
  if (field.type === 'Text')
    return (
      <Input value={value ?? ''} maxLength={255} onChange={(e) => onChange(e.target.value)} prefix={prefix}
        placeholder={anyLabel ?? t('rules.valuePlaceholder')} allowClear={!!anyLabel} />
    )
  const options =
    field.type === 'Checkbox'
      ? [
          { value: 'true', label: t('rules.yes') },
          { value: 'false', label: t('rules.no') },
        ]
      : [
          { value: 'none', label: noneLabel },
          ...field.options.map((o) => ({ value: o.id, label: o.isHidden && !forAction ? `${o.name} (${t('fields.hiddenOption')})` : o.name })),
        ]
  return (
    <Select value={value ?? undefined} placeholder={anyLabel ?? t('rules.choose')} onChange={(v) => onChange(v ?? null)} options={options}
      showSearch optionFilterProp="label" prefix={prefix} allowClear={!!anyLabel} />
  )
}

/** Тег правила: выбрать из имеющихся или ввести новый — он создаётся сразу (как в Usedesk). Значение — id тега. */
function TagValueInput({ value, onChange }: { value: string | null; onChange: (v: string | null) => void }) {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const queryClient = useQueryClient()
  const tags = useQuery({ queryKey: ['tags', 'choices'], queryFn: ticketsApi.tags })
  const [search, setSearch] = useState('')
  const create = useMutation({
    mutationFn: (name: string) => settingsApi.createTag(name),
    onSuccess: (tag) => {
      void queryClient.invalidateQueries({ queryKey: ['tags'] })
      onChange(tag.id)
      setSearch('')
    },
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })
  const name = search.trim()
  const exists = (tags.data ?? []).some((tag) => tag.name.toLowerCase() === name.toLowerCase())
  return (
    <Select
      value={value ?? undefined}
      placeholder={t('rules.chooseTag')}
      showSearch
      searchValue={search}
      onSearch={setSearch}
      optionFilterProp="label"
      loading={tags.isLoading || create.isPending}
      onChange={(v: string) => (v === NEW_TAG ? create.mutate(name) : onChange(v))}
      options={[
        ...(tags.data ?? []).map((tag) => ({ value: tag.id, label: tag.name })),
        ...(name && !exists ? [{ value: NEW_TAG, label: t('rules.createTag', { name }) }] : []),
      ]}
    />
  )
}

const NEW_TAG = '__new_tag__'

/** Поле значения: список или текст, в зависимости от того, что ждёт условие или действие. */
function ValueInput({
  kind,
  value,
  onChange,
  allowNone,
}: {
  kind: ValueKind
  value: string | null
  onChange: (v: string | null) => void
  allowNone?: boolean
}) {
  const { t } = useTranslation()
  const widgets = useQuery({ queryKey: ['widgets'], queryFn: settingsApi.widgets, enabled: kind === 'Channel' })
  const bots = useQuery({ queryKey: ['telegramBots'], queryFn: settingsApi.telegramBots, enabled: kind === 'Channel' })
  const whatsApp = useQuery({ queryKey: ['whatsAppChannels'], queryFn: settingsApi.whatsAppChannels, enabled: kind === 'Channel' })
  const emails = useQuery({ queryKey: ['emailChannels'], queryFn: settingsApi.emailChannels, enabled: kind === 'Channel' })
  const sites = useQuery({ queryKey: ['sites'], queryFn: settingsApi.sites, enabled: kind === 'Site' })
  const users = useQuery({ queryKey: ['users'], queryFn: settingsApi.users, enabled: kind === 'User' || kind === 'Agents' })
  const groups = useQuery({ queryKey: ['groups'], queryFn: settingsApi.groups, enabled: kind === 'Group' || kind === 'Agents' })
  const slaPolicies = useQuery({ queryKey: ['sla-policies'], queryFn: ticketsApi.slaPolicies, enabled: kind === 'SlaPolicy' })
  const companies = useQuery({ queryKey: ['companies', 'choices'], queryFn: companiesApi.choices, enabled: kind === 'Company' })

  const select = (options: { value: string; label: string }[]) => (
    <Select value={value ?? undefined} placeholder={t('rules.choose')} onChange={(v) => onChange(v)} options={options} showSearch optionFilterProp="label" />
  )

  switch (kind) {
    case 'Text':
      return <Input value={value ?? ''} onChange={(e) => onChange(e.target.value)} placeholder={t('rules.valuePlaceholder')} />
    case 'ChannelType':
      return select(['Widget', 'Telegram', 'WhatsApp', 'Email'].map((c) => ({ value: c, label: t(`inbox.channel.${c}`) })))
    case 'Channel':
      return select([
        ...(widgets.data ?? []).map(({ widget: w }) => ({ value: `widget:${w.id}`, label: `${w.name} (${t('channels.widget')})` })),
        ...(bots.data ?? []).map((b) => ({ value: `telegram:${b.id}`, label: `${b.name} (Telegram)` })),
        ...(whatsApp.data ?? []).map((c) => ({ value: `whatsapp:${c.id}`, label: `${c.name} (WhatsApp)` })),
        ...(emails.data ?? []).map((c) => ({ value: `email:${c.id}`, label: `${c.name} (Email)` })),
      ])
    case 'Site':
      return select((sites.data ?? []).map((s) => ({ value: s.id, label: `${s.name} (${s.code})` })))
    case 'Status':
      return select(['New', 'Opened', 'InProgress', 'WaitingClient', 'Closed'].map((s) => ({ value: s, label: t(`ticket.status.${s}`) })))
    case 'User':
      return select([
        ...(allowNone ? [{ value: 'none', label: t('ticket.unassigned') }] : []),
        ...(users.data ?? []).filter((u) => !u.isBlocked).map((u) => ({ value: u.id, label: u.fullName })),
      ])
    case 'Group':
      return select([
        ...(allowNone ? [{ value: 'none', label: t('ticket.noGroup') }] : []),
        ...(groups.data ?? []).map((g) => ({ value: g.id, label: g.name })),
      ])
    case 'Agents':
      // Распределение: группы и сотрудники, значение — «group:<id>,user:<id>».
      return (
        <Select
          mode="multiple"
          value={value ? value.split(',').filter(Boolean) : []}
          placeholder={t('rules.chooseAgents')}
          onChange={(v: string[]) => onChange(v.length ? v.join(',') : null)}
          showSearch
          optionFilterProp="label"
          options={[
            { label: t('rules.agentGroups'), options: (groups.data ?? []).map((g) => ({ value: `group:${g.id}`, label: g.name })) },
            {
              label: t('rules.agents'),
              options: (users.data ?? []).filter((u) => !u.isBlocked).map((u) => ({ value: `user:${u.id}`, label: u.fullName })),
            },
          ]}
        />
      )
    case 'Priority':
      return select(PRIORITIES.map((p) => ({ value: p, label: t(`ticket.priority.${p}`) })))
    case 'Tag':
      return <TagValueInput value={value} onChange={onChange} />
    case 'SlaPolicy':
      // Удалённые и выключенные — только если уже выбраны (перенесённые правила).
      return select(
        (slaPolicies.data ?? [])
          .filter((p) => p.isActive || p.id === value)
          .map((p) => ({ value: p.id, label: p.isDefault ? `${p.name} (${t('sla.default')})` : p.name })),
      )
    case 'Company':
      return select([{ value: 'none', label: t('clients.companyNone') }, ...(companies.data ?? []).map((c) => ({ value: c.id, label: c.name }))])
    case 'MessageAuthor':
      return select(MESSAGE_AUTHORS.map((a) => ({ value: a, label: t(`rules.authors.${a}`) })))
    case 'Boolean':
      return select([
        { value: 'true', label: t('rules.yes') },
        { value: 'false', label: t('rules.no') },
      ])
    default:
      return <span />
  }
}
