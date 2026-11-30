<script setup>
import { onMounted, shallowRef } from 'vue'
import api from '@/lib/http.js'
import { getApiBase } from '@/lib/getApiBase'
import { useWishlist } from '@/composables/useWishlist.js'
import { useShelves } from '@/composables/useLibraries.js'

const { items, loading, error, load, remove } = useWishlist()
const { shelves, loading: loadingShelves, error: shelvesError, refetch: retryShelves, addBookToShelf } = useShelves()
const selection = shallowRef(null)
const shelfId = shallowRef(null)
const busy = shallowRef(false)
const actionError = shallowRef('')
const feedback = shallowRef('')

onMounted(load)

function cover(item) {
  return item.bookId && item.coverUrl ? getApiBase() + item.coverUrl : item.coverUrl
}

function choose(item) {
  selection.value = item.id === selection.value ? null : item.id
  shelfId.value = null
  actionError.value = ''
  feedback.value = ''
}

async function act(action, failure) {
  busy.value = true
  actionError.value = ''
  feedback.value = ''
  try {
    await action()
  } catch {
    actionError.value = failure
  } finally {
    busy.value = false
  }
}

function removeItem(item) {
  return act(async () => {
    await remove(item.id)
    if (selection.value === item.id) selection.value = null
    feedback.value = 'Removed from your wishlist.'
  }, 'Could not remove this book. Try again.')
}

function addToCollection(item) {
  const shelf = shelves.value.find(candidate => candidate.shelveId === shelfId.value)
  if (!shelf) return
  return act(async () => {
    if (item.bookId) {
      await addBookToShelf(shelf.shelve, item.bookId)
      feedback.value = 'Added to your collection.'
    } else {
      const { status } = await api.post('/api/external-editions/import', {
        providerId: item.providerId, externalId: item.externalId, shelfId: shelf.shelveId,
      })
      feedback.value = status === 202 ? 'Queued for import into your collection.' : 'Added to your collection.'
    }
    selection.value = null
  }, 'Could not add this book to your collection. Try again.')
}
</script>

<template>
  <section class="wishlist">
    <h1>Wishlist</h1>
    <p v-if="loading" role="status">Loading your wishlist…</p>
    <div v-else-if="error">
      <p role="alert">{{ error }}</p>
      <button type="button" @click="load">Try again</button>
    </div>
    <p v-else-if="!items.length">Your wishlist is empty. Add a book from its details or from search results.</p>
    <p v-if="actionError" role="alert">{{ actionError }}</p>
    <p v-if="feedback" role="status">{{ feedback }}</p>
    <ul class="items">
      <li v-for="item in items" :key="item.id">
        <img v-if="cover(item)" :src="cover(item)" alt="" loading="lazy" referrerpolicy="no-referrer" />
        <div>
          <h2>
            <RouterLink v-if="item.bookId" :to="{ name: 'book', params: { id: item.bookId } }">{{ item.title }}</RouterLink>
            <a v-else-if="item.sourceUrl" :href="item.sourceUrl" rel="noopener noreferrer" target="_blank">{{ item.title }}</a>
            <template v-else>{{ item.title }}</template>
          </h2>
          <p v-if="item.author">{{ item.author }}</p>
          <p v-if="item.isbn">ISBN {{ item.isbn }}</p>
          <div class="actions">
            <button type="button" :disabled="busy" :aria-expanded="selection === item.id" @click="choose(item)">Add to collection</button>
            <button type="button" :disabled="busy" @click="removeItem(item)">Remove</button>
          </div>
          <form v-if="selection === item.id" @submit.prevent="addToCollection(item)">
            <label>
              Destination shelf
              <select v-model="shelfId" required :disabled="busy || loadingShelves">
                <option :value="null" disabled>Choose a shelf</option>
                <option v-for="shelf in shelves" :key="shelf.shelveId" :value="shelf.shelveId">{{ shelf.shelve }}</option>
              </select>
            </label>
            <p v-if="loadingShelves" role="status">Loading shelves…</p>
            <p v-else-if="shelvesError" role="alert">Could not load shelves. <button type="button" @click="retryShelves">Try again</button></p>
            <p v-else-if="!shelves.length">Create a shelf in your library first.</p>
            <button type="submit" :disabled="busy || shelfId === null">Confirm</button>
          </form>
        </div>
      </li>
    </ul>
  </section>
</template>

<style scoped>
.wishlist { padding: clamp(12px, 3vw, 28px); }
.items { display: grid; gap: 12px; list-style: none; padding: 0; }
.items li {
  display: flex;
  align-items: flex-start;
  gap: 12px;
  padding: 12px;
  background: var(--panel);
  border: 1px solid var(--line);
  border-radius: 10px;
}
.items li > div { min-width: 0; overflow-wrap: anywhere; }
img { width: clamp(45px, 12vw, 80px); aspect-ratio: 2 / 3; object-fit: contain; }
h2 { font-size: 1.1rem; margin: 0; }
p { margin: 6px 0; }
a { color: inherit; }
.actions, form { display: flex; flex-wrap: wrap; gap: 8px; align-items: end; margin-top: 10px; }
label { display: grid; gap: 4px; max-width: 100%; }
button, select {
  min-height: 44px;
  padding: 4px 10px;
  border: 1px solid var(--line);
  border-radius: 8px;
  background: var(--panel);
  color: var(--text);
  font: inherit;
}
</style>
