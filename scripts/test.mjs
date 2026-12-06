import { fileURLToPath } from 'node:url'
import { existsSync } from 'node:fs'
import { resolve } from 'node:path'
import { run } from './test-process.mjs'

const root = fileURLToPath(new URL('../', import.meta.url))
const testAssembly = 'tests/SimpleFinance.UnitTests/bin/Release/net10.0/SimpleFinance.UnitTests.dll'
const apiAssembly = 'src/SimpleFinance.Api/bin/Release/net10.0/SimpleFinance.Api.dll'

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

async function main([suite, ...args]) {
  if (suite !== 'backend' && suite !== 'browser') {
    console.error('Usage: node scripts/test.mjs <backend|browser> [runner flags]')
    return 2
  }
  const assemblies = suite === 'browser' ? [testAssembly, apiAssembly] : [testAssembly]
  if (assemblies.some((file) => !existsSync(resolve(root, file)))) {
    throw new Error('Release build missing. Run dotnet build SimpleFinance.sln --configuration Release.')
  }

  const { startDatabase } = await import('../frontend/e2e/database.mjs').catch((error) => {
    if (error.code === 'ERR_MODULE_NOT_FOUND') {
      throw new Error('Test dependencies are missing. Run npm --prefix frontend ci.')
    }
    throw error
  })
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
  return 0
}

try {
  process.exitCode = await main(process.argv.slice(2))
} catch (error) {
  console.error(`test: ${error.message}`)
  process.exitCode = 1
}
