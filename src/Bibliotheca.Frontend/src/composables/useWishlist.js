import { onScopeDispose, shallowRef } from 'vue'
import api from '@/lib/http.js'

const changes = new EventTarget()

export function useWishlist() {
  const items = shallowRef([])
  const loading = shallowRef(false)
  const loaded = shallowRef(false)
  const error = shallowRef('')
  const lifecycle = new AbortController()
  const options = { signal: lifecycle.signal }
  let version = 0
  let observed = false
  function invalidate() {
    version++
    loaded.value = false
    if (observed) load()
  }
  changes.addEventListener('change', invalidate, options)
  onScopeDispose(() => lifecycle.abort())

  async function load() {
    observed = true
    if (loaded.value || loading.value || lifecycle.signal.aborted) return
    const requestVersion = version
    loading.value = true
    error.value = ''
    try {
      const { data } = await api.get('/api/wishlist', options)
      if (lifecycle.signal.aborted || version !== requestVersion) return
      items.value = Array.isArray(data) ? data : []
      loaded.value = true
    } catch {
      if (!lifecycle.signal.aborted) error.value = 'Could not load your wishlist.'
    } finally {
      loading.value = false
      if (version !== requestVersion) load()
    }
  }

  function notifyOthers() {
    changes.removeEventListener('change', invalidate)
    changes.dispatchEvent(new Event('change'))
    changes.addEventListener('change', invalidate, options)
  }

  async function add(target) {
    const { data } = await api.post('/api/wishlist', target, options)
    if (lifecycle.signal.aborted) return
    items.value = [data, ...items.value.filter(item => item.id !== data.id)]
    notifyOthers()
  }

  async function remove(id) {
    await api.delete('/api/wishlist/' + id, options)
    if (lifecycle.signal.aborted) return
    items.value = items.value.filter(item => item.id !== id)
    notifyOthers()
  }

  return { items, loading, loaded, error, load, add, remove }
}
