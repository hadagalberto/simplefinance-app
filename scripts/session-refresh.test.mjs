// Tests for frontend/src/features/auth/sessionRefresh.ts — run with:
// node --test scripts/session-refresh.test.mjs
//
// The regression it guards: the access token (15 minutes by default) was never renewed after
// login, so every API call failed with 401 until the page was reloaded.

import assert from 'node:assert/strict'
import test from 'node:test'
import {
  REFRESH_LEAD_MS,
  isRefreshDue,
  refreshDelayMs,
  withRefreshLock,
} from '../frontend/src/features/auth/sessionRefresh.ts'

const now = Date.parse('2026-12-15T12:00:00Z')
const inMinutes = (minutes) => new Date(now + minutes * 60_000).toISOString()

test('a fresh 15-minute token is renewed one minute before it expires', () => {
  assert.equal(refreshDelayMs(inMinutes(15), now), 14 * 60_000)
  assert.equal(isRefreshDue(inMinutes(15), now), false)
})

test('a token with little time left is renewed halfway through what remains', () => {
  assert.equal(refreshDelayMs(inMinutes(1), now), 30_000)
  assert.equal(isRefreshDue(inMinutes(1), now), true)
})

test('an expired token is renewed immediately', () => {
  assert.equal(refreshDelayMs(inMinutes(-5), now), 0)
  assert.equal(isRefreshDue(inMinutes(-5), now), true)
})

test('an unreadable expiry schedules nothing but counts as due', () => {
  assert.equal(refreshDelayMs('not a date', now), null)
  assert.equal(isRefreshDue('not a date', now), true)
})

test('the lead time is one minute', () => {
  assert.equal(REFRESH_LEAD_MS, 60_000)
  assert.equal(isRefreshDue(new Date(now + REFRESH_LEAD_MS).toISOString(), now), true)
  assert.equal(isRefreshDue(new Date(now + REFRESH_LEAD_MS + 1).toISOString(), now), false)
})

test('renewals run under one shared lock name when the Web Locks API exists', async () => {
  const names = []
  const locks = {
    request: (name, callback) => {
      names.push(name)
      return callback()
    },
  }
  assert.equal(await withRefreshLock(async () => 'ok', locks), 'ok')
  assert.equal(await withRefreshLock(async () => 'again', locks), 'again')
  assert.deepEqual(names, ['simplefinance-auth-refresh', 'simplefinance-auth-refresh'])
})

test('renewals still run where the Web Locks API is missing', async () => {
  assert.equal(await withRefreshLock(async () => 'direct', null), 'direct')
})
