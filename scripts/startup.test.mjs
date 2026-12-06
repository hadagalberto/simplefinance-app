import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { test } from 'node:test'
import { fileURLToPath } from 'node:url'

const root = fileURLToPath(new URL('../', import.meta.url))
const api = 'src/SimpleFinance.Api/bin/Release/net10.0/SimpleFinance.Api.dll'
const runtimeKeys = /^(PATH|SystemRoot|WINDIR|TEMP|TMP|TMPDIR|DOTNET_ROOT(?:_X64|_ARM64)?|DOTNET_CLI_HOME)$/i
const cleanEnv = Object.fromEntries(Object.entries(process.env).filter(([key]) => runtimeKeys.test(key)))

for (const [setting, value] of [
  ['ConnectionStrings__Default', ''],
  ['ConnectionStrings__Default', 'invalid connection string'],
  ['Jwt__SigningKey', 'short'],
  ['Totp__EncryptionKey', 'not base64'],
  ['Totp__EncryptionKey', Buffer.alloc(15).toString('base64')],
]) {
  test(`API startup reports ${setting} for invalid value ${JSON.stringify(value)}`, () => {
    // These values fail before database access. Omit the PostgreSQL host so even a
    // regression cannot attempt to connect to a real server.
    const result = spawnSync('dotnet', [api], {
      cwd: root,
      env: {
        ...cleanEnv,
        DOTNET_ENVIRONMENT: 'Production',
        DOTNET_GCHeapHardLimit: '30000000',
        ConnectionStrings__Default: 'Timeout=1',
        Jwt__SigningKey: 'synthetic-signing-material-'.repeat(2),
        Totp__EncryptionKey: Buffer.alloc(32).toString('base64'),
        [setting]: value,
      },
      encoding: 'utf8', timeout: 10_000, maxBuffer: 64 * 1024, windowsHide: true,
    })
    assert.ifError(result.error)
    assert.equal(result.status, 1, result.stdout + result.stderr)
    assert.match(result.stdout + result.stderr, new RegExp(`Startup configuration error.*${setting}`))
    assert.doesNotMatch(result.stdout + result.stderr, /Exception|\r?\n\s+at /)
  })
}
