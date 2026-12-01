import { App as AntApp, Button, Card, Checkbox, Input, Select, Spin } from 'antd'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useMemo, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { settingsApi, type WorkingDay } from '../../api/settings'
import { Page } from '../../layout/Page'
import { errorText } from '../../settings/errors'
import { timeZoneOptions } from './CompanyPage'

const DAYS = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday'] as const

/**
 * Время работы офиса — как в Usedesk: часовой пояс и по каждому дню начало, конец и перерыв. По нему политики SLA
 * с «Учитывать настройки рабочего времени» считают сроки.
 */
export function OfficeHoursPage() {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const queryClient = useQueryClient()
  const { data } = useQuery({ queryKey: ['company'], queryFn: settingsApi.company })
  const [timeZone, setTimeZone] = useState('')
  const [days, setDays] = useState<WorkingDay[]>([])
  const zones = useMemo(timeZoneOptions, [])

  useEffect(() => {
    if (data) {
      setTimeZone(data.timeZone)
      setDays(data.workingHours ?? [])
    }
  }, [data])

  const save = useMutation({
    mutationFn: () => settingsApi.saveCompany({ timeZone, workingHours: days }),
    onSuccess: (s) => {
      queryClient.setQueryData(['company'], s)
      message.success(t('settings.saved'))
    },
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })

  const set = (i: number, patch: Partial<WorkingDay>) => setDays((list) => list.map((d, j) => (j === i ? { ...d, ...patch } : d)))
  const crumbs = [{ title: t('nav.settings') }, { title: t('nav.officeHours') }]
  if (!data) return <Page crumbs={crumbs}><Spin style={{ margin: 48 }} /></Page>

  return (
    <Page crumbs={crumbs}>
      <Card>
        <div className="office-hours">
          <label className="office-hours-label">{t('company.timeZone')}</label>
          <Select showSearch optionFilterProp="label" options={zones} value={timeZone} onChange={setTimeZone} />
          {days.map((d, i) => (
            <div key={DAYS[i]} className="office-day">
              <div>
                <Checkbox checked={d.enabled} onChange={(e) => set(i, { enabled: e.target.checked })}>
                  {t(`officeHours.${DAYS[i]}`)}
                </Checkbox>
                <Input value={d.start} disabled={!d.enabled} onChange={(e) => set(i, { start: e.target.value })}
                  aria-label={`${t(`officeHours.${DAYS[i]}`)}: ${t('officeHours.start')}`} />
              </div>
              <Input value={d.end} disabled={!d.enabled} onChange={(e) => set(i, { end: e.target.value })}
                aria-label={`${t(`officeHours.${DAYS[i]}`)}: ${t('officeHours.end')}`} />
              <div>
                <Checkbox checked={d.hasBreak} disabled={!d.enabled}
                  onChange={(e) => set(i, { hasBreak: e.target.checked, breakStart: d.breakStart ?? '13:00', breakEnd: d.breakEnd ?? '14:00' })}>
                  {t('officeHours.break')}
                </Checkbox>
                <Input value={d.breakStart ?? '0:00'} disabled={!d.enabled || !d.hasBreak} onChange={(e) => set(i, { breakStart: e.target.value })}
                  aria-label={`${t(`officeHours.${DAYS[i]}`)}: ${t('officeHours.breakStart')}`} />
              </div>
              <Input value={d.breakEnd ?? '0:00'} disabled={!d.enabled || !d.hasBreak} onChange={(e) => set(i, { breakEnd: e.target.value })}
                aria-label={`${t(`officeHours.${DAYS[i]}`)}: ${t('officeHours.breakEnd')}`} />
            </div>
          ))}
          <div>
            <Button type="primary" onClick={() => save.mutate()} loading={save.isPending}>
              {t('settings.save')}
            </Button>
          </div>
        </div>
      </Card>
    </Page>
  )
}
