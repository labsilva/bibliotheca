import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'
import { onMounted, onUnmounted, ref } from 'vue'
import { getAccessToken } from '@/auth/oidc'
import { getApiBase } from '@/lib/getApiBase'

const retryDelays = [1000, 3000, 10000]
const maximumRetryDelay = 30000

export function useBooksHub(onBookImported, onConnected) {
  const connected = ref(false)
  let connection
  let retry
  let starting = false
  let reconnecting = false
  let disposed = false

  function handleBookImported(payload) {
    if (!disposed) onBookImported?.(payload)
  }

  function markConnected() {
    if (disposed) return
    reconnecting = false
    connected.value = true
    onConnected?.()
  }

  function scheduleRetry(attempt) {
    clearTimeout(retry)
    if (!disposed && navigator.onLine)
      retry = setTimeout(() => start(attempt + 1), retryDelays[attempt] ?? maximumRetryDelay)
  }

  async function start(attempt = 0) {
    clearTimeout(retry)
    if (disposed || starting || reconnecting || connected.value || !navigator.onLine) return
    starting = true
    try {
      await connection.start()
    } catch {
      // Transport errors can include the URL and its credentials.
      scheduleRetry(attempt)
      return
    } finally {
      starting = false
    }
    markConnected()
  }

  function onOnline() {
    void start()
  }

  onMounted(() => {
    connection = new HubConnectionBuilder()
      .withUrl(getApiBase() + '/api/bibliotheca-hub', {
        accessTokenFactory: async () => (await getAccessToken()) ?? '',
      })
      .configureLogging(LogLevel.None)
      .withAutomaticReconnect()
      .build()
    connection.on('BookImported', handleBookImported)
    connection.onreconnecting(() => {
      reconnecting = true
      connected.value = false
    })
    connection.onreconnected(markConnected)
    connection.onclose(() => {
      reconnecting = false
      connected.value = false
      scheduleRetry(0)
    })
    window.addEventListener('online', onOnline)
    void start()
  })

  onUnmounted(async () => {
    disposed = true
    clearTimeout(retry)
    window.removeEventListener('online', onOnline)
    if (!connection) return
    connection.off('BookImported', handleBookImported)
    try {
      await connection.stop()
    } catch {
      // Unmount cleanup must not emit errors containing transport URLs.
    }
  })

  return { connected }
}
