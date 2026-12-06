import { randomBytes } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import { fileURLToPath } from 'node:url'
import { createServer } from 'vite'
import { run, start } from '../../scripts/test-process.mjs'

const frontend = fileURLToPath(new URL('../', import.meta.url))
const apiDirectory = fileURLToPath(new URL('../../src/SimpleFinance.Api/bin/Release/net10.0/', import.meta.url))

export async function runBrowser(database, args) {
  // Allow only runtime paths into the API process. Application settings come from the build
  // output and the synthetic values below, even when the parent has production credentials.
  const runtimeKeys = /^(PATH|SystemRoot|WINDIR|TEMP|TMP|TMPDIR|DOTNET_ROOT(?:_X64|_ARM64)?|DOTNET_CLI_HOME)$/i
  const apiEnv = Object.fromEntries(Object.entries(process.env).filter(([key]) => runtimeKeys.test(key)))
  Object.assign(apiEnv, {
    ASPNETCORE_ENVIRONMENT: 'Testing',
    DOTNET_ENVIRONMENT: 'Testing',
    DOTNET_GCHeapHardLimit: '30000000',
    DOTNET_gcServer: '0',
    ConnectionStrings__Default: `Host=127.0.0.1;Port=${database.port};Database=postgres;Username=postgres;SSL Mode=Disable;Pooling=false;Timeout=5;Command Timeout=10`,
    Jwt__SigningKey: randomBytes(32).toString('base64'),
    Totp__EncryptionKey: randomBytes(32).toString('base64'),
  })

  let reportReady
  const listening = new Promise((resolve) => { reportReady = resolve })
  const api = start('dotnet', ['SimpleFinance.Api.dll', '--urls', 'http://127.0.0.1:0'], {
    cwd: apiDirectory, env: apiEnv, timeout: 480_000,
    onOutput(output) {
      const address = output.match(/Now listening on: (http:\/\/127\.0\.0\.1:\d+)/)?.[1]
      if (address) reportReady(address)
    },
  })

  let vite
  let readyTimer
  try {
    const target = await Promise.race([
      listening,
      api.exit.then(() => { throw new Error('The browser test API exited during startup') }),
      new Promise((_, reject) => { readyTimer = setTimeout(() => reject(new Error('The browser test API did not start')), 30_000) }),
    ])
    clearTimeout(readyTimer)

    const fixtureToken = randomBytes(24).toString('hex')
    const seed = await readFile(new URL('./seed.sql', import.meta.url), 'utf8')
    vite = await createServer({
      root: frontend,
      envFile: false,
      define: { 'import.meta.env.VITE_API_BASE_URL': 'undefined' },
      server: { host: '127.0.0.1', port: 0, watch: null, proxy: { '/api': target, '/health': target } },
      plugins: [{
        name: 'simplefinance-test-fixture',
        configureServer(server) {
          server.middlewares.use('/__test/fixture', async (request, response) => {
            if (request.headers.authorization !== `Bearer ${fixtureToken}`) {
              response.writeHead(404).end()
              return
            }
            try {
              if (request.method === 'POST') await database.db.exec(seed)
              // These table names are fixed by the tests. Requests cannot submit SQL.
              const { rows: [counts] } = await database.db.query(`SELECT
                (SELECT count(*)::int FROM "Users") AS users,
                (SELECT count(*)::int FROM "Transactions") AS transactions,
                (SELECT count(*)::int FROM "NetWorthSnapshots") AS snapshots`)
              response.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify(counts))
            } catch (error) {
              response.writeHead(500).end()
              console.error(String(error).slice(0, 4096))
            }
          })
        },
      }],
    })
    await vite.listen()
    const { port } = vite.httpServer.address()
    await run(process.execPath, ['node_modules/@playwright/test/cli.js', 'test', ...args], {
      cwd: frontend,
      env: { ...process.env, E2E_BASE_URL: `http://127.0.0.1:${port}`, E2E_FIXTURE_TOKEN: fixtureToken },
      timeout: 420_000,
    })
  } catch (error) {
    process.stderr.write(api.output())
    throw error
  } finally {
    clearTimeout(readyTimer)
    api.stop()
    await Promise.all([api.exit, vite?.close()])
  }
}
