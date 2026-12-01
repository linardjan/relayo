import { App as AntApp, Button, Card, Form, Input, Modal, Popconfirm, Space, Table, Tooltip } from 'antd'
import { DeleteOutlined, EditOutlined, SearchOutlined } from '@ant-design/icons'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { settingsApi, type TagItem } from '../api/settings'
import { Page } from '../layout/Page'
import { errorText } from '../settings/errors'

const TAG_MAX_LENGTH = 255

/**
 * Теги: список с поиском и числом запросов, создание, переименование, удаление. Ставят теги сотрудники
 * в карточке запроса и правила; число запросов ведёт в список запросов с этим тегом.
 */
export function TagsPage() {
  const { t } = useTranslation()
  const tags = useQuery({ queryKey: ['tags', 'settings'], queryFn: settingsApi.tags })
  const [search, setSearch] = useState('')
  const [modal, setModal] = useState<TagItem | 'new' | null>(null)

  const q = search.trim().toLowerCase()
  const rows = (tags.data ?? []).filter((tag) => tag.name.toLowerCase().includes(q))

  return (
    <Page crumbs={[{ title: t('nav.tags') }]}>
      <Card>
        <Input
          size="large"
          allowClear
          placeholder={t('tags.search')}
          suffix={<SearchOutlined style={{ color: '#a1a8b0' }} />}
          value={search}
          onChange={(e) => setSearch(e.target.value)}
          className="agents-search"
        />
        <div className="agents-toolbar">
          <span />
          <Button type="primary" onClick={() => setModal('new')}>
            {t('tags.create')}
          </Button>
        </div>
        <Table<TagItem>
          rowKey="id"
          className="striped"
          loading={tags.isLoading}
          dataSource={rows}
          pagination={rows.length > 100 ? { pageSize: 100, showSizeChanger: false } : false}
          locale={{ emptyText: t('tags.empty') }}
          columns={[
            { title: t('tags.name'), dataIndex: 'name' },
            {
              title: t('tags.tickets'),
              dataIndex: 'ticketCount',
              width: 200,
              render: (count: number, tag) =>
                count > 0 ? <Link to={`/requests?tag=${tag.id}`}>{count}</Link> : count,
            },
            {
              width: 100,
              align: 'right',
              render: (_, tag) => <TagActions tag={tag} onRename={() => setModal(tag)} />,
            },
          ]}
        />
      </Card>
      <TagModal tag={modal} onClose={() => setModal(null)} />
    </Page>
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
    <Space size={12}>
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
