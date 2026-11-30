#!/usr/bin/env node
import { chmod, lstat, mkdir, mkdtemp, readFile, rename, rm, writeFile } from 'node:fs/promises'
import { join } from 'node:path'
import { createInterface } from 'node:readline/promises'
import { parseArgs } from 'node:util'

const repository = 'https://raw.githubusercontent.com/labsilva/bibliotheca'
const usage = 'Usage: node install-extractor.mjs <name> [--ref <branch, tag or commit>] [--compose]'

async function download(base, filename, limit) {
  const response = await fetch(`${base}/${filename}`, { signal: AbortSignal.timeout(30_000) })
  if (!response.ok) throw new Error(`${filename}: HTTP ${response.status}`)

  const chunks = []
  let length = 0
  for await (const chunk of response.body) {
    length += chunk.byteLength
    if (length > limit) throw new Error(`${filename} exceeds ${limit} bytes`)
    chunks.push(chunk)
  }
  if (!length) throw new Error(`${filename} is empty`)
  return new TextDecoder('utf-8', { fatal: true }).decode(Buffer.concat(chunks, length))
}

async function installedPackage(path) {
  try {
    return await lstat(path)
  } catch (error) {
    if (error.code !== 'ENOENT') throw error
    return null
  }
}

async function install(name, ref) {
  const base = `${repository}/${encodeURIComponent(ref)}/extractors/${name}`
  const manifestText = await download(base, 'manifest.json', 16_384)
  const manifest = JSON.parse(manifestText)
  if (manifest?.id !== name || manifest.contractVersion !== 1 || manifest.entry !== 'extract.js') {
    throw new Error(`Invalid version 1 manifest for ${name}`)
  }
  const source = await download(base, 'extract.js', 131_072)

  const root = join(process.cwd(), 'extractors')
  const target = join(root, name)
  await mkdir(root, { recursive: true })
  const staging = await mkdtemp(join(root, `.${name}-`))
  const packagePath = join(staging, name)
  const previous = join(staging, 'previous')
  let keepBackup = false
  try {
    // Keep the staged manifest below the discovery directory until both files are ready.
    await mkdir(packagePath)
    await chmod(packagePath, 0o755)
    for (const [filename, contents] of [['manifest.json', manifestText], ['extract.js', source]]) {
      const file = join(packagePath, filename)
      await writeFile(file, contents)
      await chmod(file, 0o644)
    }

    const existing = await installedPackage(target)
    if (existing && !existing.isDirectory()) throw new Error(`${target} must be a local directory`)
    if (existing) await rename(target, previous)
    try {
      await rename(packagePath, target)
    } catch (error) {
      if (existing) {
        keepBackup = true
        await rename(previous, target).catch(() => {
          throw new Error(`Could not restore the previous package. It is saved in ${previous}`, { cause: error })
        })
        keepBackup = false
      }
      throw error
    }
  } finally {
    if (!keepBackup) await rm(staging, { recursive: true, force: true })
  }
  return target
}

async function configureCompose(name) {
  const filename = 'docker-compose.app.yml'
  const info = await installedPackage(filename)
  if (!info?.isFile()) throw new Error(`${filename} must be a local file`)

  const compose = await readFile(filename, 'utf8')
  const lines = compose.split(/\r?\n/)
  const services = lines.findIndex(line => /^services:\s*(?:#.*)?$/.test(line))
  const servicesEnd = lines.findIndex((line, index) => index > services && /^\S/.test(line) && !line.startsWith('#'))
  const service = lines.findIndex((line, index) => index > services &&
    (servicesEnd < 0 || index < servicesEnd) && /^ {2}bibliotheca:\s*(?:#.*)?$/.test(line))
  const serviceEnd = lines.findIndex((line, index) => index > service && /^ {0,2}\S/.test(line) && !line.trimStart().startsWith('#'))
  const volumes = lines.findIndex((line, index) => index > service &&
    (serviceEnd < 0 || index < serviceEnd) && /^ {4}volumes:\s*(?:#.*)?$/.test(line))
  if (services < 0 || service < 0 || volumes < 0 || !/^ {6}-\s+/.test(lines[volumes + 1] ?? '')) {
    throw new Error(`Could not find the standard bibliotheca volumes list in ${filename}`)
  }

  const destination = `/app/bundled-extractors/${name}`
  const mount = `      - ./extractors/${name}:${destination}:ro`
  const nextKey = lines.findIndex((line, index) => index > volumes && /^ {0,4}[^\s#]/.test(line))
  const entries = lines.slice(volumes + 1, nextKey < 0 ? undefined : nextKey)
  if (entries.some(line => line.trimEnd() === mount)) {
    console.log(`${filename} already mounts ${name}.`)
    return
  }
  if (entries.some(line => line.includes(destination))) {
    throw new Error(`${filename} already references ${destination}. Review that mount before updating it.`)
  }

  lines.splice(volumes + 1, 0, mount)
  const staging = await mkdtemp('.extractor-compose-')
  try {
    const updated = join(staging, filename)
    await writeFile(updated, lines.join(compose.includes('\r\n') ? '\r\n' : '\n'))
    await chmod(updated, info.mode & 0o777)
    if (await readFile(filename, 'utf8') !== compose) throw new Error(`${filename} changed during installation`)
    await rename(updated, filename)
  } finally {
    await rm(staging, { recursive: true, force: true })
  }
  console.log(`Added the read-only mount for ${name} to ${filename}.`)
}

async function main() {
  const { values, positionals } = parseArgs({
    options: {
      ref: { type: 'string', default: 'master' },
      compose: { type: 'boolean' },
      help: { type: 'boolean', short: 'h' }
    },
    allowPositionals: true
  })
  if (values.help) {
    console.log(usage)
    return
  }
  const [name] = positionals
  if (positionals.length !== 1 || !/^[a-z][a-z0-9-]{0,63}$/.test(name) || /[^a-z0-9-]/.test(name)) {
    throw new Error('Specify one valid extractor ID.')
  }
  if (!values.ref || values.ref === '.' || values.ref === '..') throw new Error('Specify a valid Git ref.')
  const target = await install(name, values.ref)
  console.log(`Installed ${name} from ${values.ref} in ${target}`)

  if (values.compose) {
    await configureCompose(name)
  } else if (process.stdin.isTTY && await installedPackage('docker-compose.app.yml')) {
    const prompt = createInterface({ input: process.stdin, output: process.stdout })
    let answer
    try {
      answer = await prompt.question('Add the extractor mount to docker-compose.app.yml? [y/N] ')
    } finally {
      prompt.close()
    }
    if (/^(y|yes|s|sim)$/i.test(answer.trim())) await configureCompose(name)
  }
}

main().catch(error => {
  console.error(error.message)
  console.error(usage)
  process.exitCode = 1
})
