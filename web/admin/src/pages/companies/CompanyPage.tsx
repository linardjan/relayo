import { Empty, Input, Spin, Table, Tag, Tooltip, Typography } from 'antd'
import { EditOutlined } from '@ant-design/icons'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useNavigate, useParams } from 'react-router'
import { companiesApi } from '../../api/companies'
import { ticketsApi, type TicketSummary } from '../../api/tickets'
import { statusColor } from '../../inbox/status'
import { ChannelIcon, PersonAvatar } from '../../inbox/visuals'
import { Page } from '../../layout/Page'
import { RelativeDate } from '../RequestsPage'

/**
 * Компания (по значку в списке), как в Usedesk: аватар и название с карандашом, ниже «Запросы» — поиск и таблица
 * запросов клиентов компании (статус, клиент, тема с тегами, агент, обновлён, создан).
 */
export function CompanyPage() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const { companyId } = useParams()
  const [text, setText] = useState('')
  const [search, setSearch] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(25)

  useEffect(() => {
    const timer = setTimeout(() => {
      setSearch(text.trim())
      setPage(1)
    }, 300)
    return () => clearTimeout(timer)
  }, [text])

  const company = useQuery({ queryKey: ['company', companyId], queryFn: () => companiesApi.get(companyId!) })
  const tickets = useQuery({
    queryKey: ['tickets', 'company', companyId, { search, page, pageSize }],
    queryFn: () => ticketsApi.search({ companyId, search: search || undefined }, page, pageSize),
    placeholderData: keepPreviousData,
  })

  const crumbs = [
    { title: t('nav.clients'), to: '/clients' },
    { title: t('nav.companies'), to: '/companies' },
    { title: company.data?.name ?? '…' },
  ]
  if (company.isLoading) return <Page crumbs={crumbs}><Spin style={{ display: 'block', margin: 48 }} /></Page>
  if (!company.data) return <Page crumbs={crumbs}><Empty description={t('companies.notFound')} /></Page>
  const c = company.data

  return (
    <Page crumbs={crumbs}>
      <div className="company-header">
        <PersonAvatar name={c.name} seed={c.id} size={120} src={c.avatarUrl} />
        <div className="company-header-title">
          {c.name}
          {c.isVip && <Tag color="gold">VIP</Tag>}
          <Tooltip title={t('companies.edit')}>
            <Link to={`/companies/${c.id}/edit`} aria-label={t('companies.edit')}>
              <EditOutlined />
            </Link>
          </Tooltip>
        </div>
      </div>
      <div className="company-tickets">
        <Typography.Title level={5}>{t('companies.tickets')}</Typography.Title>
        <Input allowClear value={text} onChange={(e) => setText(e.target.value)} placeholder={t('companies.searchTickets')} style={{ marginBottom: 12 }} />
        <Table<TicketSummary>
          rowKey="id"
          size="small"
          loading={tickets.isFetching}
          dataSource={tickets.data?.items}
          onRow={(r) => ({ onClick: () => navigate(`/requests/${r.id}`), style: { cursor: 'pointer' } })}
          pagination={{
            current: page,
            pageSize,
            total: tickets.data?.total,
            showSizeChanger: true,
            onChange: (p, size) => {
              setPage(p)
              setPageSize(size)
            },
          }}
          columns={[
            { title: t('requests.columns.status'), width: 120, render: (_, r) => <Tag color={statusColor[r.status]}>{t(`ticket.status.${r.status}`)}</Tag> },
            { title: t('companies.client'), width: 220, ellipsis: true, render: (_, r) => r.clientLabel },
            {
              title: t('requests.columns.subject'),
              ellipsis: true,
              render: (_, r) => (
                <span className="company-ticket-subject">
                  <ChannelIcon channel={r.lastClientChannel} />
                  <span>{r.subject ?? r.lastMessagePreview}</span>
                  {r.tags?.map((tag) => (
                    <Tag key={tag.id} bordered={false}>
                      {tag.name}
                    </Tag>
                  ))}
                </span>
              ),
            },
            { title: t('requests.columns.agent'), width: 160, ellipsis: true, render: (_, r) => r.assigneeName },
            { title: t('requests.columns.updated'), width: 150, render: (_, r) => <RelativeDate iso={r.lastMessageAt} /> },
            { title: t('requests.columns.created'), width: 150, render: (_, r) => <RelativeDate iso={r.createdAt} /> },
          ]}
        />
      </div>
    </Page>
  )
}
