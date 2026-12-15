// Tests for frontend/src/lib/calendarDate.ts — run with: node --test scripts/calendar-date.test.mjs
//
// The regression it guards: Pluggy sends a day without a time as midnight UTC, and the app
// formatted it in the browser's time zone, so every such date showed one day early in Brazil.
// The test process runs in America/Sao_Paulo to reproduce that.

import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import test from 'node:test'
import { fileURLToPath } from 'node:url'

if (process.env.TZ !== 'America/Sao_Paulo') {
  test('calendar dates in the America/Sao_Paulo time zone', () => {
    const child = spawnSync(process.execPath, ['--test', fileURLToPath(import.meta.url)], {
      env: { ...process.env, TZ: 'America/Sao_Paulo' },
      encoding: 'utf8',
    })
    assert.equal(child.status, 0, child.stdout + child.stderr)
  })
} else {
  const { formatCalendarDate, isCalendarDay, toDateInputValue } = await import('../frontend/src/lib/calendarDate.ts')
  const full = { day: '2-digit', month: '2-digit', year: 'numeric' }

  test('midnight UTC from Pluggy or the API keeps its day in Brazil', () => {
    assert.equal(formatCalendarDate('2021-04-12T00:00:00.000Z', full), '12/04/2021')
    assert.equal(formatCalendarDate('2021-04-12T00:00:00Z', full), '12/04/2021')
    assert.equal(formatCalendarDate('2021-04-12T00:00:00+00:00', full), '12/04/2021')
    assert.equal(formatCalendarDate('2021-04-12', full), '12/04/2021')
  })

  test('a real timestamp is shown in local time', () => {
    // 01:30 UTC is 22:30 of the previous day in Brasília.
    assert.equal(formatCalendarDate('2021-04-12T01:30:00Z', full), '11/04/2021')
    assert.equal(formatCalendarDate('2021-04-12T18:00:00.000Z', full), '12/04/2021')
    assert.equal(isCalendarDay('2021-04-12T01:30:00Z'), false)
  })

  test('the first day of a month stays in that month', () => {
    assert.equal(formatCalendarDate('2026-12-01T00:00:00Z', { month: 'short', day: '2-digit' }), '01 de dez.')
  })

  test('an unreadable value is shown as it came', () => {
    assert.equal(formatCalendarDate('soon', full), 'soon')
  })

  test('the goal date input receives the stored day', () => {
    assert.equal(toDateInputValue('2027-06-30T00:00:00Z'), '2027-06-30')
    assert.equal(toDateInputValue('2027-06-30'), '2027-06-30')
    assert.equal(toDateInputValue(null), '')
    assert.equal(toDateInputValue('nonsense'), '')
  })
}
