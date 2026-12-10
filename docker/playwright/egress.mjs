import http from 'node:http'
import net from 'node:net'
import { lookup } from 'node:dns/promises'

// Resolve once, validate every returned address, then connect to that exact IP.
// IPv6 is denied deliberately, including IPv4-mapped and transition addresses.
export function publicIPv4(address) {
  if (net.isIP(address) !== 4) return false
  const [a, b] = address.split('.').map(Number)
  return !(a === 0 || a === 10 || a === 127 || a >= 224 ||
    (a === 100 && b >= 64 && b <= 127) || (a === 169 && b === 254) ||
    (a === 172 && b >= 16 && b <= 31) || (a === 192 && [0, 168].includes(b)) ||
    (a === 198 && [18, 19, 51].includes(b)) || (a === 203 && b === 0))
}

export async function destination(host, port, resolve = lookup) {
  if (Number(port) !== 443 || net.isIP(host) || !/^[a-z0-9.-]+$/i.test(host)) throw new Error('Forbidden destination')
  const addresses = await resolve(host, { all: true, family: 4 })
  if (!addresses.length || addresses.some(({ address }) => !publicIPv4(address))) throw new Error('Forbidden address')
  return addresses[0].address
}

function approvedHost(authorization, hostname) {
  const encoded = /^Basic ([A-Za-z0-9+/]+={0,2})$/i.exec(authorization)?.[1]
  if (!encoded) return false
  const credentials = Buffer.from(encoded, 'base64').toString()
  const scope = /^extractor:([A-Za-z0-9_-]+)$/.exec(credentials)?.[1]
  return scope !== undefined && Buffer.from(scope, 'base64url').toString().split('\n').includes(hostname)
}

export function startEgress(host = '127.0.0.1', {
  port = 8082, maxConnections = 32, timeout = 60000, resolve = lookup, connect = net.connect, scoped = false,
  debug = process.env.PLAYWRIGHT_NETWORK_DEBUG === '1', log = console.error,
} = {}) {
  const report = (event, fields = {}) => log(JSON.stringify({ service: 'browser-egress', event, scoped, ...fields }))
  const proxy = http.createServer({ maxHeaderSize: 8192, headersTimeout: 10000, requestTimeout: 10000 },
    (request, response) => response.writeHead(403).end())
  // Count pending DNS resolutions too: a browser cannot create an unbounded
  // number of sockets/resolutions by opening CONNECT requests concurrently.
  const clients = new Set()
  let resolving = 0
  proxy.maxConnections = maxConnections * 2
  proxy.dropMaxConnection = true
  proxy.on('connect', async (request, client, head) => {
    if (clients.size >= maxConnections || resolving >= maxConnections) {
      report('proxy_capacity_exhausted', { active: clients.size, resolving, maxConnections })
      client.end('HTTP/1.1 503 Service Unavailable\r\nConnection: close\r\n\r\n')
      return
    }
    clients.add(client)
    let upstream
    let stage = 'request'
    let hostname
    let targetOrigin
    const started = Date.now()
    const details = () => ({ stage, hostname, elapsedMs: Date.now() - started })
    client.on('error', () => upstream?.destroy())
    client.on('close', () => {
      clients.delete(client)
      upstream?.destroy()
    })
    // Socket inactivity alone does not bound DNS work: a peer can keep sending
    // bytes. Enforce a separate deadline until the upstream is connected.
    const pending = setTimeout(() => {
      report('proxy_connect_timeout', { ...details(), timeoutMs: timeout })
      client.destroy()
    }, timeout)
    client.once('close', () => clearTimeout(pending))
    client.setTimeout(timeout, () => client.destroy())
    try {
      const target = new URL(`https://${request.url}`)
      if (target.username || target.password || target.pathname !== '/' || target.search || target.hash) throw new Error('Invalid target')
      targetOrigin = target.origin
      if (scoped && !request.headers['proxy-authorization']) {
        clearTimeout(pending)
        client.end('HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm="extractor"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n')
        return
      }
      // Chromium supplies this scope from the trusted browser context, never from page headers.
      if (scoped && !approvedHost(request.headers['proxy-authorization'], target.hostname)) throw new Error('Host outside extractor scope')
      // Only a host approved for this context can appear in diagnostics.
      if (scoped) hostname = target.hostname
      stage = 'dns'
      let address
      resolving++
      try { address = await destination(target.hostname, target.port || 443, resolve) }
      finally { resolving-- }
      if (client.destroyed) return
      stage = 'tcp'
      upstream = connect({ host: address, port: 443 })
      upstream.setTimeout(timeout, () => {
        if (stage === 'tunnel' && debug) report('proxy_tunnel_idle', { ...details(), timeoutMs: timeout })
        upstream.destroy()
      })
      upstream.on('error', error => {
        if (!client.destroyed) report('proxy_upstream_error', { ...details(), code: error.code })
        client.destroy()
      })
      upstream.once('connect', () => {
        clearTimeout(pending)
        stage = 'tunnel'
        if (debug) report('proxy_connected', details())
        client.write('HTTP/1.1 200 Connection Established\r\n\r\n')
        if (head.length) upstream.write(head)
        client.pipe(upstream).pipe(client)
      })
    } catch (error) {
      clearTimeout(pending)
      if (!client.destroyed)
        report('proxy_connect_rejected', { ...details(), targetOrigin, code: error.code ?? 'POLICY_REJECTED' })
      client.end('HTTP/1.1 403 Forbidden\r\nConnection: close\r\n\r\n')
    }
  })
  // http.Server.close does not close upgraded CONNECT sockets by itself.
  proxy.on('close', () => { for (const client of clients) client.destroy() })
  return new Promise((resolve, reject) => {
    proxy.once('error', reject)
    proxy.listen(port, host, () => {
      report('proxy_ready', { port: proxy.address().port, maxConnections, timeoutMs: timeout })
      resolve(proxy)
    })
  })
}

if (import.meta.main) {
  if (process.argv[2] === '--extractor-local') {
    const proxy = await startEgress('127.0.0.1', { port: 0, scoped: true })
    console.log(proxy.address().port)
  } else {
    await startEgress('0.0.0.0')
    await startEgress('0.0.0.0', { port: 8083, scoped: true })
  }
}
