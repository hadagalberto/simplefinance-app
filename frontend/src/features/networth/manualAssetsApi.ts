import { useMutation, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query'

import { apiFetch } from '@/lib/apiClient'

/**
 * GET/POST /api/manual-assets and PUT/DELETE /api/manual-assets/{id}: assets and liabilities
 * that Pluggy does not report. Net worth adds assets and subtracts liabilities, so every write
 * also refreshes the net worth and dashboard figures.
 */

export type ManualAssetKind = 'Asset' | 'Liability'

export type ManualAssetCategory =
  | 'RealEstate'
  | 'Vehicle'
  | 'Valuables'
  | 'Receivable'
  | 'Cash'
  | 'Business'
  | 'Loan'
  | 'Financing'
  | 'Other'

export const ASSET_CATEGORIES: ManualAssetCategory[] = [
  'RealEstate',
  'Vehicle',
  'Valuables',
  'Receivable',
  'Cash',
  'Business',
  'Other',
]

export const LIABILITY_CATEGORIES: ManualAssetCategory[] = ['Loan', 'Financing', 'Other']

export interface ManualAsset {
  id: string
  name: string
  kind: ManualAssetKind
  category: ManualAssetCategory
  value: number
  valuedAt: string
  notes: string | null
  updatedAt: string
}

export interface SaveManualAssetBody {
  name: string
  kind: ManualAssetKind
  category: ManualAssetCategory
  value: number
  /** YYYY-MM-DD, or null for today. */
  valuedAt: string | null
  notes: string | null
}

const MANUAL_ASSETS_KEY = ['manual-assets'] as const

function refreshNetWorth(queryClient: QueryClient) {
  void queryClient.invalidateQueries({ queryKey: MANUAL_ASSETS_KEY })
  void queryClient.invalidateQueries({
    predicate: (query) => {
      const head = query.queryKey[0]
      return typeof head === 'string' && (head.startsWith('networth') || head.startsWith('dashboard'))
    },
  })
}

export function useManualAssetsQuery(accessToken: string) {
  return useQuery({
    queryKey: MANUAL_ASSETS_KEY,
    queryFn: () => apiFetch<ManualAsset[]>('/api/manual-assets', { accessToken }),
    enabled: !!accessToken,
  })
}

export function useSaveManualAssetMutation() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: ({ accessToken, id, body }: { accessToken: string; id: string | null; body: SaveManualAssetBody }) =>
      id
        ? apiFetch<ManualAsset>(`/api/manual-assets/${id}`, { method: 'PUT', body, accessToken })
        : apiFetch<ManualAsset>('/api/manual-assets', { method: 'POST', body, accessToken }),
    onSuccess: () => refreshNetWorth(queryClient),
  })
}

export function useDeleteManualAssetMutation() {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: ({ accessToken, id }: { accessToken: string; id: string }) =>
      apiFetch<void>(`/api/manual-assets/${id}`, { method: 'DELETE', accessToken }),
    onSuccess: () => refreshNetWorth(queryClient),
  })
}
