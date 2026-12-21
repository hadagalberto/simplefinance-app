import { Form } from 'react-bootstrap'
import { useTranslation } from 'react-i18next'

import { useAuth } from '@/features/auth/useAuth'
import { useNotificationContext } from '@/shell/toast/useNotificationContext'

import { useSetAccountScopeMutation, type AccountResponse } from './api'

/** Per-account PF/PJ choice shown on each account tile. */
export function AccountScopeSelect({ account }: { account: AccountResponse }) {
  const { t } = useTranslation('accounts')
  const { accessToken } = useAuth()
  const { showNotification } = useNotificationContext()
  const mutation = useSetAccountScopeMutation()
  const selectId = `account-scope-${account.id}`

  async function handleChange(scope: 'Personal' | 'Business') {
    try {
      await mutation.mutateAsync({ accessToken: accessToken ?? '', id: account.id, scope })
      showNotification({ message: t('scope.saved', { scope: t(`scope.${scope}`) }), variant: 'success' })
    } catch {
      showNotification({ message: t('updateError'), variant: 'danger' })
    }
  }

  return (
    <div className="d-flex align-items-center gap-2 mt-3">
      <Form.Label htmlFor={selectId} className="text-muted small mb-0">
        {t('scope.label')}
      </Form.Label>
      <Form.Select
        id={selectId}
        size="sm"
        className="w-auto"
        value={account.scope}
        disabled={mutation.isPending}
        onChange={(e) => void handleChange(e.target.value as 'Personal' | 'Business')}
      >
        <option value="Personal">{t('scope.Personal')}</option>
        <option value="Business">{t('scope.Business')}</option>
      </Form.Select>
    </div>
  )
}
