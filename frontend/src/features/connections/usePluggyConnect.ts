import { PluggyConnect } from 'pluggy-connect-sdk'
import { useTranslation } from 'react-i18next'

import { ApiError } from '@/lib/apiClient'
import { useNotificationContext } from '@/shell/toast/useNotificationContext'

import { useCreateConnectTokenMutation, useReconnectTokenMutation } from './api'

/**
 * Thin wrapper hook around pluggy-connect-sdk's real widget class
 * (`new PluggyConnect(props).init()`, verified against the installed
 * 2.13.0 package's own .d.ts).
 *
 * Mints a fresh connect-token immediately before every widget open (PLG-02's
 * "never cached/reused" rule) and never persists the token client-side.
 * Reconnect (update mode) is achieved by minting the token via the
 * per-connection reconnect-token endpoint instead of the generic
 * connect-token endpoint -- Pluggy scopes that token to the existing item
 * server-side, so update-mode behavior is enforced by which token endpoint
 * is called, not by a client-supplied itemId (the GET /api/connections
 * contract deliberately never exposes the raw Pluggy itemId to the
 * frontend).
 */

export interface OpenConnectWidgetOptions {
  accessToken: string
  /** Our internal Connection.Id -- when set, opens the widget in update/reconnect mode. */
  reconnectConnectionId?: string
  onSuccess: (pluggyItemId: string) => void
}

export function usePluggyConnect() {
  const { t } = useTranslation('connections')
  const createConnectTokenMutation = useCreateConnectTokenMutation()
  const reconnectTokenMutation = useReconnectTokenMutation()
  const { showNotification } = useNotificationContext()

  async function openConnectWidget({
    accessToken,
    reconnectConnectionId,
    onSuccess,
  }: OpenConnectWidgetOptions): Promise<void> {
    try {
      const { connectToken } = reconnectConnectionId
        ? await reconnectTokenMutation.mutateAsync({ accessToken, id: reconnectConnectionId })
        : await createConnectTokenMutation.mutateAsync({ accessToken })

      const widget = new PluggyConnect({
        connectToken,
        includeSandbox: true,
        onSuccess: (data) => onSuccess(data.item.id),
        onError: () => {
          showNotification({ message: t('toast.widgetError'), variant: 'danger' })
        },
      })

      await widget.init()
    } catch (error) {
      const code = error instanceof ApiError ? error.error : undefined
      const message = code === 'pluggy_credentials'
        ? t('toast.credentialsError')
        : code === 'pluggy_unavailable'
          ? t('toast.providerError')
          : t('toast.widgetError')
      showNotification({ message, variant: 'danger' })
    }
  }

  return {
    openConnectWidget,
    isOpening: createConnectTokenMutation.isPending || reconnectTokenMutation.isPending,
  }
}
