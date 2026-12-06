import assert from 'node:assert/strict'
import test from 'node:test'
import { activeFilterCount, buildTransactionsQueryString, isFilterActive } from '../frontend/src/features/transactions/filters.ts'

test('an end date includes the entire selected day for the API inclusive comparison', () => {
  const params = new URLSearchParams(buildTransactionsQueryString({ dateFrom: '2024-02-29', dateTo: '2024-02-29' }, 1))

  // The end of leap day is one PostgreSQL microsecond before midnight on March 1.
  // https://www.postgresql.org/docs/17/datatype-datetime.html#DATATYPE-DATETIME-TABLE
  assert.equal(params.get('dateFrom'), '2024-02-29')
  assert.equal(params.get('dateTo'), '2024-02-29T23:59:59.999999Z')
})

test('an explicit time retains its precision and a zero amount is an active filter', () => {
  const filters = { dateTo: '2024-02-29T12:34:56.123456Z', amountMax: 0, search: 'café & pão' }
  const params = new URLSearchParams(buildTransactionsQueryString(filters, 3))

  // An explicit timestamp already identifies the cutoff. A maximum of zero still restricts results.
  assert.deepEqual(Object.fromEntries(params), { page: '3', dateTo: filters.dateTo, amountMax: '0', search: filters.search })
  assert.equal(activeFilterCount(filters), 3)
  assert.equal(isFilterActive({ amountMax: 0 }), true)
  assert.equal(isFilterActive({ search: '' }), false)
})
