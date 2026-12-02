import { App as AntApp, Button, Checkbox, Empty, Form, Input, Popconfirm, Select, Space, Spin, Typography, Upload } from 'antd'
import { UploadOutlined } from '@ant-design/icons'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect } from 'react'
import { useTranslation } from 'react-i18next'
import { useLocation, useNavigate, useParams } from 'react-router'
import { companiesApi, type Company, type CompanyInput } from '../../api/companies'
import { useAuth } from '../../auth/AuthContext'
import { PersonAvatar } from '../../inbox/visuals'
import { Page, SectionCard, SettingsForm, SoonField } from '../../layout/Page'
import { errorText } from '../../settings/errors'

interface FormValues {
  name: string
  domains: string[]
  phone: string
  country: string
  city: string
  address: string
  note: string
  isVip: boolean
}

/**
 * Компания — форма как «Редактировать компанию» в Usedesk: название, домены, телефон, адрес (страна, город, адрес),
 * теги, заметка, VIP, аватар; внизу «Сохранить» и «Удалить». По адресу /companies/new — новая компания.
 */
export function CompanyEditPage() {
  const { t } = useTranslation()
  const { message } = AntApp.useApp()
  const { user } = useAuth()
  const { companyId } = useParams()
  const isNew = companyId === undefined
  const navigate = useNavigate()
  const location = useLocation()
  const goBack = () => (location.key === 'default' ? navigate('/companies') : navigate(-1))
  const queryClient = useQueryClient()
  const [form] = Form.useForm<FormValues>()
  const { data: company, isLoading, error } = useQuery({ queryKey: ['company', companyId], queryFn: () => companiesApi.get(companyId!), enabled: !isNew })

  useEffect(() => {
    const c = company
    form.setFieldsValue({
      name: c?.name ?? '',
      domains: c?.domains ?? [],
      phone: c?.phone ?? '',
      country: c?.country ?? '',
      city: c?.city ?? '',
      address: c?.address ?? '',
      note: c?.note ?? '',
      isVip: c?.isVip ?? false,
    })
  }, [form, company])

  const refresh = (c: Company) => {
    queryClient.setQueryData(['company', c.id], c)
    void queryClient.invalidateQueries({ queryKey: ['companies'] })
  }

  const save = useMutation({
    mutationFn: (v: FormValues) => {
      const input: CompanyInput = {
        name: v.name,
        domains: v.domains,
        phone: v.phone || null,
        country: v.country || null,
        city: v.city || null,
        address: v.address || null,
        note: v.note || null,
        isVip: v.isVip,
      }
      return isNew ? companiesApi.create(input) : companiesApi.update(companyId, input)
    },
    onSuccess: (c) => {
      refresh(c)
      message.success(t('settings.saved'))
      if (isNew) navigate(`/companies/${c.id}/edit`, { replace: true })
    },
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })

  const avatar = useMutation({
    mutationFn: (file: File | null) => (file ? companiesApi.setAvatar(companyId!, file) : companiesApi.removeAvatar(companyId!)),
    onSuccess: refresh,
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })

  const remove = useMutation({
    mutationFn: () => companiesApi.remove(companyId!),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['companies'] })
      message.success(t('companies.deleted'))
      navigate('/companies')
    },
    onError: (e) => message.error(errorText(e, t('settings.saveFailed'))),
  })

  const crumbs = [
    { title: t('nav.clients'), to: '/clients' },
    { title: t('nav.companies'), to: '/companies' },
    { title: isNew ? t('companies.create') : t('companies.edit') },
  ]
  if (!isNew && isLoading) return <Page crumbs={crumbs}><Spin style={{ display: 'block', margin: 48 }} /></Page>
  if (!isNew && (error || !company)) return <Page crumbs={crumbs}><Empty description={t('companies.notFound')} /></Page>

  return (
    <Page crumbs={crumbs}>
      <SectionCard title={isNew ? t('companies.create') : company!.name}>
        <SettingsForm<FormValues>
          form={form}
          onFinish={(v) => save.mutate(v)}
          saving={save.isPending}
          onCancel={goBack}
          actions={
            !isNew &&
            user?.role === 'Admin' && (
              <Popconfirm title={t('companies.deleteConfirm')} description={t('companies.deleteHelp')} onConfirm={() => remove.mutate()}>
                <Button danger type="primary" loading={remove.isPending}>
                  {t('companies.delete')}
                </Button>
              </Popconfirm>
            )
          }
        >
          <Form.Item name="name" label={t('companies.name')} rules={[{ required: true, whitespace: true, max: 255 }]}>
            <Input className="medium-input" />
          </Form.Item>
          <Form.Item name="domains" label={t('companies.domains')} extra={t('companies.domainsHelp')}>
            <Select mode="tags" className="medium-input" tokenSeparators={[',', ' ', ';']} placeholder="@example.com" open={false} suffixIcon={null} />
          </Form.Item>
          <Form.Item name="phone" label={t('companies.phone')} rules={[{ max: 255 }]}>
            <Input className="medium-input" />
          </Form.Item>
          <Form.Item label={t('companies.address')}>
            <div className="company-address">
              <Form.Item name="country" noStyle rules={[{ max: 255 }]}>
                <Input placeholder={t('companies.country')} aria-label={t('companies.country')} />
              </Form.Item>
              <Form.Item name="city" noStyle rules={[{ max: 255 }]}>
                <Input placeholder={t('companies.city')} aria-label={t('companies.city')} />
              </Form.Item>
              <Form.Item name="address" noStyle rules={[{ max: 255 }]}>
                <Input placeholder={t('companies.address')} aria-label={t('companies.address')} />
              </Form.Item>
            </div>
          </Form.Item>
          <SoonField label={t('companies.tags')}>
            <Select disabled mode="tags" className="medium-input" />
          </SoonField>
          <Form.Item name="note" label={t('companies.note')} rules={[{ max: 4000 }]}>
            <Input.TextArea className="medium-input" autoSize={{ minRows: 1, maxRows: 6 }} />
          </Form.Item>
          <Form.Item label="VIP">
            <Form.Item name="isVip" valuePropName="checked" noStyle>
              <Checkbox />
            </Form.Item>
          </Form.Item>
          <Form.Item label={t('companies.avatar')}>
            {isNew ? (
              <Typography.Text type="secondary">{t('companies.avatarSaveFirst')}</Typography.Text>
            ) : (
              <Space align="start" size={16}>
                <PersonAvatar name={company!.name} seed={company!.id} size={120} src={company!.avatarUrl} />
                <Space orientation="vertical" size={4}>
                  <Upload
                    accept="image/png,image/jpeg,image/gif,image/webp"
                    showUploadList={false}
                    beforeUpload={(file) => {
                      avatar.mutate(file)
                      return false
                    }}
                  >
                    <Button icon={<UploadOutlined />} loading={avatar.isPending}>
                      {t('companies.uploadAvatar')}
                    </Button>
                  </Upload>
                  {company!.avatarUrl && <Typography.Link onClick={() => avatar.mutate(null)}>{t('clients.removeAvatar')}</Typography.Link>}
                  <Typography.Text type="secondary">{t('clients.avatarHelp')}</Typography.Text>
                </Space>
              </Space>
            )}
          </Form.Item>
        </SettingsForm>
      </SectionCard>
    </Page>
  )
}
