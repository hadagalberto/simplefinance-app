/**
 * Timing and coordination for the in-memory access token's silent renewal.
 *
 * The API issues short-lived access tokens (Jwt__AccessTokenMinutes, 15 by default) and a
 * rotating httpOnly refresh cookie. Without renewal, every request after the access token
 * expires fails with 401 until the page is reloaded.
 */

/** Renew this long before the access token expires. */
export const REFRESH_LEAD_MS = 60_000

/** Wait this long before retrying after a network or server failure during renewal. */
export const REFRESH_RETRY_MS = 30_000

const LOCK_NAME = 'simplefinance-auth-refresh'

function remainingMs(expiresAt: string, now: number): number | null {
  const expiry = Date.parse(expiresAt)
  return Number.isNaN(expiry) ? null : expiry - now
}

/**
 * Milliseconds to wait before renewing a token that expires at `expiresAt`. Renews one minute
 * early, or halfway through the remaining lifetime when less than two minutes remain. Returns
 * null when the expiry cannot be read, so the caller keeps the token without a timer.
 */
export function refreshDelayMs(expiresAt: string, now: number = Date.now()): number | null {
  const remaining = remainingMs(expiresAt, now)
  if (remaining === null) return null
  const lead = Math.min(REFRESH_LEAD_MS, Math.max(0, remaining / 2))
  return Math.max(0, Math.round(remaining - lead))
}

/** True when the token has expired or is within the renewal lead time. */
export function isRefreshDue(expiresAt: string, now: number = Date.now()): boolean {
  const remaining = remainingMs(expiresAt, now)
  return remaining === null || remaining <= REFRESH_LEAD_MS
}

interface LockManagerLike {
  request<T>(name: string, callback: () => Promise<T>): Promise<T>
}

/**
 * Runs `task` while holding a lock shared by every tab of the app. All tabs share one refresh
 * cookie, and the API revokes the whole session when one refresh token is presented twice, so
 * two tabs must never send the same cookie at the same time. Falls back to running the task
 * directly where the Web Locks API is unavailable.
 */
export function withRefreshLock<T>(task: () => Promise<T>, locks?: LockManagerLike | null): Promise<T> {
  const manager = locks === undefined
    ? (globalThis.navigator as { locks?: LockManagerLike } | undefined)?.locks
    : locks
  return manager ? manager.request(LOCK_NAME, task) : task()
}
