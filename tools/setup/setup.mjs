import { randomBytes } from 'node:crypto'
import { spawnSync } from 'node:child_process'
import { chmod, link, lstat, mkdir, mkdtemp, readFile, readdir, rm, rmdir, writeFile } from 'node:fs/promises'
import { isIPv4 } from 'node:net'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { createInterface } from 'node:readline'
import { stdin, stdout } from 'node:process'
import { parseArgs } from 'node:util'
import { publishedImages } from './releases.mjs'
import { configuration } from '../../docker/app/configure.mjs'

const root = new URL('../../', import.meta.url)
const template = name => readFile(new URL('docker/app/' + name, root), 'utf8')
const imagePattern = /^[a-zA-Z0-9][a-zA-Z0-9._/:@-]*$/
const usage = 'Usage: node tools/setup/setup.mjs [--image SETUP_IMAGE] [--deployment-image IMAGE] [--bootstrap-user]'
const args = options()
const imageReference = args.image
const imageSetup = imageReference !== undefined
const deployment = imageSetup ? '/deployment' : fileURLToPath(root)
const target = name => join(deployment, name)
const composeName = imageSetup ? 'docker-compose.app.yml' : 'docker-compose.app.local.yml'
const purposes = { signing: 'digitalSignature', encryption: 'keyEncipherment' }
const files = [composeName, 'seccomp.json', '.env', 'appsettings.json', ...Object.keys(purposes).flatMap(purpose =>
  ['cert/' + purpose + '.pfx', 'secrets/oidc-' + purpose + '-password'])]

async function exists(path) {
  try {
    return await lstat(path)
  } catch (error) {
    if (error.code !== 'ENOENT') throw error
    return null
  }
}

function openssl(args) {
  const result = spawnSync('openssl', args, { stdio: ['ignore', 'ignore', 'pipe'] })
  if (result.error?.code === 'ENOENT') throw new Error('Install OpenSSL and make sure openssl is on PATH.')
  if (result.error || result.status !== 0) {
    throw new Error('OpenSSL failed. Check that your installation supports req and pkcs12.')
  }
}

async function ask(question, fallback = '', accept = Boolean) {
  for (;;) {
    stdout.write(question + (fallback ? ' [' + fallback + ']' : '') + ': ')
    const result = await lines.next()
    if (result.done) throw new Error('Setup cancelled before completion.')
    const value = result.value.trim() || fallback
    if (accept(value)) return value
    console.log('Invalid value. Please try again.')
  }
}

function options() {
  try {
    const { values } = parseArgs({ options: {
      image: { type: 'string' },
      'deployment-image': { type: 'string' },
      'bootstrap-user': { type: 'boolean' },
      help: { type: 'boolean', short: 'h' },
    } })
    if (values.help) {
      console.log(usage)
      process.exit(0)
    }
    for (const value of [values.image, values['deployment-image']]) {
      if (value !== undefined && !imagePattern.test(value)) throw new Error('Invalid Docker image reference.')
    }
    if (values['bootstrap-user'] && (values.image !== undefined || !stdin.isTTY))
      throw new Error('--bootstrap-user requires running setup from a checkout in the host terminal.')
    return values
  } catch (error) {
    console.error(error.message)
    console.error(usage)
    process.exit(2)
  }
}

async function selectImage() {
  const localImage = 'bibliotheca-app:latest'
  const fallback = imageSetup ? { image: imageReference, build: false, label: 'Keep the setup image' } :
    { image: localImage, build: true, label: 'Build from this checkout' }
  if (args['deployment-image']) return { image: args['deployment-image'], build: false }
  if (!stdin.isTTY) {
    if (imageSetup) return fallback
    const image = await ask('Docker image (default builds from this checkout)', localImage, value => imagePattern.test(value))
    return { image, build: true }
  }

  let releases = []
  try {
    releases = await publishedImages()
  } catch {
    console.log('Could not check published images. You can keep the default or enter an image manually.')
  }
  const choices = releases.map(release => ({
    image: release.image, build: false, prerelease: release.prerelease,
    label: `${release.tag} (${release.prerelease ? 'pre-release' : 'stable'})`,
  }))
  const stable = choices.findIndex(choice => !choice.prerelease)
  choices.push(fallback)
  choices.push({ label: 'Enter an image reference manually' })
  console.log('Choose the Docker image to deploy.')
  choices.forEach((choice, index) => console.log(`  ${index + 1}. ${choice.label}`))
  const defaultChoice = String(stable < 0 || args['bootstrap-user'] ? choices.length - 1 : stable + 1)
  const answer = await ask('Image choice', defaultChoice,
    value => /^\d+$/.test(value) && Number(value) >= 1 && Number(value) <= choices.length)
  const choice = choices[Number(answer) - 1]
  if (choice.image) return choice
  return { image: await ask('Docker image', '', value => imagePattern.test(value)), build: false }
}

async function composeConfiguration(mode, network, build) {
  let compose = await readFile(new URL('docker-compose.app.yml', root), 'utf8')
  if (!build) compose = compose.replace(/    build:\n(?:      [^\n]+\n)+/, '')
  const ports = /    ports:\n      - [^\n]+\n/
  if (network) {
    compose = compose.replace(ports, '')
    compose = compose.replace('networks: [default, browser-control]', 'networks: [default, browser-control, proxy]')
    compose = compose.replace('\nnetworks:\n', '\nnetworks:\n  proxy:\n    external: true\n    name: ' + JSON.stringify(network) + '\n')
  } else if (mode === 'direct') {
    compose = compose.replace(ports,
      '$&      - "${APP_BIND_ADDRESS:-127.0.0.1}:${APP_HTTPS_PORT:-8901}:8901"\n')
    compose = compose.replace('    tmpfs:\n      - /tmp:rw,nosuid,nodev,size=128m\n    depends_on:\n      bibliotheca:',
      '    volumes:\n      - ${TLS_DIRECTORY:-./cert/tls}:/app/cert/tls:ro\n    tmpfs:\n      - /tmp:rw,nosuid,nodev,size=128m\n    depends_on:\n      bibliotheca:')
  }
  return compose.replace('seccomp=./docker/playwright/seccomp.json', 'seccomp=./seccomp.json')
}

async function setup() {
  if (!process.getuid?.() || !process.getgid?.())
    throw new Error('Run setup as a non-root user and group on Linux.')
  const lock = target('.bibliotheca-setup.lock')
  try {
    await mkdir(lock, { mode: 0o700 })
  } catch (error) {
    if (error.code === 'EEXIST') throw new Error('Setup is already running or was interrupted. See docs/deployment.md.')
    throw error
  }
  try {
    const build = await generate()
    if (args['bootstrap-user']) {
      input.close()
      const compose = ['compose', '-f', composeName]
      const run = command => {
        const result = spawnSync('docker', [...compose, ...command], { cwd: deployment, stdio: 'inherit' })
        if (result.error || result.status !== 0)
          throw new Error('The deployment files are ready. Finish startup and first-user creation using the commands above.')
      }
      run(['up', '-d', build ? '--build' : '--no-build', '--wait'])
      run(['exec', '-w', '/app', 'bibliotheca', 'dotnet', 'Bibliotheca.Backend.dll', 'users', 'create', '--first-only'])
    }
  } finally {
    await rmdir(lock)
  }
}

async function generate() {
  for (const name of ['data', 'temp', 'cert', 'secrets']) {
    const info = await exists(target(name))
    if (info && !info.isDirectory()) throw new Error(name + ' must be a local directory.')
    if (info && (await readdir(target(name))).length)
      throw new Error(name + ' is not empty. See the restore and upgrade instructions in docs/deployment.md.')
  }
  for (const name of files) {
    if (await exists(target(name))) throw new Error(name + ' already exists. Setup is for new installations.')
  }
  openssl(['version'])

  console.log('Configure a new Bibliotheca installation.')
  const origin = await ask('Public HTTPS origin (example https://books.example.org)', '', value => {
    try {
      configuration({ PUBLIC_URL: value, TRUSTED_PROXIES: '127.0.0.1' })
      return true
    } catch {
      return false
    }
  })
  const mode = await ask('TLS mode (proxy or direct)', 'proxy', value => ['proxy', 'direct'].includes(value))
  const networking = mode === 'proxy'
    ? await ask('Networking (host or shared)', 'host', value => ['host', 'shared'].includes(value))
    : 'host'
  const network = networking === 'shared'
    ? await ask('Existing dedicated Docker network name', '', value => /^[a-zA-Z0-9][a-zA-Z0-9_.-]*$/.test(value))
    : ''
  const proxies = mode === 'proxy' ? await ask(network
    ? 'Dedicated network CIDR or connecting proxy IPs/CIDRs, comma-separated'
    : 'Connecting proxy IPs or CIDRs as seen by nginx (may be the Docker gateway)', '', value => {
    try {
      configuration({ PUBLIC_URL: origin, TRUSTED_PROXIES: value })
      return true
    } catch {
      return false
    }
  }) : ''
  const address = network ? '127.0.0.1'
    : await ask('Docker host bind address (IPv4)', mode === 'proxy' ? '127.0.0.1' : '0.0.0.0', isIPv4)
  const validPort = value => /^\d+$/.test(value) && Number(value) >= 1 && Number(value) <= 65535
  const httpPort = network ? '8900' : await ask('Host HTTP port', '8900', validPort)
  const httpsPort = mode === 'direct'
    ? await ask('Host HTTPS port', '8901', value => validPort(value) && Number(value) !== Number(httpPort))
    : '8901'
  const { image, build } = await selectImage()

  if (interrupted) throw new Error('Setup cancelled before completion.')
  console.log('Generating OIDC certificates and deployment files.')
  const stage = await mkdtemp(target('.bibliotheca-setup-'))
  const published = []
  const directories = []
  try {
    const settings = JSON.parse(await template('appsettings.example.json'))
    settings.Authentication = { ...settings.Authentication, BootstrapCode: randomBytes(32).toString('hex') }
    const values = {
      PUBLIC_URL: new URL(origin).origin, TLS_MODE: mode, TRUSTED_PROXIES: proxies.replace(/\s/g, ''),
      APP_UID: process.getuid(), APP_GID: process.getgid(),
      APP_BIND_ADDRESS: address, APP_HTTP_PORT: httpPort, APP_HTTPS_PORT: httpsPort, APP_IMAGE: image,
    }
    const env = (await template('env.example')).replace(/^([A-Z_]+)=.*$/gm,
      (line, key) => Object.hasOwn(values, key) ? key + '=' + values[key] : line)
    await writeFile(join(stage, 'env'), env, { mode: 0o600 })
    await writeFile(join(stage, 'settings'), JSON.stringify(settings, null, 2) + '\n', { mode: 0o600 })
    for (const [purpose, usage] of Object.entries(purposes)) {
      const key = join(stage, purpose + '.key')
      const certificate = join(stage, purpose + '.pem')
      const password = join(stage, purpose + '.password')
      await writeFile(password, randomBytes(32).toString('hex') + '\n', { mode: 0o600 })
      openssl(['req', '-x509', '-newkey', 'rsa:3072', '-nodes', '-sha256', '-days', '730',
        '-subj', '/CN=Bibliotheca OIDC ' + purpose, '-addext', 'basicConstraints=critical,CA:FALSE',
        '-addext', 'keyUsage=critical,' + usage, '-keyout', key, '-out', certificate])
      openssl(['pkcs12', '-export', '-inkey', key, '-in', certificate,
        '-out', join(stage, purpose + '.pfx'), '-passout', 'file:' + password])
    }
    await writeFile(join(stage, composeName), await composeConfiguration(mode, network, build))
    await writeFile(join(stage, 'seccomp.json'), await readFile(new URL('docker/playwright/seccomp.json', root)))
    for (const name of ['data', 'temp', 'cert', 'secrets', ...(mode === 'direct' ? ['cert/tls'] : [])]) {
      if (!(await exists(target(name)))) {
        await mkdir(target(name), { mode: 0o700 })
        directories.push(name)
      }
      await chmod(target(name), mode === 'direct' && name.startsWith('cert') ? 0o750 : 0o700)
    }
    for (const [from, to, privateFile] of [
      ['settings', 'appsettings.json', true],
      ...Object.keys(purposes).flatMap(purpose => [
        [purpose + '.pfx', 'cert/' + purpose + '.pfx', true],
        [purpose + '.password', 'secrets/oidc-' + purpose + '-password', true],
      ]),
      [composeName, composeName, false],
      ['seccomp.json', 'seccomp.json', false],
      ['env', '.env', false],
    ]) {
      const source = join(stage, from)
      await chmod(source, privateFile ? 0o600 : 0o644)
      if (interrupted) throw new Error('Setup cancelled before completion.')
      await link(source, target(to))
      published.push(to)
    }
  } catch (error) {
    for (const name of published.reverse()) await rm(target(name), { force: true })
    for (const name of directories.reverse()) await rmdir(target(name))
    throw error
  } finally {
    await rm(stage, { recursive: true, force: true })
  }

  console.log('\nCreated ' + composeName + ', .env, seccomp.json, appsettings.json, and OIDC certificates and password files.')
  if (mode === 'direct') console.log('Install the HTTPS PEM files in cert/tls with the permissions in docs/deployment.md.')
  else if (network) console.log('Forward HTTPS traffic from the proxy on ' + network + ' to http://bibliotheca:8900.')
  else console.log('Configure the proxy to forward to the published HTTP port with the public Host and HTTPS forwarding headers.')
  if (build) console.log('Build the local image with docker compose -f ' + composeName + ' build bibliotheca.')
  console.log('Start with docker compose -f ' + composeName + ' up -d' + (build ? '.' : ' --no-build.'))
  console.log('For images with the users CLI, create the first user after the API starts:')
  console.log('  docker compose -f ' + composeName + ' exec -w /app bibliotheca dotnet Bibliotheca.Backend.dll users create --first-only')
  console.log('Alternatively, use Authentication.BootstrapCode in appsettings.json to register in the browser. Remove it after registration.')
  console.log('Assign the administrator ID as described in docs/deployment.md.')
  return build
}

const input = createInterface({ input: stdin, crlfDelay: Infinity })
const lines = input[Symbol.asyncIterator]()
let interrupted = false
function cancel() {
  interrupted = true
  input.close()
}
process.on('SIGINT', cancel)
process.on('SIGTERM', cancel)
try {
  await setup()
} catch (error) {
  console.error(error.message)
  process.exitCode = 1
} finally {
  input.close()
}
