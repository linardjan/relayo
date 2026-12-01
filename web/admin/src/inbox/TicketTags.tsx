import { App as AntApp, Select } from 'antd'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useTranslation } from 'react-i18next'
import { ticketsApi, type TicketDetails, type TicketSummary } from '../api/tickets'
import { errorText } from '../settings/errors'

/**
 * Теги запроса: выбрать из имеющихся или ввести новый (Enter или запятая) — он станет тегом.
 * Изменение тегов — событие для правил («Tags changed»).
 */
export function TicketTags({ ticket, size, className }: { ticket: TicketSummary; size?: 'small'; className?: string }) {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const queryClient = useQueryClient()
  const choices = useQuery({ queryKey: ['tags', 'choices'], queryFn: ticketsApi.tags, staleTime: 60_000 })
  const save = useMutation({
    mutationFn: (names: string[]) => ticketsApi.setTags(ticket.id, names),
    onSuccess: (summary) => {
      queryClient.setQueryData<TicketDetails>(['ticket', summary.id], (old) => (old ? { ...old, ticket: summary } : old))
      void queryClient.invalidateQueries({ queryKey: ['tickets'] })
      // Новый тег появится в подсказках и на странице тегов.
      void queryClient.invalidateQueries({ queryKey: ['tags'] })
    },
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })
  const current = (ticket.tags ?? []).map((tag) => tag.name)
  return (
    <Select
      mode="tags"
      size={size}
      className={className}
      style={{ width: '100%', minWidth: 200 }}
      placeholder={t('ticket.addTags')}
      value={current}
      loading={save.isPending || choices.isLoading}
      tokenSeparators={[',']}
      onChange={(names: string[]) => save.mutate(names.map((n) => n.trim()).filter(Boolean))}
      options={choices.data?.map((tag) => ({ value: tag.name, label: tag.name }))}
      aria-label={t('requests.tags')}
    />
  )
}
