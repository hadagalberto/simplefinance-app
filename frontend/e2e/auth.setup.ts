// Project `setup`: first-run account creation through the real /setup page,
// with the identity global-setup generated for this run, then the synthetic
// data load (e2e/seed.sql) so the app specs have charts with series.
import { test as setup, expect } from '@playwright/test'

import { fixtureCounts } from './support/db'
import { assertCleanConsole, guardConsole } from './support/fixtures'

setup('create the first user through /setup', async ({ page }, testInfo) => {
  const name = process.env.E2E_NAME
  const email = process.env.E2E_EMAIL
  const password = process.env.E2E_PASSWORD
  if (!name || !email || !password) throw new Error('E2E identity is not set; global setup did not run')

  const guard = await guardConsole(page)
  await page.goto('/setup')
  await expect(page.getByRole('heading', { name: 'Criar sua conta' })).toBeVisible()
  await page.locator('input[autocomplete="name"]').fill(name)
  await page.locator('input[type="email"]').fill(email)
  await page.locator('input[type="password"]').fill(password)
  await page.getByRole('button', { name: 'Criar conta' }).click()
  await page.waitForURL((url) => url.pathname === '/login')
  await expect(page.getByRole('heading', { name: 'Entrar' })).toBeVisible()
  assertCleanConsole(guard, testInfo)

  // The seed has six months of 21 transactions, six snapshots and two date boundary transactions.
  expect(await fixtureCounts(true)).toEqual({ users: 1, transactions: 128, snapshots: 6 })
})
