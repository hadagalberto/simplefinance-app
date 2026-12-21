import { useState } from 'react'
import { Alert, Badge, Button, Card, CardBody, Col, Form, Placeholder, ProgressBar, Row } from 'react-bootstrap'
import { Link } from 'react-router'
import { useTranslation } from 'react-i18next'

import Icon from '@/components/Icon'
import { MoneyText } from '@/components/MoneyText'
import { useNotificationContext } from '@/shell/toast/useNotificationContext'
import { useAuth } from '@/features/auth/useAuth'

import { formatCalendarDate } from '@/lib/calendarDate'

import {
  useAccountsQuery,
  useDeleteManualAccountMutation,
  useToggleAccountHideMutation,
  type AccountResponse,
} from './api'
import { AccountScopeSelect } from './AccountScopeSelect'
import { ImportStatementDialog } from './ImportStatementDialog'

function formatShortDate(dateString: string | null): string {
  if (!dateString) return '—'
  return formatCalendarDate(dateString, { day: '2-digit', month: '2-digit' })
}

function TileSkeleton() {
  return (
    <Col>
      <Card>
        <CardBody>
          <div className="d-flex flex-wrap align-items-start justify-content-between gap-2 mb-3">
            <div>
              <Placeholder as="p" animation="glow" className="mb-1">
                <Placeholder xs={7} />
              </Placeholder>
              <Placeholder as="p" animation="glow" className="mb-0">
                <Placeholder xs={5} />
              </Placeholder>
            </div>
            <Placeholder as="div" animation="glow">
              <Placeholder xs={6} style={{ width: 36, height: 20 }} />
            </Placeholder>
          </div>
          <Placeholder as="p" animation="glow" className="mb-0">
            <Placeholder xs={4} style={{ height: 28 }} />
          </Placeholder>
        </CardBody>
      </Card>
    </Col>
  )
}

function AccountTile({
  account,
  accessToken,
  onImport,
}: {
  account: AccountResponse
  accessToken: string
  onImport?: (accountId: string) => void
}) {
  const toggleHideMutation = useToggleAccountHideMutation()
  const deleteMutation = useDeleteManualAccountMutation()
  const { showNotification } = useNotificationContext()
  const { t } = useTranslation('accounts')

  async function handleHideToggle(checked: boolean) {
    try {
      await toggleHideMutation.mutateAsync({ accessToken, id: account.id, isHidden: checked })
      showNotification({
        message: checked ? t('hideToggle.hiddenToast') : t('hideToggle.shownToast'),
        variant: 'success',
      })
    } catch {
      showNotification({ message: t('updateError'), variant: 'danger' })
    }
  }

  async function handleDelete() {
    if (!window.confirm(t('manual.deleteConfirm', { name: account.name }))) return
    try {
      await deleteMutation.mutateAsync({ accessToken, id: account.id })
      showNotification({ message: t('manual.deleted'), variant: 'success' })
    } catch {
      showNotification({ message: t('updateError'), variant: 'danger' })
    }
  }

  return (
    <Col>
      <Card className="h-100">
        <CardBody>
          <div className="d-flex flex-wrap align-items-start justify-content-between gap-2 mb-3">
            <div>
              <p className="fw-semibold mb-1">
                {account.institutionName ?? account.name}
                {account.isManual && (
                  <Badge bg="secondary" className="ms-2 align-middle">
                    {t(account.type === 'Credit' ? 'manual.badgeCard' : 'manual.badge')}
                  </Badge>
                )}
                {account.scope === 'Business' && (
                  <Badge bg="info" className="ms-2 align-middle">
                    {t('scope.badge')}
                  </Badge>
                )}
              </p>
              <p className="text-muted mb-0">{account.numberMasked ?? account.name}</p>
            </div>
            <div className="d-flex flex-column align-items-end gap-1">
              <Form.Check
                type="switch"
                checked={account.isHidden}
                onChange={(e) => void handleHideToggle(e.target.checked)}
                disabled={toggleHideMutation.isPending}
                aria-label={t('hideToggle.ariaLabel')}
              />
              <span className="text-muted small">{t('hideToggle.label')}</span>
            </div>
          </div>
          <MoneyText amount={account.balance} variant="neutral" showSign={false} className="fs-3 fw-semibold" />
          <AccountScopeSelect account={account} />
          {account.isManual && (
            <div className="d-flex gap-2 mt-3">
              <Button size="sm" variant="outline-primary" onClick={() => onImport?.(account.id)}>
                {t('manual.importMore')}
              </Button>
              <Button
                size="sm"
                variant="outline-danger"
                disabled={deleteMutation.isPending}
                aria-label={t('manual.deleteAria', { name: account.name })}
                onClick={() => void handleDelete()}
              >
                {t('manual.delete')}
              </Button>
            </div>
          )}
        </CardBody>
      </Card>
    </Col>
  )
}

function CreditCardTile({ account }: { account: AccountResponse }) {
  const { t } = useTranslation('accounts')
  const creditCard = account.creditCard

  if (!creditCard) return null

  const usedAmount =
    creditCard.creditLimit != null && creditCard.availableCredit != null
      ? creditCard.creditLimit - creditCard.availableCredit
      : null
  const progressNow =
    usedAmount != null && creditCard.creditLimit
      ? Math.min(100, Math.max(0, (usedAmount / creditCard.creditLimit) * 100))
      : null

  return (
    <Col>
      <Card className="h-100">
        <CardBody>
          <div className="mb-3">
            <p className="fw-semibold mb-1">
              {account.institutionName ?? account.name}
              {account.scope === 'Business' && (
                <Badge bg="info" className="ms-2 align-middle">
                  {t('scope.badge')}
                </Badge>
              )}
            </p>
            <p className="text-muted mb-0">{account.numberMasked ?? account.name}</p>
          </div>

          <div className="mb-3">
            <p className="text-muted small mb-1">{t('creditCard.currentInvoice')}</p>
            <MoneyText
              amount={creditCard.lastStatementBalance ?? 0}
              variant="expense"
              showSign={false}
              className="fs-3 fw-semibold"
            />
          </div>

          {creditCard.creditLimit != null && usedAmount != null && progressNow != null && (
            <div className="mb-3">
              <ProgressBar now={progressNow} className="mb-1" style={{ height: 6 }} />
              <p className="text-muted small mb-0">
                <MoneyText amount={usedAmount} variant="neutral" showSign={false} className="text-body" />
                {' '}
                {t('creditCard.usedOf')}
                {' '}
                <MoneyText amount={creditCard.creditLimit} variant="neutral" showSign={false} className="text-body" />
              </p>
            </div>
          )}

          <div className="d-flex align-items-center justify-content-between gap-3 text-muted small mb-2">
            {creditCard.availableCredit != null && (
              <span>
                {t('creditCard.available')}{' '}
                <MoneyText amount={creditCard.availableCredit} variant="neutral" showSign={false} className="text-body" />
              </span>
            )}
            {creditCard.creditLimit != null && (
              <span>
                {t('creditCard.limit')}{' '}
                <MoneyText amount={creditCard.creditLimit} variant="neutral" showSign={false} className="text-body" />
              </span>
            )}
          </div>

          <div className="d-flex align-items-center justify-content-between gap-3 text-muted small">
            <span>{t('creditCard.closes', { date: formatShortDate(creditCard.balanceCloseDate) })}</span>
            <span>{t('creditCard.due', { date: formatShortDate(creditCard.balanceDueDate) })}</span>
          </div>
          <AccountScopeSelect account={account} />
        </CardBody>
      </Card>
    </Col>
  )
}

function EmptyState({ onImport }: { onImport: () => void }) {
  const { t } = useTranslation('accounts')
  return (
    <Card>
      <CardBody className="text-center py-5">
        <Icon icon="landmark" className="fs-1 text-muted mb-3" />
        <h5>{t('empty.title')}</h5>
        <p className="text-muted mb-3">{t('empty.description')}</p>
        <div className="d-flex flex-wrap justify-content-center gap-2">
          <Link to="/settings/connections" className="btn btn-primary">
            {t('empty.connect')}
          </Link>
          <Button variant="outline-secondary" onClick={onImport}>
            {t('import.open')}
          </Button>
        </div>
      </CardBody>
    </Card>
  )
}

/**
 * ACCT-01/02/03: renders every bank account and credit card imported from
 * Pluggy (GET /api/accounts), with an account-level "Hide from totals"
 * toggle wired to PATCH /api/accounts/{id}/hide. Credit-card tiles
 * additionally show the current invoice (statement balance), limit-usage
 * progress bar, and closing/due dates — never a hide toggle (ACCT-03 only
 * names accounts, not cards, matching v1's CreditCardTile).
 */
export function AccountsPage() {
  const { t } = useTranslation(['accounts', 'common'])
  const { accessToken } = useAuth()
  const accountsQuery = useAccountsQuery(accessToken ?? '')

  const [importDialog, setImportDialog] = useState<{ show: boolean; accountId: string | null }>({
    show: false,
    accountId: null,
  })
  const openImport = (accountId: string | null = null) => setImportDialog({ show: true, accountId })

  const accounts = accountsQuery.data ?? []
  const bankAccounts = accounts.filter((account) => account.type === 'Bank' && !account.isManual)
  const creditCards = accounts.filter((account) => account.type === 'Credit' && !account.isManual && account.creditCard)
  const manualAccounts = accounts.filter((account) => account.isManual)

  return (
    <>
      <ImportStatementDialog
        show={importDialog.show}
        onHide={() => setImportDialog((current) => ({ ...current, show: false }))}
        manualAccounts={manualAccounts}
        initialAccountId={importDialog.accountId}
      />

      {accountsQuery.isError && (
        <Alert variant="danger" className="d-flex align-items-center justify-content-between gap-3">
          <span>{t('loadError')}</span>
          <Button variant="outline-danger" size="sm" onClick={() => void accountsQuery.refetch()}>
            {t('common:actions.retry')}
          </Button>
        </Alert>
      )}

      {accountsQuery.isPending && (
        <section>
          <h4 className="mb-3">{t('sections.bankAccounts')}</h4>
          <Row className="row-cols-1 row-cols-md-2 row-cols-xl-3 g-3">
            <TileSkeleton />
            <TileSkeleton />
            <TileSkeleton />
          </Row>
        </section>
      )}

      {!accountsQuery.isPending && !accountsQuery.isError && accounts.length === 0 && <EmptyState onImport={() => openImport()} />}

      {!accountsQuery.isPending && !accountsQuery.isError && accounts.length > 0 && (
        <>
          <div className="d-flex justify-content-end mb-3">
            <Button size="sm" variant="outline-primary" onClick={() => openImport()}>
              {t('import.open')}
            </Button>
          </div>

          {bankAccounts.length > 0 && (
            <section className="mb-4">
              <h4 className="mb-3">{t('sections.bankAccounts')}</h4>
              <Row className="row-cols-1 row-cols-md-2 row-cols-xl-3 g-3">
                {bankAccounts.map((account) => (
                  <AccountTile key={account.id} account={account} accessToken={accessToken ?? ''} />
                ))}
              </Row>
            </section>
          )}

          {creditCards.length > 0 && (
            <section className="mb-4">
              <h4 className="mb-3">{t('sections.creditCards')}</h4>
              <Row className="row-cols-1 row-cols-md-2 row-cols-xl-3 g-3">
                {creditCards.map((account) => (
                  <CreditCardTile key={account.id} account={account} />
                ))}
              </Row>
            </section>
          )}

          {manualAccounts.length > 0 && (
            <section>
              <h4 className="mb-1">{t('sections.manual')}</h4>
              <p className="text-muted fs-sm mb-3">{t('manual.sectionHint')}</p>
              <Row className="row-cols-1 row-cols-md-2 row-cols-xl-3 g-3">
                {manualAccounts.map((account) => (
                  <AccountTile key={account.id} account={account} accessToken={accessToken ?? ''} onImport={openImport} />
                ))}
              </Row>
            </section>
          )}
        </>
      )}
    </>
  )
}
