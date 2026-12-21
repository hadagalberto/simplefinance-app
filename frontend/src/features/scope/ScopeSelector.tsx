import { useEffect } from 'react'
import { Button, ButtonGroup } from 'react-bootstrap'
import { useTranslation } from 'react-i18next'

import { useAuth } from '@/features/auth/useAuth'
import { useAccountsQuery } from '@/features/accounts/api'

import { setScopeView, useScopeView, type ScopeView } from './accountScope'

const VIEWS: ScopeView[] = ['all', 'Personal', 'Business']

/**
 * Tudo / Pessoal (PF) / Empresa (PJ) switch for the dashboard, reports and transactions. Shown only
 * once at least one account is marked as business; otherwise there is nothing to split, and a
 * leftover choice is reset to everything so no page shows an empty scope.
 */
export function ScopeSelector() {
  const { t } = useTranslation('common')
  const { accessToken } = useAuth()
  const accountsQuery = useAccountsQuery(accessToken ?? '')
  const view = useScopeView()
  const hasBusiness = (accountsQuery.data ?? []).some((account) => account.scope === 'Business')

  useEffect(() => {
    if (accountsQuery.isSuccess && !hasBusiness && view !== 'all') setScopeView('all')
  }, [accountsQuery.isSuccess, hasBusiness, view])

  if (!hasBusiness) return null

  return (
    <ButtonGroup size="sm" aria-label={t('scope.label')} data-testid="scope-selector">
      {VIEWS.map((option) => (
        <Button
          key={option}
          variant={view === option ? 'primary' : 'outline-primary'}
          aria-pressed={view === option}
          onClick={() => setScopeView(option)}
        >
          {t(`scope.${option}`)}
        </Button>
      ))}
    </ButtonGroup>
  )
}
