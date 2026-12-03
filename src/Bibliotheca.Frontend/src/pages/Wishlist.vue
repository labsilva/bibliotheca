<script setup>
import { nextTick, onMounted, shallowRef, useTemplateRef } from 'vue'
import { faBookmark, faBook, faXmark } from '@fortawesome/free-solid-svg-icons'
import { RouterLink } from 'vue-router'
import api from '@/lib/http.js'
import { getApiBase } from '@/lib/getApiBase'
import { useWishlist } from '@/composables/useWishlist.js'
import WishlistSharing from '@/components/WishlistSharing.vue'
import { useShelves } from '@/composables/useLibraries.js'

const { items, loading, error, load, add, remove } = useWishlist()
const { shelves, loading: loadingShelves, error: shelvesError, refetch: retryShelves, addBookToShelf } = useShelves()
const selection = shallowRef(null)
const shelfId = shallowRef(null)
const busy = shallowRef(false)
const actionError = shallowRef('')
const feedback = shallowRef('')
const removed = shallowRef(null)
const dialog = useTemplateRef('collectionDialog')
const heading = useTemplateRef('heading')
const undoButton = useTemplateRef('undoButton')
let collectionTrigger

onMounted(load)

function cover(item) {
  return item.bookId && item.coverUrl ? getApiBase() + item.coverUrl : item.coverUrl
}

async function choose(item, event) {
  collectionTrigger = event.currentTarget
  selection.value = item
  shelfId.value = null
  actionError.value = ''
  feedback.value = ''
  await nextTick()
  dialog.value?.showModal()
}

function closeCollection() {
  selection.value = null
  actionError.value = ''
  collectionTrigger?.focus({ preventScroll: true })
  collectionTrigger = null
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

async function removeItem(item) {
  await act(async () => {
    await remove(item.id)
    removed.value = item
  }, 'Could not remove this book. Try again.')
  await nextTick()
  if (removed.value === item) undoButton.value?.focus({ preventScroll: true })
}

function undoRemoval() {
  return act(async () => {
    const { providerId, externalId, bookId } = removed.value
    await add(providerId && externalId ? { providerId, externalId } : { bookId })
    removed.value = null
    feedback.value = 'Restored to your wishlist.'
    heading.value?.focus({ preventScroll: true })
  }, 'Could not restore this book. Try again.')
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
    dialog.value.close()
  }, 'Could not add this book to your collection. Try again.')
}
</script>

<template>
  <section class="wishlist">
    <header class="wishlist-heading">
      <span class="heading-icon" aria-hidden="true"><font-awesome-icon :icon="faBookmark" /></span>
      <div class="heading-copy">
        <h1 ref="heading" tabindex="-1">Wishlist</h1>
        <p v-if="items.length">{{ items.length }} {{ items.length === 1 ? 'book saved' : 'books saved' }}</p>
      </div>
      <WishlistSharing class="heading-actions" />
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
    <p v-if="actionError && !selection" role="alert">{{ actionError }}</p>
    <p v-if="feedback" role="status">{{ feedback }}</p>
    <div v-if="removed" class="undo">
      <span role="status">Removed {{ removed.title }} from your wishlist.</span>
      <button ref="undoButton" type="button" :disabled="busy" @click="undoRemoval">Undo</button>
    </div>

    <ul v-if="items.length" class="items">
      <li v-for="item in items" :key="item.id" class="wishlist-card">
        <component
          :is="item.bookId ? RouterLink : item.sourceUrl ? 'a' : 'div'"
          :to="item.bookId ? { name: 'book', params: { id: item.bookId } } : undefined"
          :href="!item.bookId ? item.sourceUrl : undefined"
          :target="!item.bookId && item.sourceUrl ? '_blank' : undefined"
          :rel="!item.bookId && item.sourceUrl ? 'noopener noreferrer' : undefined"
          class="book-link"
        >
          <div class="cover">
            <template v-if="cover(item)">
              <img class="cover-glow" :src="cover(item)" alt="" loading="lazy" referrerpolicy="no-referrer" aria-hidden="true" />
              <img class="cover-art" :src="cover(item)" alt="" loading="lazy" referrerpolicy="no-referrer" />
            </template>
            <font-awesome-icon v-else :icon="faBook" aria-hidden="true" />
          </div>
          <h2>{{ item.title }}</h2>
        </component>
        <p v-if="item.author" class="author">{{ item.author }}</p>
        <p v-if="item.isbn" class="isbn">ISBN {{ item.isbn }}</p>
        <button type="button" class="bookmark" :disabled="busy" :aria-label="`Remove ${item.title} from wishlist`"
                title="Remove from wishlist" @click="removeItem(item)">
          <font-awesome-icon :icon="faBookmark" aria-hidden="true" />
        </button>
        <button type="button" class="primary collection-button" aria-haspopup="dialog" :disabled="busy" @click="choose(item, $event)">
          Add to collection
        </button>
      </li>
    </ul>

    <dialog ref="collectionDialog" class="collection-dialog" aria-labelledby="wishlist-collection-heading"
            @close="closeCollection" @cancel="busy && $event.preventDefault()">
      <form v-if="selection" @submit.prevent="addToCollection(selection)">
        <div class="dialog-heading">
          <h2 id="wishlist-collection-heading">Add to collection</h2>
          <button type="button" aria-label="Close" :disabled="busy" @click="dialog.close()">
            <font-awesome-icon :icon="faXmark" aria-hidden="true" />
          </button>
        </div>
        <div class="selected-book">
          <img v-if="cover(selection)" :src="cover(selection)" alt="" referrerpolicy="no-referrer" />
          <div>
            <strong>{{ selection.title }}</strong>
            <p v-if="selection.author" class="author">{{ selection.author }}</p>
          </div>
        </div>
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
        <p v-if="actionError" role="alert">{{ actionError }}</p>
        <button type="submit" class="primary" :disabled="busy || shelfId === null">Add to collection</button>
      </form>
    </dialog>
  </section>
</template>

<style scoped>
.wishlist {
  --bookmark: #55e5ff;
  padding: clamp(4px, 1.5vw, 20px);
}
.wishlist-heading {
  display: flex;
  align-items: center;
  gap: 16px;
  min-height: 92px;
  margin-bottom: 20px;
  padding: 14px;
  border-radius: 18px;
  background: radial-gradient(ellipse at left, color-mix(in srgb, var(--brand) 25%, transparent), transparent 70%);
}
.heading-actions { margin-inline-start: auto; }
@media (max-width: 700px) {
  .wishlist-heading { flex-wrap: wrap; }
  .heading-actions { flex-basis: 100%; margin-inline-start: 0; }
}
.heading-icon {
  display: grid;
  place-items: center;
  width: 52px;
  height: 52px;
  flex: none;
  border: 1px solid color-mix(in srgb, var(--bookmark) 42%, var(--line));
  border-radius: 15px;
  background: color-mix(in srgb, var(--bookmark) 14%, var(--panel));
  color: var(--bookmark);
  box-shadow: 0 0 26px color-mix(in srgb, var(--bookmark) 22%, transparent);
}
h1 { margin: 0; font-size: clamp(1.7rem, 3.5vw, 2.45rem); }
.heading-copy p, .author { margin: 3px 0 0; color: var(--sub); font-size: .9rem; }
.items {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(min(100%, 12rem), 1fr));
  gap: clamp(10px, 2vw, 18px);
  margin: 0;
  padding: 0;
  list-style: none;
}
.wishlist-card {
  position: relative;
  display: flex;
  flex-direction: column;
  min-width: 0;
  padding: clamp(8px, 1.5vw, 16px);
  border: 1px solid var(--line);
  border-radius: 16px;
  background: linear-gradient(155deg, color-mix(in srgb, var(--brand) 10%, var(--panel)), var(--panel) 65%);
  overflow-wrap: anywhere;
}
.wishlist-card:focus-within { border-color: var(--brand); }
.book-link { display: block; color: inherit; text-decoration: none; }
a.book-link:hover h2 { text-decoration: underline; }
.cover {
  position: relative;
  display: grid;
  place-items: center;
  aspect-ratio: 2 / 3;
  width: min(100%, 12.66rem);
  margin: 0 auto 12px;
  border-radius: 10px;
  background: color-mix(in srgb, var(--brand) 10%, var(--muted));
  isolation: isolate;
  color: var(--sub);
}
.cover img { display: block; width: 100%; height: 100%; object-fit: contain; }
.cover-art { position: absolute; inset: 0; border-radius: inherit; }
.cover-glow { position: absolute; inset: 0; filter: blur(16px); opacity: .48; }
h2 { margin: 0; font-size: 1.05rem; line-height: 1.3; }
.bookmark {
  position: absolute;
  top: 10px;
  right: 10px;
  width: 44px;
}
.collection-button { margin-top: auto; }
.book-link, .wishlist-card .author, .isbn { margin-bottom: 8px; }
.isbn { margin-top: 0; color: var(--sub); font-size: .75rem; }
button, select {
  min-height: 44px;
  padding: 6px 10px;
  border: 1px solid var(--line);
  border-radius: 9px;
  background: var(--muted);
  color: var(--text);
  font: inherit;
  font-size: .875rem;
}
button { cursor: pointer; }
button.bookmark { background: #101a2d; color: var(--bookmark); }
button.bookmark:hover:not(:disabled) { background: #20365a; }
button:disabled { cursor: default; opacity: .6; }
.primary {
  border-color: #3a84ff;
  background: #1258c8;
  color: #fff;
  font-weight: 600;
}
.primary:hover:not(:disabled) { background: #1264dd; }
.collection-dialog {
  box-sizing: border-box;
  width: min(28rem, calc(100% - 24px));
  max-height: calc(100% - 24px);
  padding: 18px;
  border: 1px solid var(--line);
  border-radius: 18px;
  background: var(--panel);
  color: var(--text);
}
.collection-dialog::backdrop { background: rgb(2 7 18 / 72%); }
.collection-dialog form, .collection-dialog label { display: grid; gap: 10px; }
.collection-dialog form { gap: 14px; }
.collection-dialog select { width: 100%; }
.dialog-heading, .selected-book, .undo { display: flex; align-items: center; gap: 12px; }
.dialog-heading { justify-content: space-between; }
.dialog-heading button { width: 44px; flex: none; }
.selected-book img { width: 44px; height: 66px; object-fit: contain; }
.selected-book, .undo { overflow-wrap: anywhere; }
.undo {
  position: fixed;
  z-index: 20;
  inset-inline-end: 16px;
  inset-block-end: max(16px, env(safe-area-inset-bottom));
  box-sizing: border-box;
  max-width: min(28rem, calc(100% - 32px));
  padding: 8px 12px;
  border: 1px solid var(--line);
  border-radius: 12px;
  background: var(--panel);
  box-shadow: 0 8px 28px #0008;
}
.undo span { min-width: 0; }
.undo button { flex: none; }
.view-state {
  max-width: 32rem;
  padding: 18px;
  border: 1px solid var(--line);
  border-radius: 14px;
  background: var(--panel);
  color: var(--sub);
}
.empty-state { display: flex; align-items: center; gap: 12px; }
.empty-state svg { color: var(--bookmark); }
.empty-state p { margin: 0; }
@media (max-width: 650px) {
  .items { grid-template-columns: repeat(auto-fill, minmax(min(100%, 9rem), 1fr)); }
  .collection-dialog {
    width: 100%;
    max-width: none;
    margin: auto 0 0;
    border-radius: 18px 18px 0 0;
    padding-bottom: max(18px, env(safe-area-inset-bottom));
  }
}
@media (max-width: 350px) {
  .items { grid-template-columns: 1fr; }
}
</style>
