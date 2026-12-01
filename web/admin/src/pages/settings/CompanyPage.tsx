import { App as AntApp, Form, Select, Spin } from 'antd'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useMemo } from 'react'
import { useTranslation } from 'react-i18next'
import { settingsApi, type CompanySettings } from '../../api/settings'
import { Page, SectionCard, SettingsForm } from '../../layout/Page'
import { errorText } from '../../settings/errors'

/** Смещение пояса сейчас в виде «UTC+02:00» и в минутах — для подписи и сортировки. */
function zoneOffset(zone: string): { label: string; minutes: number } {
  const part = new Intl.DateTimeFormat('en-US', { timeZone: zone, timeZoneName: 'longOffset' })
    .formatToParts(new Date())
    .find((p) => p.type === 'timeZoneName')?.value
  const m = /GMT([+-])(\d{2}):(\d{2})/.exec(part ?? '')
  if (!m) return { label: 'UTC+00:00', minutes: 0 }
  const minutes = (m[1] === '-' ? -1 : 1) * (Number(m[2]) * 60 + Number(m[3]))
  return { label: `UTC${m[1]}${m[2]}:${m[3]}`, minutes }
}

/** Часовые пояса IANA с текущим смещением, по возрастанию смещения: для страниц компании и времени работы офиса. */
export const timeZoneOptions = () =>
  ['UTC', ...Intl.supportedValuesOf('timeZone').filter((z) => z.includes('/'))]
    .map((zone) => ({ zone, ...zoneOffset(zone) }))
    .sort((a, b) => a.minutes - b.minutes || a.zone.localeCompare(b.zone))
    .map((z) => ({ value: z.zone, label: `(${z.label}) ${z.zone.replaceAll('_', ' ')}` }))

/**
 * Настройки компании, как раздел «Компания» в Usedesk. Пока здесь только часовой пояс: по нему правила считают
 * «напомнить в 09:00», потом по нему же будут рабочее время и SLA.
 */
export function CompanyPage() {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const queryClient = useQueryClient()
  const { data, isLoading } = useQuery({ queryKey: ['company'], queryFn: settingsApi.company })
  const [form] = Form.useForm<CompanySettings>()

  useEffect(() => {
    if (data) form.setFieldsValue(data)
  }, [data, form])

  const zones = useMemo(timeZoneOptions, [])

  const save = useMutation({
    mutationFn: settingsApi.saveCompany,
    onSuccess: (s) => {
      queryClient.setQueryData(['company'], s)
      message.success(t('settings.saved'))
    },
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })

  const crumbs = [{ title: t('nav.settings') }, { title: t('nav.company') }]
  if (isLoading || !data) return <Page crumbs={crumbs}><Spin style={{ margin: 48 }} /></Page>

  return (
    <Page crumbs={crumbs}>
      <SectionCard title={t('company.general')}>
        <SettingsForm<CompanySettings> form={form} onFinish={(v) => save.mutate(v)} saving={save.isPending}>
          <Form.Item name="timeZone" label={t('company.timeZone')} extra={t('company.timeZoneHelp')} rules={[{ required: true }]}>
            <Select showSearch optionFilterProp="label" options={zones} style={{ maxWidth: 420 }} />
          </Form.Item>
        </SettingsForm>
      </SectionCard>
    </Page>
  )
}
