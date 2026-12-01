import { App as AntApp, Button, Card, Empty, Form, Input, Modal, Pagination, Popconfirm, Segmented, Space, Spin, Tooltip } from 'antd'
import { DeleteOutlined, EditOutlined, SearchOutlined } from '@ant-design/icons'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { settingsApi, type TagItem } from '../api/settings'
import { Page } from '../layout/Page'
import { errorText } from '../settings/errors'

const TAG_MAX_LENGTH = 255

const COLUMNS = 4
const PAGE_SIZE = 100

type Sort = 'name' | 'count'

/**
 * Теги — как в Usedesk: общее число, сортировка «АБВ / 123», плашки в четыре колонки с числом запросов.
 * Нажатие на тег открывает список запросов с этим тегом. Создание, переименование и удаление — для администратора
 * (значки появляются при наведении). Ставят теги сотрудники в карточке запроса и правила.
 */
export function TagsPage() {
  const { t } = useTranslation()
  const tags = useQuery({ queryKey: ['tags', 'settings'], queryFn: settingsApi.tags })
  const [search, setSearch] = useState('')
  const [sort, setSort] = useState<Sort>('count')
  const [page, setPage] = useState(1)
  const [modal, setModal] = useState<TagItem | 'new' | null>(null)

  const q = search.trim().toLowerCase()
  const all = tags.data ?? []
  const rows = all
    .filter((tag) => tag.name.toLowerCase().includes(q))
    .sort((a, b) => (sort === 'name' ? a.name.localeCompare(b.name) : b.ticketCount - a.ticketCount || a.name.localeCompare(b.name)))
  const shown = rows.slice((page - 1) * PAGE_SIZE, page * PAGE_SIZE)
  // Колонки заполняются сверху вниз: первая — первые по порядку, как в Usedesk.
  const perColumn = Math.ceil(shown.length / COLUMNS)
  const columns = Array.from({ length: COLUMNS }, (_, i) => shown.slice(i * perColumn, (i + 1) * perColumn))

  return (
    <Page crumbs={[{ title: t('nav.tags') }]}>
      <Card className="tags-panel" styles={{ body: { padding: 0 } }}>
        <div className="tags-heading">
          <span>
            {t('tags.total')}: <strong className="tags-total">{all.length}</strong>
          </span>
          <Space size={10}>
            {t('tags.sortBy')}
            <Segmented<Sort>
              size="small"
              value={sort}
              onChange={(v) => {
                setSort(v)
                setPage(1)
              }}
              options={[
                { value: 'name', label: t('tags.sortName') },
                { value: 'count', label: t('tags.sortCount') },
              ]}
            />
          </Space>
        </div>
        <div className="tags-toolbar">
          <Input
            allowClear
            placeholder={t('tags.search')}
            suffix={<SearchOutlined style={{ color: '#a1a8b0' }} />}
            value={search}
            onChange={(e) => {
              setSearch(e.target.value)
              setPage(1)
            }}
            className="agents-search tags-search"
          />
          <Button type="primary" onClick={() => setModal('new')}>
            {t('tags.create')}
          </Button>
        </div>
        {tags.isLoading ? (
          <Spin className="tags-loading" />
        ) : rows.length === 0 ? (
          <Empty className="tags-empty" description={q ? t('tags.notFound') : t('tags.empty')} />
        ) : (
          <div className="tags-columns">
            {columns.map((column, i) => (
              <div key={i} className="tags-column">
                {column.map((tag) => (
                  <TagChip key={tag.id} tag={tag} onRename={() => setModal(tag)} />
                ))}
              </div>
            ))}
          </div>
        )}
        {rows.length > PAGE_SIZE && (
          <Pagination className="tags-pagination" current={page} pageSize={PAGE_SIZE} total={rows.length} showSizeChanger={false} onChange={setPage} />
        )}
      </Card>
      <TagModal tag={modal} onClose={() => setModal(null)} />
    </Page>
  )
}

/** Плашка тега: имя и число запросов ведут в список запросов с этим тегом. */
function TagChip({ tag, onRename }: { tag: TagItem; onRename: () => void }) {
  return (
    <div className="tag-chip">
      <Link to={`/requests?tag=${tag.id}`} title={tag.name}>
        <span className="tag-chip-name">{tag.name}</span>
        <strong>{tag.ticketCount}</strong>
      </Link>
      <TagActions tag={tag} onRename={onRename} />
    </div>
  )
}

function TagActions({ tag, onRename }: { tag: TagItem; onRename: () => void }) {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const queryClient = useQueryClient()
  const remove = useMutation({
    mutationFn: () => settingsApi.deleteTag(tag.id),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: ['tags'] }),
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })
  return (
    <Space size={2} className="tag-chip-actions">
      <Tooltip title={t('tags.rename')}>
        <Button type="text" size="small" icon={<EditOutlined />} onClick={onRename} aria-label={t('tags.rename')} />
      </Tooltip>
      <Popconfirm title={t('tags.deleteConfirm', { count: tag.ticketCount })} onConfirm={() => remove.mutate()} okButtonProps={{ danger: true }}>
        <Button type="text" size="small" danger icon={<DeleteOutlined />} aria-label={t('tags.delete')} />
      </Popconfirm>
    </Space>
  )
}

function TagModal({ tag, onClose }: { tag: TagItem | 'new' | null; onClose: () => void }) {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const queryClient = useQueryClient()
  const [form] = Form.useForm<{ name: string }>()
  const save = useMutation({
    mutationFn: ({ name }: { name: string }) =>
      tag === 'new' ? settingsApi.createTag(name) : settingsApi.renameTag((tag as TagItem).id, name),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['tags'] })
      message.success(t('settings.saved'))
      onClose()
    },
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })
  return (
    <Modal
      open={tag !== null}
      title={tag === 'new' ? t('tags.create') : t('tags.rename')}
      okText={t('settings.save')}
      onOk={() => form.validateFields().then((v) => save.mutate(v))}
      confirmLoading={save.isPending}
      onCancel={onClose}
      destroyOnHidden
      afterOpenChange={(open) => open && form.setFieldsValue({ name: tag && tag !== 'new' ? tag.name : '' })}
    >
      <Form form={form} layout="vertical">
        <Form.Item name="name" label={t('tags.name')} rules={[{ required: true, whitespace: true, max: TAG_MAX_LENGTH }]}>
          <Input autoFocus />
        </Form.Item>
      </Form>
    </Modal>
  )
}
