<script setup>
import { onMounted, onScopeDispose, shallowRef, useTemplateRef, watch } from 'vue'
import { faAngleDown, faCheck, faLayerGroup, faLock, faUsers, faXmark } from '@fortawesome/free-solid-svg-icons'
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
const visibilityMenu = useTemplateRef('visibilityMenu')
const visibilityTrigger = useTemplateRef('visibilityTrigger')
const sharedDialog = useTemplateRef('sharedDialog')

onScopeDispose(() => {
  controller.abort()
  document.removeEventListener('pointerdown', dismissVisibility)
})
onMounted(async () => {
  document.addEventListener('pointerdown', dismissVisibility)
  try {
    const { data } = await api.get(base + '/visibility', { signal: controller.signal })
    visibility.value = data.isPublic
  } catch {
    if (!controller.signal.aborted) visibilityError.value = 'Could not load wishlist visibility.'
  }
})

function closeVisibility(restoreFocus = false) {
  if (!visibilityMenu.value?.open) return
  visibilityMenu.value.open = false
  if (restoreFocus) visibilityTrigger.value.focus()
}

function dismissVisibility(event) {
  const target = event.type === 'focusout' ? event.relatedTarget : event.target
  if (target && !visibilityMenu.value?.contains(target)) closeVisibility()
}

async function setVisibility(isPublic) {
  closeVisibility(true)
  if (saving.value || visibility.value === isPublic) return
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
  sharedError.value = ''
  const request = new AbortController()
  cleanup(() => request.abort())
  try {
    const { data } = await api.get(base + '/shared/' + encodeURIComponent(id), { signal: request.signal })
    if (!request.signal.aborted) books.value = data
  } catch (error) {
    if (!request.signal.aborted) sharedError.value = error.response?.status === 404
      ? 'This wishlist is no longer shared.' : 'Could not load this wishlist.'
  }
})

function openShared() {
  closeVisibility()
  sharedDialog.value.showModal()
  if (!loading.value) loadShared()
}
</script>

<template>
  <div class="wishlist-sharing">
    <details ref="visibilityMenu" class="visibility"
             @focusout="dismissVisibility" @keydown.esc.stop="closeVisibility(true)">
      <summary ref="visibilityTrigger" class="toolbar-control" :class="{ public: visibility }"
               :aria-label="visibility === null ? 'Wishlist visibility' : `Wishlist visibility: ${visibility ? 'Public' : 'Private'}`">
        <font-awesome-icon :icon="visibility ? faUsers : faLock" aria-hidden="true" />
        {{ visibility === null ? 'Visibility' : visibility ? 'Public' : 'Private' }}
        <font-awesome-icon :icon="faAngleDown" aria-hidden="true" />
      </summary>
      <div class="visibility-options" aria-label="Wishlist visibility">
        <p v-if="visibility === null && !visibilityError" role="status">Loading visibility…</p>
        <button type="button" :disabled="saving || visibility === null" :aria-pressed="visibility === false"
                @click="setVisibility(false)">
          <span>Private</span>
          <font-awesome-icon v-if="visibility === false" :icon="faCheck" aria-hidden="true" />
        </button>
        <button type="button" :disabled="saving || visibility === null" :aria-pressed="visibility === true"
                @click="setVisibility(true)">
          <span>Public <small>Visible to users of this installation</small></span>
          <font-awesome-icon v-if="visibility === true" :icon="faCheck" aria-hidden="true" />
        </button>
      </div>
    </details>
    <button type="button" class="toolbar-control" @click="openShared">
      <font-awesome-icon :icon="faLayerGroup" aria-hidden="true" />
      Shared wishlists
    </button>
    <p v-if="visibilityError" class="toolbar-feedback" role="alert">{{ visibilityError }}</p>

    <dialog ref="sharedDialog" class="shared-dialog" aria-labelledby="shared-wishlist-heading"
            @close="selected = ''">
      <header>
        <h2 id="shared-wishlist-heading">Shared wishlists</h2>
        <form method="dialog">
          <button type="submit" class="toolbar-control" aria-label="Close shared wishlists">
            <font-awesome-icon :icon="faXmark" aria-hidden="true" />
          </button>
        </form>
      </header>
      <p v-if="loading" role="status">Loading shared wishlists…</p>
      <p v-else-if="sharedError" role="alert">{{ sharedError }}</p>
      <p v-if="!loading && !sharedError && !owners.length">No other users have shared a wishlist.</p>
      <div v-if="owners.length" class="readers" role="group" aria-label="Choose a shared wishlist">
        <button v-for="owner in owners" :key="owner.id" type="button"
                :aria-pressed="selected === owner.id" @click="selected = owner.id">
          {{ owner.name }}
        </button>
      </div>
      <p v-if="selected && !books && !sharedError" role="status">Loading wishlist…</p>
      <p v-if="books && !books.length">This wishlist is empty.</p>
      <ul v-if="books?.length">
        <li v-for="book in books" :key="book.id">
          <RouterLink v-if="book.bookId" :to="{ name: 'book', params: { id: book.bookId } }"
                      @click="sharedDialog.close()">{{ book.title }}</RouterLink>
          <span v-else>{{ book.title }}</span>
          <small v-if="book.author"> · {{ book.author }}</small>
        </li>
      </ul>
    </dialog>
  </div>
</template>

<style scoped>
.wishlist-sharing, .readers {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: .55rem;
}

.toolbar-control {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: .5rem;
  min-height: 44px;
  padding: .5rem .85rem;
  border: 1px solid var(--line);
  border-radius: var(--radius);
  background: var(--panel);
  color: inherit;
  font: inherit;
  cursor: pointer;
}

.toolbar-control:hover, .visibility[open] > summary { border-color: var(--brand); }
.toolbar-control.public { color: var(--bookmark); border-color: var(--bookmark); }
.visibility { position: relative; }
summary::-webkit-details-marker { display: none; }
.visibility-options {
  position: absolute;
  z-index: 2;
  inset-block-start: calc(100% + .4rem);
  inset-inline-end: 0;
  width: min(17rem, 75vw);
  padding: .35rem;
  border: 1px solid var(--line);
  border-radius: var(--radius);
  background: var(--panel);
  box-shadow: 0 12px 30px rgb(0 0 0 / 35%);
}

.visibility-options button {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: .5rem;
  width: 100%;
  min-height: 44px;
  background: transparent;
  border-color: transparent;
  text-align: start;
}
.visibility-options button:hover, .readers button[aria-pressed="true"] { border-color: var(--brand); }
.visibility-options svg { color: var(--bookmark); }
.visibility-options small { display: block; margin-top: .2rem; }
small { color: var(--sub); }
.toolbar-feedback { flex-basis: 100%; }
.shared-dialog {
  box-sizing: border-box;
  width: min(30rem, calc(100vw - 2rem));
  max-height: 85dvh;
  padding: 1rem;
  border: 1px solid var(--line);
  border-radius: var(--radius);
  background: var(--panel);
  color: inherit;
}
.shared-dialog::backdrop { background: rgb(2 7 18 / 72%); }
.shared-dialog header { display: flex; align-items: center; justify-content: space-between; gap: .5rem; }
.shared-dialog h2 { margin: 0; }
.shared-dialog li { margin-block: .4rem; overflow-wrap: anywhere; }
@media (max-width: 700px) {
  .visibility-options { inset-inline: 0 auto; }
  .shared-dialog {
    width: 100%;
    max-width: none;
    margin: auto 0 0;
    border-radius: 18px 18px 0 0;
    padding-bottom: max(1rem, env(safe-area-inset-bottom));
  }
}
</style>
