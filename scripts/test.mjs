import { fileURLToPath } from 'node:url'
import { startDatabase } from '../frontend/e2e/database.mjs'
import { run } from './test-process.mjs'

const root = fileURLToPath(new URL('../', import.meta.url))
const testAssembly = 'tests/SimpleFinance.UnitTests/bin/Release/net10.0/SimpleFinance.UnitTests.dll'

async function runBackend(env, args) {
  const groups = [
    ['Ai'],
    ['Assistant', 'Api', 'Auth', 'Backup', 'Security'],
    ['Categorization', 'Jobs', 'Pluggy', 'Sync'],
    ['Accounts', 'Categories', 'CategoryRules', 'Connections', 'Preferences', 'Transactions'],
    ['Budgets', 'Dashboard', 'Export', 'Goals', 'Investments', 'NetWorth', 'Reporting', 'Reports'],
  ]
  const prefix = 'SimpleFinance.UnitTests.'
  // Start a fresh test host for each group so repeated ASP.NET hosts and Argon2 allocations
  // stay within the heap budget. The final filter includes every namespace added in the future.
  const filters = groups.map((group) => group.map((name) => `FullyQualifiedName~${prefix}${name}.`).join('|'))
  filters.push(groups.flat().map((name) => `FullyQualifiedName!~${prefix}${name}.`).join('&'))
  const selections = args.some((arg) => arg === '--filter' || arg.startsWith('--filter='))
    ? [args]
    : filters.map((filter) => ['--filter', filter, ...args])

  let failures = 0
  for (const selection of selections) {
    try {
      await run('dotnet', [
        'test', 'SimpleFinance.sln', '--configuration', 'Release', '--no-build',
        '--blame-hang-timeout', '90s', '--blame-hang-dump-type', 'none', ...selection,
      ], { cwd: root, env: { ...env, DOTNET_GCHeapHardLimit: '30000000', DOTNET_gcServer: '0' }, timeout: 180_000 })
    } catch (error) {
      failures++
      console.error(error.message)
    }
  }
  if (failures) throw new Error(`${failures} backend test runs failed`)
}

const [suite, ...args] = process.argv.slice(2)
if (suite !== 'backend' && suite !== 'browser') throw new Error('Usage: node scripts/test.mjs <backend|browser> [runner flags]')

const database = await startDatabase()
try {
  const appSetting = /^(?:(?:ASPNETCORE_|DOTNET_)?(?:ConnectionStrings|Pluggy|Ai|Notifications|Jwt|Totp|Cors)(?:__|:)|(?:CUSTOM|SQLAZURE|SQL|MYSQL)CONNSTR_)/i
  const env = Object.fromEntries(Object.entries(process.env).filter(([key]) => !appSetting.test(key)))
  env.SIMPLEFINANCE_TEST_DB_PORT = String(database.port)
  env.DOTNET_CLI_TELEMETRY_OPTOUT = '1'
  env.DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
  await run('dotnet', [testAssembly], { cwd: root, env, timeout: 75_000 })
  if (suite === 'backend') await runBackend(env, args)
  else {
    const { runBrowser } = await import('../frontend/e2e/browser.mjs')
    await runBrowser(database, args)
  }
} finally {
  await database.close()
}
