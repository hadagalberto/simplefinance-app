import { useQueryClient } from '@tanstack/react-query'
import { createContext, useCallback, useEffect, useRef, useState, type ReactNode } from 'react'

import { ApiError, UNAUTHORIZED_EVENT, apiFetch } from '@/lib/apiClient'

import { useLogout as useLogoutMutation, type AuthUser, type RefreshResponse } from './api'
import {
  REFRESH_RETRY_MS,
  isRefreshDue,
  refreshDelayMs,
  withRefreshLock,
} from './sessionRefresh'

type RefreshOutcome = 'refreshed' | 'signed-out' | 'failed'

export interface AuthSession {
  accessToken: string
  accessTokenExpiresAt: string
  user: AuthUser
}

export interface AuthContextValue {
  /** In-memory only — NEVER persisted to localStorage/sessionStorage (T-01-20). */
  accessToken: string | null
  user: AuthUser | null
  isAuthenticated: boolean
  /** True while the mount-time silent refresh is in flight. */
  isBootstrapping: boolean
  /** Called by Setup/Login/2FA-verify on a fully-authenticated response. */
  setSession: (session: AuthSession) => void
  logout: () => Promise<void>
}

export const AuthContext = createContext<AuthContextValue | undefined>(undefined)

/**
 * Decodes a JWT's payload without verifying its signature — safe here
 * because the token was just issued/rotated by our own backend over an
 * authenticated channel; this is purely for reading claims locally (id,
 * email), not for trust decisions. Access tokens carry only `sub`/`email`
 * (see JwtAccessTokenService), so `name` isn't recoverable this way — the
 * silent-refresh path falls back to `email` for `name` until the user's
 * next full login/setup response repopulates it. 01-07's authenticated
 * shell should tolerate this (a future /me endpoint would close the gap).
 */
function decodeAccessTokenClaims(accessToken: string): { sub?: string; email?: string } {
  try {
    const payload = accessToken.split('.')[1]
    const normalized = payload.replace(/-/g, '+').replace(/_/g, '/')
    const json = decodeURIComponent(
      atob(normalized)
        .split('')
        .map((c) => '%' + c.charCodeAt(0).toString(16).padStart(2, '0'))
        .join('')
    )
    return JSON.parse(json) as { sub?: string; email?: string }
  } catch {
    return {}
  }
}
export function AuthProvider({ children }: { children: ReactNode }) {
  const queryClient = useQueryClient()
  const [accessToken, setAccessToken] = useState<string | null>(null)
  const [accessTokenExpiresAt, setAccessTokenExpiresAt] = useState<string | null>(null)
  const [user, setUser] = useState<AuthUser | null>(null)
  const [isBootstrapping, setIsBootstrapping] = useState(true)
  const [retryAt, setRetryAt] = useState<number | null>(null)

  const logoutMutation = useLogoutMutation()
  const hasBootstrapped = useRef(false)
  const inFlightRefresh = useRef<Promise<RefreshOutcome> | null>(null)
  const lastRefreshAt = useRef(0)

  const setSession = useCallback((session: AuthSession) => {
    setAccessToken(session.accessToken)
    setAccessTokenExpiresAt(session.accessTokenExpiresAt)
    setUser(session.user)
    setRetryAt(null)
  }, [])

  const clearSession = useCallback(() => {
    setAccessToken(null)
    setAccessTokenExpiresAt(null)
    setUser(null)
    setRetryAt(null)
  }, [])

  const logout = useCallback(async () => {
    try {
      await logoutMutation.mutateAsync()
    } finally {
      clearSession()
    }
  }, [logoutMutation, clearSession])

  // Exchanges the refresh cookie for a new access token. Concurrent callers in this tab share
  // one request, and the cross-tab lock keeps other tabs from presenting the same cookie.
  const refreshSession = useCallback((): Promise<RefreshOutcome> => {
    if (inFlightRefresh.current) return inFlightRefresh.current

    const request = withRefreshLock(async (): Promise<RefreshOutcome> => {
      try {
        const result = await apiFetch<RefreshResponse>('/api/auth/refresh', { method: 'POST' })
        const claims = decodeAccessTokenClaims(result.accessToken)
        lastRefreshAt.current = Date.now()
        setAccessToken(result.accessToken)
        setAccessTokenExpiresAt(result.accessTokenExpiresAt)
        // Access tokens carry no display name. Keep the one from login for the same user.
        setUser((current) =>
          current && current.id === claims.sub
            ? current
            : { id: claims.sub ?? '', email: claims.email ?? '', name: claims.email ?? '' },
        )
        setRetryAt(null)
        return 'refreshed'
      } catch (error) {
        // 401 means the refresh session is gone (expired, revoked or signed out elsewhere).
        // Anything else is a network or server failure: keep the session and try again soon.
        if (error instanceof ApiError && (error.status === 401 || error.status === 403)) {
          clearSession()
          return 'signed-out'
        }
        setRetryAt(Date.now() + REFRESH_RETRY_MS)
        return 'failed'
      }
    }).finally(() => {
      inFlightRefresh.current = null
    })

    inFlightRefresh.current = request
    return request
  }, [clearSession])

  // Silent refresh on mount (AUTH-04: session survives a page reload). Guarded by a ref so
  // React 19 StrictMode's dev-mode double-effect-invoke doesn't fire two /refresh calls.
  useEffect(() => {
    // Ref guard ensures bootstrap runs exactly once even under React 19 StrictMode's
    // dev double-effect-invoke. Do NOT add a `cancelled`/cleanup flag here: StrictMode's
    // simulated cleanup would set it before the async finally runs, permanently stranding
    // `isBootstrapping=true` (endless spinner). The component is the always-mounted auth
    // root, so setState after the simulated unmount is safe (React 19 no longer warns).
    if (hasBootstrapped.current) return
    hasBootstrapped.current = true

    async function bootstrap() {
      try {
        // On first load any failure means there is no usable session yet.
        if ((await refreshSession()) !== 'refreshed') clearSession()
      } finally {
        setIsBootstrapping(false)
      }
    }

    void bootstrap()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  // Renew the access token shortly before it expires, or retry after a failed renewal.
  useEffect(() => {
    if (!accessToken || !accessTokenExpiresAt) return
    const delay = retryAt !== null
      ? Math.max(0, retryAt - Date.now())
      : refreshDelayMs(accessTokenExpiresAt)
    if (delay === null) return
    const timer = window.setTimeout(() => void refreshSession(), delay)
    return () => window.clearTimeout(timer)
  }, [accessToken, accessTokenExpiresAt, retryAt, refreshSession])

  // Background tabs and sleeping laptops delay timers. Catch up when the user comes back.
  useEffect(() => {
    if (!accessToken || !accessTokenExpiresAt) return
    const catchUp = () => {
      if (document.visibilityState === 'visible' && isRefreshDue(accessTokenExpiresAt)) {
        void refreshSession()
      }
    }
    document.addEventListener('visibilitychange', catchUp)
    window.addEventListener('online', catchUp)
    window.addEventListener('focus', catchUp)
    return () => {
      document.removeEventListener('visibilitychange', catchUp)
      window.removeEventListener('online', catchUp)
      window.removeEventListener('focus', catchUp)
    }
  }, [accessToken, accessTokenExpiresAt, refreshSession])

  // A request rejected with 401 (for example after the device slept past the expiry): renew
  // once and refetch. A 401 right after a successful renewal is a real denial, so skip it.
  useEffect(() => {
    if (!accessToken) return
    const onUnauthorized = () => {
      if (Date.now() - lastRefreshAt.current < 10_000) return
      void refreshSession().then((outcome) => {
        if (outcome === 'refreshed') void queryClient.invalidateQueries()
      })
    }
    window.addEventListener(UNAUTHORIZED_EVENT, onUnauthorized)
    return () => window.removeEventListener(UNAUTHORIZED_EVENT, onUnauthorized)
  }, [accessToken, refreshSession, queryClient])

  return (
    <AuthContext.Provider
      value={{
        accessToken,
        user,
        isAuthenticated: accessToken !== null,
        isBootstrapping,
        setSession,
        logout,
      }}
    >
      {children}
    </AuthContext.Provider>
  )
}
