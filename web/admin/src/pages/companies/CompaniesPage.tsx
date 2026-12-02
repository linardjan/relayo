import { Button, Card, Empty, Input, Pagination, Spin, Tag, Tooltip, Typography } from 'antd'
import { EditOutlined, PlusOutlined, SearchOutlined } from '@ant-design/icons'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { companiesApi, type CompanyCard } from '../../api/companies'
import { ChannelIcon, PersonAvatar } from '../../inbox/visuals'
import { Page } from '../../layout/Page'

/**
 * «Клиенты → Компании», как в Usedesk: «Создать компанию», поиск во всю ширину и карточки компаний — аватар, название
 * с карандашом и две колонки: последние запросы и клиенты компании («Ещё…» — на страницу компании).
 */
export function CompaniesPage() {
  const { t } = useTranslation()
  const [text, setText] = useState('')
  const [search, setSearch] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(20)

  useEffect(() => {
    const timer = setTimeout(() => {
      setSearch(text.trim())
      setPage(1)
    }, 300)
    return () => clearTimeout(timer)
  }, [text])

  const { data, isLoading } = useQuery({
    queryKey: ['companies', { search, page, pageSize }],
    queryFn: () => companiesApi.search(search, page, pageSize),
    placeholderData: keepPreviousData,
  })

  return (
    <Page
      crumbs={[{ title: t('nav.clients'), to: '/clients' }, { title: t('nav.companies') }]}
      extra={
        <Link to="/companies/new">
          <Button type="primary" icon={<PlusOutlined />}>
            {t('companies.create')}
          </Button>
        </Link>
      }
    >
      <Card>
        <Input
          size="large"
          allowClear
          value={text}
          onChange={(e) => setText(e.target.value)}
          placeholder={t('companies.search')}
          suffix={<SearchOutlined style={{ color: '#9aa0a7' }} />}
          className="client-search"
        />
        {isLoading ? (
          <Spin style={{ display: 'block', margin: 48 }} />
        ) : !data?.items.length ? (
          <Empty description={t('companies.empty')} style={{ marginTop: 24 }} />
        ) : (
          <>
            <div className="company-cards">
              {data.items.map((card) => (
                <CompanyCardView key={card.company.id} card={card} />
              ))}
            </div>
            <Pagination
              style={{ marginTop: 16, textAlign: 'right' }}
              current={page}
              pageSize={pageSize}
              total={data.total}
              showSizeChanger
              onChange={(p, size) => {
                setPage(p)
                setPageSize(size)
              }}
            />
          </>
        )}
      </Card>
    </Page>
  )
}

function CompanyCardView({ card: { company: c, tickets, clients } }: { card: CompanyCard }) {
  const { t } = useTranslation()
  return (
    <div className="company-card">
      {/* Значок компании ведёт на её страницу с запросами (как в Usedesk), карандаш — в форму. */}
      <Link to={`/companies/${c.id}`} aria-label={c.name}>
        <PersonAvatar name={c.name} seed={c.id} size={120} src={c.avatarUrl} />
      </Link>
      <div className="company-card-body">
        <div className="company-card-title">
          <Link to={`/companies/${c.id}`}>{c.name}</Link>
          {c.isVip && <Tag color="gold">VIP</Tag>}
          <Tooltip title={t('companies.edit')}>
            <Link to={`/companies/${c.id}/edit`} aria-label={t('companies.edit')} className="company-card-edit">
              <EditOutlined />
            </Link>
          </Tooltip>
        </div>
        <div className="company-card-columns">
          <div>
            <div className="company-card-column-title">{t('companies.tickets')}</div>
            {tickets.length === 0 ? (
              <Typography.Text type="secondary">{t('companies.noTickets')}</Typography.Text>
            ) : (
              tickets.map((ticket) => (
                <div key={ticket.id} className="company-card-item">
                  <ChannelIcon channel={ticket.channel} />
                  <Link to={`/requests/${ticket.id}`}>{ticket.title}</Link>
                </div>
              ))
            )}
            {c.ticketCount > tickets.length && (
              <Link to={`/companies/${c.id}`} className="company-card-more">
                {t('companies.more')}
              </Link>
            )}
          </div>
          <div>
            <div className="company-card-column-title">{t('companies.clients')}</div>
            {clients.length === 0 ? (
              <Typography.Text type="secondary">{t('companies.noClients')}</Typography.Text>
            ) : (
              clients.map((client) => (
                <div key={client.id} className="company-card-item">
                  <Link to={`/clients/${client.id}/details`}>{client.label}</Link>
                </div>
              ))
            )}
            {c.clientCount > clients.length && (
              <Link to={`/clients?company=${c.id}`} className="company-card-more">
                {t('companies.more')}
              </Link>
            )}
          </div>
        </div>
      </div>
    </div>
  )
}
