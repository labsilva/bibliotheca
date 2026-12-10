import net from 'node:net'

// This is a pair of fixed TCP relays, never a forward/CONNECT proxy. The API
// network has no browser on it, and browser peers cannot select an API target.
export async function startControl({
  host = '0.0.0.0', target = 'playwright', ports = [8080, 8081], idleTimeoutMs = 60000,
  debug = process.env.PLAYWRIGHT_NETWORK_DEBUG === '1', log = console.error,
} = {}) {
  const report = (event, fields) => log(JSON.stringify({ service: 'browser-control', event, ...fields }))
  const sockets = new Set()
  const servers = []
  const close = async () => {
    for (const socket of sockets) socket.destroy()
    await Promise.all(servers.map(server => new Promise(resolve => server.close(resolve))))
  }
  try {
    for (const port of ports) {
      const server = net.createServer(client => {
        sockets.add(client)
        const upstream = net.connect({ host: target, port })
        sockets.add(upstream)
        const started = Date.now()
        let connected = false
        let closing = false
        const details = () => ({ port, connected, elapsedMs: Date.now() - started })
        const destroy = () => { closing = true; client.destroy(); upstream.destroy() }
        upstream.once('connect', () => {
          connected = true
          if (debug) report('relay_connected', details())
        })
        for (const [peer, socket] of [['api', client], ['playwright', upstream]]) {
          socket.on('error', error => {
            if (!closing) report('relay_socket_error', { ...details(), peer, code: error.code })
            destroy()
          })
          socket.on('close', () => {
            sockets.delete(socket)
            if (!closing && debug) report('relay_peer_closed', { ...details(), peer })
            destroy()
          })
          socket.setTimeout(idleTimeoutMs, () => {
            if (!closing) report('relay_idle_timeout', { ...details(), peer, idleTimeoutMs })
            destroy()
          })
        }
        client.pipe(upstream).pipe(client)
      })
      server.maxConnections = 32
      server.dropMaxConnection = true
      servers.push(server)
      await new Promise((resolve, reject) => {
        server.once('error', reject)
        server.listen(port, host, resolve)
      })
    }
    report('relay_ready', { ports, idleTimeoutMs })
    return { servers, close }
  } catch (error) { await close(); throw error }
}

if (process.argv[1]?.replaceAll('\\', '/').endsWith('/control.mjs')) {
  const control = await startControl()
  for (const signal of ['SIGINT', 'SIGTERM']) process.once(signal, async () => {
    await control.close()
    process.exit(0)
  })
}
