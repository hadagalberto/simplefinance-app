// Runs once before any project. Creates the test identity for this run and
// checks that the throwaway stack is fresh (no user yet), because first-run
// setup only works while the Users table is empty.
//
// The identity lives only in process.env, which Playwright hands to the
// workers. It is never written to disk and never logged.
import { randomBytes } from 'node:crypto'

import { fixtureCounts } from './support/db'

const NOT_FRESH = 'Start a fresh test database with npm --prefix frontend run e2e'

function generatePassword(): string {
  // 32 base64url chars plus one of each class, so any password policy finds what it wants.
  return `${randomBytes(24).toString('base64url')}Aa9!`
}

export default async function globalSetup() {
  if (!process.env.E2E_BASE_URL || !process.env.E2E_FIXTURE_TOKEN) throw new Error(NOT_FRESH)
  process.env.E2E_NAME = 'E2E Tester'
  process.env.E2E_EMAIL = `e2e-${randomBytes(6).toString('hex')}@example.com`
  process.env.E2E_PASSWORD = generatePassword()

  const healthUrl = new URL('/health', process.env.E2E_BASE_URL)
  if (healthUrl.protocol !== 'http:' || healthUrl.hostname !== '127.0.0.1' || !healthUrl.port) throw new Error(NOT_FRESH)
  const health = await fetch(healthUrl, { signal: AbortSignal.timeout(5000) })
  if (!health.ok || (await fixtureCounts()).users !== 0) throw new Error(NOT_FRESH)
}
