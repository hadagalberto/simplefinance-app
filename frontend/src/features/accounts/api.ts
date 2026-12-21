import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'

import { API_BASE_URL, ApiError, apiFetch } from '@/lib/apiClient'

/**
 * Request/response contracts mirroring v1's exact GET /api/accounts and
 * PATCH /api/accounts/{id}/hide response shape (frontend/src/features/accounts/api.ts) —
 * no `any`, so a backend contract change surfaces here as a type error.
 */

export type AccountType = 'Bank' | 'Credit'
export type AccountSubtype = 'CheckingAccount' | 'SavingsAccount' | 'CreditCard'

export interface CreditCardResponse {
  brand: string | null
  level: string | null
  brandAdditionalInfo: string | null
  creditLimit: number | null
  availableCredit: number | null
  balanceCloseDate: string | null
  balanceDueDate: string | null
  minimumPayment: number | null
  lastStatementBalance: number | null
  status: string
  holderType: string | null
}

export interface AccountResponse {
  id: string
  connectionId: string
  institutionName: string | null
  type: AccountType
  subtype: AccountSubtype
  name: string
  marketingName: string | null
  numberMasked: string | null
  balance: number
  currencyCode: string
  isHidden: boolean
  /** Created for imported OFX/CSV statements; not synced by Pluggy. */
  isManual: boolean
  /** Personal (PF) or business (PJ) money; drives the dashboard/reports/transactions scope switch. */
  scope: 'Personal' | 'Business'
  creditCard: CreditCardResponse | null
}

export interface ToggleAccountHideRequest {
  accessToken: string
  id: string
  isHidden: boolean
}

export function useAccountsQuery(accessToken: string) {
  return useQuery({
    queryKey: ['accounts', accessToken],
    queryFn: () => apiFetch<AccountResponse[]>('/api/accounts', { accessToken }),
    enabled: !!accessToken,
  })
}

export function useSetAccountScopeMutation() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: ({ accessToken, id, scope }: { accessToken: string; id: string; scope: 'Personal' | 'Business' }) =>
      apiFetch<AccountResponse>(`/api/accounts/${id}/scope`, {
        method: 'PATCH',
        body: { scope },
        accessToken,
      }),
    onSuccess: () => {
      // Every scoped total changes when an account moves between PF and PJ.
      void queryClient.invalidateQueries()
    },
  })
}

export function useToggleAccountHideMutation() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: ({ accessToken, id, isHidden }: ToggleAccountHideRequest) =>
      apiFetch<AccountResponse>(`/api/accounts/${id}/hide`, {
        method: 'PATCH',
        body: { isHidden },
        accessToken,
      }),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['accounts'] })
    },
  })
}

export interface StatementImportResult {
  imported: number
  duplicates: number
  skipped: number
  balance: number
}

/** An import the API refused, with its stable code and the message to show. */
export class StatementImportError extends Error {
  readonly code: string | undefined

  constructor(code: string | undefined, message: string | undefined) {
    super(message ?? code ?? 'import_failed')
    this.name = 'StatementImportError'
    this.code = code
  }
}

function refreshAfterImport(queryClient: ReturnType<typeof useQueryClient>) {
  // Imported lines change balances, transaction lists, reports and net worth.
  void queryClient.invalidateQueries()
}

export function useCreateManualAccountMutation() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: ({ accessToken, name, type }: { accessToken: string; name: string; type: AccountType }) =>
      apiFetch<AccountResponse>('/api/accounts/manual', { method: 'POST', body: { name, type, balance: null }, accessToken }),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['accounts'] })
    },
  })
}

/** Sends the file as multipart/form-data, which apiFetch (JSON only) does not do. */
async function postStatement(accessToken: string, accountId: string, file: File, invertSigns: boolean) {
  const form = new FormData()
  form.append('file', file)
  form.append('invertSigns', String(invertSigns))

  let response: Response
  try {
    response = await fetch(`${API_BASE_URL}/api/accounts/${accountId}/import`, {
      method: 'POST',
      credentials: 'include',
      headers: { Authorization: `Bearer ${accessToken}` },
      body: form,
    })
  } catch {
    throw new ApiError(0, undefined)
  }

  const payload = (await response.json().catch(() => undefined)) as
    | (StatementImportResult & { error?: string; message?: string })
    | undefined
  if (response.status === 400) throw new StatementImportError(payload?.error, payload?.message)
  if (!response.ok) throw new ApiError(response.status, payload)
  return payload as StatementImportResult
}

export function useImportStatementMutation() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: ({ accessToken, accountId, file, invertSigns }: {
      accessToken: string
      accountId: string
      file: File
      invertSigns: boolean
    }) => postStatement(accessToken, accountId, file, invertSigns),
    onSuccess: () => refreshAfterImport(queryClient),
  })
}

export function useDeleteManualAccountMutation() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: ({ accessToken, id }: { accessToken: string; id: string }) =>
      apiFetch<void>(`/api/accounts/${id}`, { method: 'DELETE', accessToken }),
    onSuccess: () => refreshAfterImport(queryClient),
  })
}
