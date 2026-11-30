<script setup>
import { onMounted, shallowRef } from 'vue'
import { faBookmark, faBook, faPlus } from '@fortawesome/free-solid-svg-icons'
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
    <header class="wishlist-heading">
      <span class="heading-icon" aria-hidden="true"><font-awesome-icon :icon="faBookmark" /></span>
      <div>
        <h1>Wishlist</h1>
        <p v-if="items.length">{{ items.length }} {{ items.length === 1 ? 'book saved' : 'books saved' }}</p>
      </div>
    </header>
    <p v-if="loading" class="view-state" role="status">Loading your wishlist…</p>
    <div v-else-if="error" class="view-state">
      <p role="alert">{{ error }}</p>
      <button type="button" @click="load">Try again</button>
    </div>
    <div v-else-if="!items.length" class="view-state empty-state">
      <font-awesome-icon :icon="faBookmark" aria-hidden="true" />
      <p>Your wishlist is empty. Add a book from its details or from search results.</p>
    </div>
    <p v-if="actionError" role="alert">{{ actionError }}</p>
    <p v-if="feedback" role="status">{{ feedback }}</p>
    <ul v-if="items.length" class="items">
      <li v-for="item in items" :key="item.id" class="wishlist-card">
        <div class="cover">
          <img v-if="cover(item)" :src="cover(item)" alt="" loading="lazy" referrerpolicy="no-referrer" />
          <font-awesome-icon v-else :icon="faBook" aria-hidden="true" />
        </div>
        <div class="details">
          <h2>
            <RouterLink v-if="item.bookId" :to="{ name: 'book', params: { id: item.bookId } }">{{ item.title }}</RouterLink>
            <a v-else-if="item.sourceUrl" :href="item.sourceUrl" rel="noopener noreferrer" target="_blank">{{ item.title }}</a>
            <template v-else>{{ item.title }}</template>
          </h2>
          <p v-if="item.author" class="author">{{ item.author }}</p>
          <p v-if="item.isbn" class="isbn">ISBN {{ item.isbn }}</p>
          <div class="actions">
            <button type="button" class="primary" :disabled="busy" :aria-expanded="selection === item.id" @click="choose(item)">
              <font-awesome-icon :icon="faPlus" aria-hidden="true" /> Add to collection
            </button>
            <button type="button" class="secondary" :disabled="busy" @click="removeItem(item)">Remove</button>
          </div>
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
          <button type="submit" class="primary" :disabled="busy || shelfId === null">Confirm</button>
        </form>
      </li>
    </ul>
  </section>
</template>

<style scoped>
.wishlist { padding: clamp(4px, 1.5vw, 20px); }
.wishlist-heading {
  display: flex;
  align-items: center;
  gap: 14px;
  margin-bottom: 24px;
}
.heading-icon {
  display: grid;
  place-items: center;
  width: 48px;
  height: 48px;
  flex: none;
  border: 1px solid color-mix(in srgb, var(--brand) 35%, var(--line));
  border-radius: 14px;
  background: color-mix(in srgb, var(--brand) 14%, var(--panel));
  color: var(--brand);
}
h1 { margin: 0; font-size: clamp(1.55rem, 3vw, 2.1rem); }
.wishlist-heading p { margin: 3px 0 0; color: var(--sub); font-size: .9rem; }
.items {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(min(100%, 22rem), 1fr));
  align-items: start;
  gap: 16px;
  margin: 0;
  padding: 0;
  list-style: none;
}
.wishlist-card {
  display: grid;
  grid-template-columns: clamp(64px, 8vw, 100px) minmax(0, 1fr);
  align-items: start;
  gap: 14px;
  padding: 14px;
  border: 1px solid var(--line);
  border-radius: 14px;
  background: var(--panel);
}
.wishlist-card:focus-within { border-color: var(--brand); }
.cover {
  display: grid;
  place-items: center;
  overflow: hidden;
  aspect-ratio: 2 / 3;
  border-radius: 8px;
  background: var(--muted);
  color: var(--sub);
}
.cover img { display: block; width: 100%; height: 100%; object-fit: contain; }
.details { display: grid; align-content: start; gap: 5px; overflow-wrap: anywhere; }
h2 { margin: 0; font-size: 1.05rem; line-height: 1.3; }
.details p { margin: 0; }
.author { color: var(--sub); font-size: .9rem; }
.isbn { color: var(--sub); font-size: .75rem; font-variant-numeric: tabular-nums; }
a { color: inherit; text-decoration: none; }
a:hover { color: var(--brand); text-decoration: underline; }
.actions, form { display: flex; flex-wrap: wrap; align-items: end; gap: 8px; }
.actions { margin-top: 5px; }
form {
  grid-column: 1 / -1;
  padding-top: 12px;
  border-top: 1px solid var(--line);
}
form p { flex-basis: 100%; margin: 0; }
label { display: grid; gap: 4px; min-width: 0; max-width: 100%; }
button, select {
  min-height: 44px;
  padding: 6px 10px;
  border: 1px solid var(--line);
  border-radius: 8px;
  background: var(--muted);
  color: var(--text);
  font: inherit;
  font-size: .875rem;
}
button { cursor: pointer; }
button:disabled { cursor: default; opacity: .6; }
.primary {
  border-color: color-mix(in srgb, var(--brand) 45%, var(--line));
  background: color-mix(in srgb, var(--brand) 19%, var(--panel));
}
.primary:hover:not(:disabled) { background: color-mix(in srgb, var(--brand) 30%, var(--panel)); }
.primary svg { margin-inline-end: 4px; }
.secondary { background: transparent; color: var(--sub); border-color: transparent; }
.secondary:hover:not(:disabled) { background: var(--muted); color: var(--text); }
.view-state {
  max-width: 32rem;
  padding: 18px;
  border: 1px solid var(--line);
  border-radius: 14px;
  background: var(--panel);
  color: var(--sub);
}
.empty-state { display: flex; align-items: center; gap: 12px; }
.empty-state svg { color: var(--brand); }
.empty-state p { margin: 0; }
</style>
