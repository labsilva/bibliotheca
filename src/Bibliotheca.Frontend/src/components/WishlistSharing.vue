<script setup>
import { onMounted, onScopeDispose, shallowRef, watch } from 'vue'
import api from '@/lib/http.js'

const base = '/api/wishlist'
const controller = new AbortController()
const visibility = shallowRef(null)
const visibilityError = shallowRef('')
const saving = shallowRef(false)
const owners = shallowRef([])
const selected = shallowRef('')
const books = shallowRef(null)
const sharedError = shallowRef('')
const loading = shallowRef(false)

onScopeDispose(() => controller.abort())
onMounted(async () => {
  try {
    const { data } = await api.get(base + '/visibility', { signal: controller.signal })
    visibility.value = data.isPublic
  } catch {
    if (!controller.signal.aborted) visibilityError.value = 'Could not load wishlist visibility.'
  }
})

async function setVisibility(event) {
  const isPublic = event.target.value === 'public'
  event.target.value = visibility.value ? 'public' : 'private'
  saving.value = true
  visibilityError.value = ''
  try {
    await api.put(base + '/visibility', { isPublic }, { signal: controller.signal })
    visibility.value = isPublic
  } catch {
    if (!controller.signal.aborted) visibilityError.value = 'Could not save wishlist visibility. Try again.'
  } finally { saving.value = false }
}

async function loadShared() {
  owners.value = []
  selected.value = ''
  books.value = null
  sharedError.value = ''
  loading.value = true
  try {
    const { data } = await api.get(base + '/shared', { signal: controller.signal })
    owners.value = data
  } catch {
    if (!controller.signal.aborted) sharedError.value = 'Could not load shared wishlists.'
  } finally { loading.value = false }
}

watch(selected, async (id, _, cleanup) => {
  books.value = null
  if (!id) return
  const request = new AbortController()
  cleanup(() => request.abort())
  sharedError.value = ''
  try {
    const { data } = await api.get(base + '/shared/' + encodeURIComponent(id), { signal: request.signal })
    if (!request.signal.aborted) books.value = data
  } catch (error) {
    if (!request.signal.aborted) sharedError.value = error.response?.status === 404
      ? 'This wishlist is no longer shared.' : 'Could not load this wishlist.'
  }
})

function toggleShared(event) {
  if (event.currentTarget.open) loadShared()
  else selected.value = ''
}
</script>

<template>
  <div class="wishlist-sharing">
    <label for="wishlist-visibility">Wishlist visibility</label>
    <select id="wishlist-visibility" :value="visibility ? 'public' : 'private'"
            :disabled="saving || visibility === null" @change="setVisibility">
      <option value="private">Private</option>
      <option value="public">Public within this installation</option>
    </select>
    <p v-if="visibilityError" role="alert">{{ visibilityError }}</p>

    <details @toggle="toggleShared">
      <summary>Shared wishlists</summary>
      <p v-if="loading" role="status">Loading shared wishlists…</p>
      <p v-else-if="sharedError" role="alert">{{ sharedError }}</p>
      <p v-if="!loading && !sharedError && !owners.length">No other users have shared a wishlist.</p>
      <template v-if="owners.length">
        <label for="shared-wishlist-owner">Choose a shared wishlist</label>
        <select id="shared-wishlist-owner" v-model="selected" :disabled="loading">
          <option value="">Select a reader</option>
          <option v-for="owner in owners" :key="owner.id" :value="owner.id">{{ owner.name }}</option>
        </select>
      </template>
      <p v-if="selected && !books && !sharedError" role="status">Loading wishlist…</p>
      <p v-if="books && !books.length">This wishlist is empty.</p>
      <ul v-if="books?.length">
        <li v-for="book in books" :key="book.id">
          <RouterLink v-if="book.bookId" :to="{ name: 'book', params: { id: book.bookId } }">{{ book.title }}</RouterLink>
          <span v-else>{{ book.title }}</span>
          <small v-if="book.author"> · {{ book.author }}</small>
        </li>
      </ul>
    </details>
  </div>
</template>

<style scoped>
.wishlist-sharing {
  border: 1px solid var(--line);
  border-radius: var(--radius);
  background: var(--panel);
  padding: 1rem;
  margin-block: 1rem;
}

label { display: block; margin-bottom: .35rem; }
select { max-width: 100%; }
details { margin-top: .9rem; }
summary { cursor: pointer; color: var(--brand-glow); }
details label { margin-top: .75rem; }
li { margin-block: .4rem; overflow-wrap: anywhere; }
small { color: var(--sub); }
</style>
