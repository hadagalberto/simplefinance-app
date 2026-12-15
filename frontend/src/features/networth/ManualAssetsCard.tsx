import { useState } from 'react'
import { Alert, Button, Card, CardBody, Placeholder, Table } from 'react-bootstrap'
import { useTranslation } from 'react-i18next'

import Icon from '@/components/Icon'
import { MoneyText } from '@/components/MoneyText'
import { useAuth } from '@/features/auth/useAuth'
import { formatCalendarDate } from '@/lib/calendarDate'
import { useNotificationContext } from '@/shell/toast/useNotificationContext'

import { ManualAssetDialog } from './ManualAssetDialog'
import {
  useDeleteManualAssetMutation,
  useManualAssetsQuery,
  type ManualAsset,
  type ManualAssetKind,
} from './manualAssetsApi'

/**
 * Assets and liabilities the user enters by hand (a home, a car, a private loan). They count
 * in net worth alongside the accounts, investments and card debt that come from Pluggy.
 */
export function ManualAssetsCard() {
  const { t } = useTranslation(['networth', 'common'])
  const { accessToken } = useAuth()
  const token = accessToken ?? ''
  const { showNotification } = useNotificationContext()

  const query = useManualAssetsQuery(token)
  const deleteMutation = useDeleteManualAssetMutation()

  const [dialog, setDialog] = useState<{ show: boolean; editTarget: ManualAsset | null; kind: ManualAssetKind }>({
    show: false,
    editTarget: null,
    kind: 'Asset',
  })

  const items = query.data ?? []

  async function remove(item: ManualAsset) {
    if (!window.confirm(t('networth:manual.deleteConfirm', { name: item.name }))) return
    try {
      await deleteMutation.mutateAsync({ accessToken: token, id: item.id })
      showNotification({ message: t('networth:manual.toasts.deleted'), variant: 'success' })
    } catch {
      showNotification({ message: t('networth:manual.deleteError'), variant: 'danger' })
    }
  }

  return (
    <Card>
      <CardBody>
        <div className="d-flex flex-wrap align-items-center justify-content-between gap-2 mb-3">
          <div>
            <h5 className="mb-1">{t('networth:manual.title')}</h5>
            <p className="text-muted fs-sm mb-0">{t('networth:manual.description')}</p>
          </div>
          <div className="d-flex gap-2">
            <Button size="sm" variant="primary" onClick={() => setDialog({ show: true, editTarget: null, kind: 'Asset' })}>
              {t('networth:manual.addAsset')}
            </Button>
            <Button
              size="sm"
              variant="outline-secondary"
              onClick={() => setDialog({ show: true, editTarget: null, kind: 'Liability' })}
            >
              {t('networth:manual.addLiability')}
            </Button>
          </div>
        </div>

        {query.isError && (
          <Alert variant="danger" className="d-flex align-items-center justify-content-between gap-3 mb-0">
            <span>{t('networth:manual.loadError')}</span>
            <Button variant="outline-danger" size="sm" onClick={() => void query.refetch()}>
              {t('common:actions.retry')}
            </Button>
          </Alert>
        )}

        {query.isPending && (
          <Placeholder as="p" animation="glow" className="mb-0">
            <Placeholder xs={12} />
            <Placeholder xs={10} />
          </Placeholder>
        )}

        {!query.isPending && !query.isError && items.length === 0 && (
          <p className="text-muted mb-0">{t('networth:manual.empty')}</p>
        )}

        {items.length > 0 && (
          <Table responsive className="mb-0 align-middle">
            <thead>
              <tr>
                <th>{t('networth:manual.columns.name')}</th>
                <th>{t('networth:manual.columns.category')}</th>
                <th>{t('networth:manual.columns.valuedAt')}</th>
                <th className="text-end">{t('networth:manual.columns.value')}</th>
                <th className="text-end">
                  <span className="visually-hidden">{t('networth:manual.columns.actions')}</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {items.map((item) => (
                <tr key={item.id}>
                  <td>
                    <div className="fw-semibold">{item.name}</div>
                    {item.notes && <div className="text-muted fs-xs">{item.notes}</div>}
                  </td>
                  <td>
                    {t(`networth:manual.kinds.${item.kind}`)} · {t(`networth:manual.categories.${item.category}`)}
                  </td>
                  <td>{formatCalendarDate(item.valuedAt, { day: '2-digit', month: '2-digit', year: 'numeric' })}</td>
                  <td className="text-end">
                    <MoneyText amount={item.value} variant={item.kind === 'Liability' ? 'expense' : 'neutral'} />
                  </td>
                  <td className="text-end text-nowrap">
                    <Button
                      size="sm"
                      variant="link"
                      aria-label={t('networth:manual.editAria', { name: item.name })}
                      onClick={() => setDialog({ show: true, editTarget: item, kind: item.kind })}
                    >
                      <Icon icon="lucide:pencil" />
                    </Button>
                    <Button
                      size="sm"
                      variant="link"
                      className="text-danger"
                      aria-label={t('networth:manual.deleteAria', { name: item.name })}
                      disabled={deleteMutation.isPending}
                      onClick={() => void remove(item)}
                    >
                      <Icon icon="lucide:trash-2" />
                    </Button>
                  </td>
                </tr>
              ))}
            </tbody>
          </Table>
        )}
      </CardBody>

      <ManualAssetDialog
        show={dialog.show}
        onHide={() => setDialog((current) => ({ ...current, show: false }))}
        editTarget={dialog.editTarget}
        initialKind={dialog.kind}
      />
    </Card>
  )
}
