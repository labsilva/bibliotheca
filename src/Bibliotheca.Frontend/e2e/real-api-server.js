import { spawn } from 'node:child_process'
import { mkdtempSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'

const data = mkdtempSync(join(tmpdir(), 'bibliotheca-smoke-'))
const backend = fileURLToPath(new URL('../../Bibliotheca.Backend/', import.meta.url))
const child = spawn('dotnet', ['run', '--no-build', '--no-launch-profile'], {
  cwd: backend,
  env: {
    ...process.env,
    ASPNETCORE_ENVIRONMENT: 'Development',
    Extractors__UseBuiltInProviders: 'false',
    Authorization__CatalogueManagerUserIds__0: '1',
    Authentication__UseEphemeralDevelopmentKeys: 'true',
    Authentication__BootstrapCode: 'test-only-bootstrap-code-with-at-least-32-characters',
    ConnectionStrings__SQLiteDefault: 'Data Source=' + join(data, 'catalogue.db'),
    Kestrel__Endpoints__Http__Url: 'http://127.0.0.1:49236',
    Kestrel__Endpoints__Https__Url: 'http://127.0.0.1:0',
  },
  stdio: 'inherit',
})
process.once('SIGINT', () => child.kill('SIGTERM'))
process.once('SIGTERM', () => child.kill('SIGTERM'))
child.once('error', error => {
  console.error(error)
  rmSync(data, { recursive: true, force: true })
  process.exitCode = 1
})
child.once('exit', (code, signal) => {
  rmSync(data, { recursive: true, force: true })
  process.exitCode = code ?? (signal === 'SIGTERM' ? 0 : 1)
})
