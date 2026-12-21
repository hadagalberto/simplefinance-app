import { useSyncExternalStore } from 'react'

/**
 * PF/PJ view: which accounts the dashboard, reports and transaction list count. 'all' is the
 * unfiltered view; 'Personal' (PF) and 'Business' (PJ) match the backend's `scope` query param.
 * The choice lives in localStorage so it survives a reload and is shared by every page.
 */
export type AccountScope = 'Personal' | 'Business'
export type ScopeView = 'all' | AccountScope

const STORAGE_KEY = 'simplefinance:account-scope'
const listeners = new Set<() => void>()

function read(): ScopeView {
  try {
    const value = window.localStorage.getItem(STORAGE_KEY)
    return value === 'Personal' || value === 'Business' ? value : 'all'
  } catch {
    return 'all'
  }
}

export function setScopeView(view: ScopeView) {
  try {
    if (view === 'all') window.localStorage.removeItem(STORAGE_KEY)
    else window.localStorage.setItem(STORAGE_KEY, view)
  } catch {
    // Storage blocked: the choice still applies until the page reloads.
  }
  current = view
  listeners.forEach((listener) => listener())
}

let current: ScopeView = typeof window === 'undefined' ? 'all' : read()

function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

/** The current PF/PJ view, re-rendering when any page changes it. */
export function useScopeView(): ScopeView {
  return useSyncExternalStore(subscribe, () => current, () => 'all')
}

/** `&scope=…` (or `?scope=…` when first) for a scoped view; empty for 'all'. */
export function scopeQuery(view: ScopeView, first = false): string {
  return view === 'all' ? '' : `${first ? '?' : '&'}scope=${view}`
}
