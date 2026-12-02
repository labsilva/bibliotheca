#!/usr/bin/env node
import { spawnSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { chmod, link, lstat, mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises'
import { join, resolve } from 'node:path'
import { stdin, stdout } from 'node:process'
import { createInterface } from 'node:readline'
import { parseArgs } from 'node:util'

const usage = `Usage: node create-oidc-certificates.mjs [--cert-dir DIR] [--secrets-dir DIR]
       [--purpose both|signing|encryption] [--days DAYS] [--yes]

Select certificate options interactively, or pass --yes to use flags and defaults.
Defaults: cert, secrets, both, 730 days. Existing files are preserved.`
const purposes = { signing: 'digitalSignature', encryption: 'keyEncipherment' }

function openssl(args) {
  const result = spawnSync('openssl', args, { stdio: 'ignore' })
  if (result.error?.code === 'ENOENT') throw new Error('Install OpenSSL and make sure it is on PATH.')
  if (result.error || result.status !== 0) throw new Error(`OpenSSL failed during ${args[0]}.`)
}

async function generate(certDirectory, secretsDirectory, selected, days) {
  const targets = selected.flatMap(purpose => [
    join(certDirectory, `${purpose}.pfx`),
    join(secretsDirectory, `oidc-${purpose}-password`),
  ])
  for (const target of targets) {
    try {
      await lstat(target)
      throw new Error(`Already exists: ${target}. Choose a different directory or purpose.`)
    } catch (error) {
      if (error.code !== 'ENOENT') throw error
    }
  }

  await mkdir(certDirectory, { recursive: true, mode: 0o700 })
  await mkdir(secretsDirectory, { recursive: true, mode: 0o700 })
  const stages = []
  const published = []
  try {
    stages.push(await mkdtemp(join(certDirectory, '.oidc-')))
    stages.push(await mkdtemp(join(secretsDirectory, '.oidc-')))
    const [certStage, secretsStage] = stages
    const outputs = []
    for (const purpose of selected) {
      const key = join(certStage, `${purpose}.key`)
      const cert = join(certStage, `${purpose}.pem`)
      const pfx = join(certStage, `${purpose}.pfx`)
      const password = join(secretsStage, `oidc-${purpose}-password`)
      await writeFile(password, randomBytes(32).toString('hex') + '\n', { mode: 0o600 })
      openssl(['req', '-x509', '-newkey', 'rsa:3072', '-nodes', '-sha256', '-days', days,
        '-subj', `/CN=Bibliotheca OIDC ${purpose}`, '-addext', 'basicConstraints=critical,CA:FALSE',
        '-addext', `keyUsage=critical,${purposes[purpose]}`, '-keyout', key, '-out', cert])
      openssl(['pkcs12', '-export', '-inkey', key, '-in', cert, '-out', pfx, '-passout', `file:${password}`])
      await chmod(pfx, 0o600)
      outputs.push([password, join(secretsDirectory, `oidc-${purpose}-password`)], [pfx, join(certDirectory, `${purpose}.pfx`)])
    }
    for (const [source, target] of outputs) {
      await link(source, target)
      published.push(target)
    }
  } catch (error) {
    for (const target of published.reverse()) await rm(target)
    throw error
  } finally {
    for (const stage of stages) await rm(stage, { recursive: true, force: true })
  }
  for (const target of targets) console.log(`Created ${target}`)
}

async function main() {
  let options
  try {
    options = parseArgs({ options: {
      help: { type: 'boolean', short: 'h' },
      'cert-dir': { type: 'string' },
      'secrets-dir': { type: 'string' },
      purpose: { type: 'string' },
      days: { type: 'string' },
      yes: { type: 'boolean' },
    } }).values
  } catch (error) {
    console.error(error.message)
    console.error(usage)
    process.exitCode = 2
    return
  }
  if (options.help) {
    console.log(usage)
    return
  }
  if (!options.yes && !stdin.isTTY) {
    console.error('Use a terminal for the guided setup or pass --yes for automation.')
    process.exitCode = 2
    return
  }

  const input = options.yes ? null : createInterface({ input: stdin, crlfDelay: Infinity })
  const lines = input?.[Symbol.asyncIterator]()
  async function ask(label, fallback) {
    stdout.write(`${label} [${fallback}]: `)
    const answer = await lines.next()
    if (answer.done) throw new Error('Certificate generation cancelled.')
    return answer.value.trim() || fallback
  }

  let certDirectory, secretsDirectory, purpose, days
  try {
    certDirectory = resolve(options['cert-dir'] ?? (input ? await ask('Certificate directory', 'cert') : 'cert'))
    secretsDirectory = resolve(options['secrets-dir'] ?? (input ? await ask('Password file directory', 'secrets') : 'secrets'))
    purpose = options.purpose ?? (input ? await ask('Certificates to generate (both, signing, encryption)', 'both') : 'both')
    days = options.days ?? (input ? await ask('Validity in days', '730') : '730')
    if (!['both', 'signing', 'encryption'].includes(purpose) || !/^\d+$/.test(days) || Number(days) < 1 || Number(days) > 3650) {
      console.error('Choose both, signing or encryption, and a validity between 1 and 3650 days.')
      process.exitCode = 2
      return
    }

    console.log(`Generate ${purpose} certificate(s), valid for ${days} days.`)
    console.log(`Certificates: ${certDirectory}\nGenerated passwords: ${secretsDirectory}`)
    if (input && !/^(y|yes|s|sim)$/i.test(await ask('Continue?', 'no'))) {
      console.log('Certificate generation cancelled.')
      return
    }
  } finally {
    input?.close()
  }
  openssl(['version'])
  await generate(certDirectory, secretsDirectory, purpose === 'both' ? Object.keys(purposes) : [purpose], days)
}

main().catch(error => {
  console.error(error.message)
  process.exitCode = 1
})
