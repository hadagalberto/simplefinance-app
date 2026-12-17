import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Alert, Button, Form, FormControl, FormLabel, Modal } from 'react-bootstrap'
import { useTranslation } from 'react-i18next'

import { useAuth } from '@/features/auth/useAuth'
import { useNotificationContext } from '@/shell/toast/useNotificationContext'

import {
  StatementImportError,
  useCreateManualAccountMutation,
  useImportStatementMutation,
  type AccountResponse,
  type AccountType,
} from './api'

const NEW_ACCOUNT = 'new'

export interface ImportStatementDialogProps {
  show: boolean
  onHide: () => void
  manualAccounts: AccountResponse[]
  /** Account preselected when the dialog opens from an account's own button. */
  initialAccountId: string | null
}

/**
 * Imports an OFX or CSV statement into a manual account, creating the account first when the
 * user picks "new account". Lines already imported are skipped by the API.
 */
export function ImportStatementDialog({ show, onHide, manualAccounts, initialAccountId }: ImportStatementDialogProps) {
  const { t } = useTranslation(['accounts', 'common'])
  const { accessToken } = useAuth()
  const token = accessToken ?? ''
  const { showNotification } = useNotificationContext()
  const createAccount = useCreateManualAccountMutation()
  const importStatement = useImportStatementMutation()

  const [target, setTarget] = useState(NEW_ACCOUNT)
  const [name, setName] = useState('')
  const [type, setType] = useState<AccountType>('Bank')
  const [file, setFile] = useState<File | null>(null)
  const [invertSigns, setInvertSigns] = useState(false)
  const [error, setError] = useState<string | null>(null)

  // Reset only when the dialog opens. The account list refetches while it is open (after a new
  // account is created), and that must not clear the chosen file or account.
  const wasShown = useRef(false)
  useEffect(() => {
    if (show && !wasShown.current) {
      setTarget(initialAccountId ?? manualAccounts[0]?.id ?? NEW_ACCOUNT)
      setName('')
      setType('Bank')
      setFile(null)
      setInvertSigns(false)
      setError(null)
    }
    wasShown.current = show
  }, [show, initialAccountId, manualAccounts])

  const busy = createAccount.isPending || importStatement.isPending
  const creating = target === NEW_ACCOUNT
  const canSubmit = !!file && (!creating || name.trim().length > 0) && !busy

  async function onSubmit(event: FormEvent) {
    event.preventDefault()
    if (!file) return
    setError(null)

    try {
      const accountId = creating
        ? (await createAccount.mutateAsync({ accessToken: token, name: name.trim(), type })).id
        : target
      // A new account stays selected, so a failed import can be retried into it.
      if (creating) setTarget(accountId)
      const result = await importStatement.mutateAsync({ accessToken: token, accountId, file, invertSigns })
      showNotification({
        message: t('accounts:import.done', { imported: result.imported, duplicates: result.duplicates }),
        variant: 'success',
      })
      onHide()
    } catch (caught) {
      setError(caught instanceof StatementImportError && caught.message ? caught.message : t('accounts:import.error'))
    }
  }

  return (
    <Modal show={show} onHide={onHide} centered>
      <Modal.Header closeButton>
        <Modal.Title>{t('accounts:import.title')}</Modal.Title>
      </Modal.Header>

      <Form onSubmit={(event) => void onSubmit(event)} noValidate>
        <Modal.Body>
          <p className="text-muted fs-sm mb-3">{t('accounts:import.description')}</p>

          {error && <Alert variant="danger">{error}</Alert>}

          <div className="mb-3">
            <FormLabel htmlFor="import-account">{t('accounts:import.accountLabel')}</FormLabel>
            <Form.Select id="import-account" value={target} onChange={(event) => setTarget(event.target.value)}>
              {manualAccounts.map((account) => (
                <option key={account.id} value={account.id}>
                  {account.name}
                </option>
              ))}
              <option value={NEW_ACCOUNT}>{t('accounts:import.newAccount')}</option>
            </Form.Select>
          </div>

          {creating && (
            <>
              <div className="mb-3">
                <FormLabel htmlFor="import-account-name">{t('accounts:import.nameLabel')}</FormLabel>
                <FormControl
                  id="import-account-name"
                  value={name}
                  maxLength={256}
                  placeholder={t('accounts:import.namePlaceholder')}
                  onChange={(event) => setName(event.target.value)}
                />
              </div>
              <div className="mb-3">
                <FormLabel htmlFor="import-account-type">{t('accounts:import.typeLabel')}</FormLabel>
                <Form.Select id="import-account-type" value={type} onChange={(event) => setType(event.target.value as AccountType)}>
                  <option value="Bank">{t('accounts:import.types.Bank')}</option>
                  <option value="Credit">{t('accounts:import.types.Credit')}</option>
                </Form.Select>
              </div>
            </>
          )}

          <div className="mb-3">
            <FormLabel htmlFor="import-file">{t('accounts:import.fileLabel')}</FormLabel>
            <FormControl
              id="import-file"
              type="file"
              accept=".ofx,.qfx,.csv,.txt"
              onChange={(event) => setFile((event.target as HTMLInputElement).files?.[0] ?? null)}
            />
            <Form.Text muted>{t('accounts:import.fileHelp')}</Form.Text>
          </div>

          <Form.Check
            id="import-invert-signs"
            type="checkbox"
            checked={invertSigns}
            onChange={(event) => setInvertSigns(event.target.checked)}
            label={t('accounts:import.invertSigns')}
          />
        </Modal.Body>

        <Modal.Footer>
          <Button variant="light" type="button" onClick={onHide}>
            {t('common:actions.cancel')}
          </Button>
          <Button variant="primary" type="submit" disabled={!canSubmit}>
            {t('accounts:import.submit')}
          </Button>
        </Modal.Footer>
      </Form>
    </Modal>
  )
}
