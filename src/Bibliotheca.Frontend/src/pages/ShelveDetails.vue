<template>
  <BookItemList
    :back-to="{ name: unshelved ? 'all-books' : 'user-library' }"
    :header="unshelved ? 'Unshelved books' : route.params.name"
    route-name="book"
    :items="books"
    :loading="loading"
    :loading-error="error"
    loading-text="Loading books..."
    no-data-found-text="No books found."
    :search-placeholder="unshelved ? 'Search unshelved books...' : 'Search shelf...'">
    <template #back="{ to }">
      <RouterLink :to="to" class="icon-action" aria-label="Go back" title="Go back">
        <font-awesome-icon :icon="faArrowLeft" aria-hidden="true" />
      </RouterLink>
    </template>
    <template #actions>
      <button v-if="selecting || books.length" type="button" class="icon-action"
              :class="{ 'is-active': selecting }" :aria-label="selectionLabel" :title="selectionLabel"
              :disabled="busy" @click="toggleSelection">
        <font-awesome-icon :icon="selecting ? faXmark : faListCheck" aria-hidden="true" />
      </button>
    </template>
    <template #prelist="{ filtered }">
      <div v-if="selecting && filtered.length" class="selection-toolbar">
        <button type="button" class="shelf-action" :disabled="busy"
                @click="toggleResults(filtered)">
          <font-awesome-icon :icon="allSelected(filtered) ? faSquare : faSquareCheck" aria-hidden="true" />
          {{ allSelected(filtered) ? 'Clear selection for' : 'Select all' }} {{ filtered.length }} {{ filtered.length === 1 ? 'result' : 'results' }}
        </button>
      </div>
    </template>
    <template #row-control="{ item }">
      <input v-if="selecting" class="book-checkbox" type="checkbox" :aria-label="`Select ${item.title}`"
             :checked="selected.has(item.id)" :disabled="busy" @change="toggleBook(item.id)" />
    </template>
    <template #footer>
      <div v-if="lastMove || readFeedback || (selecting && selected.size)" class="bulk-dock">
        <section class="bulk-actions" aria-label="Book selection actions">
          <div v-if="lastMove || readFeedback || actionError" class="bulk-feedback">
            <div v-if="readFeedback" class="feedback-row">
              <span role="status">{{ readFeedback }}</span>
              <button type="button" class="icon-action" title="Dismiss reading update" aria-label="Dismiss reading update"
                      @click="readFeedback = ''; actionError = ''">
                <font-awesome-icon :icon="faXmark" aria-hidden="true" />
              </button>
            </div>
            <div v-if="lastMove" class="feedback-row">
              <span role="status">{{ lastMove.ids.length }} {{ lastMove.ids.length === 1 ? 'book' : 'books' }} {{ unshelved ? 'assigned' : 'moved' }} to {{ lastMove.destination }}.</span>
              <button type="button" class="shelf-action" :disabled="busy" @click="undoMove">
                <font-awesome-icon :icon="faRotateLeft" aria-hidden="true" /> Undo
              </button>
            </div>
            <p v-if="actionError" role="alert" class="move-error">{{ actionError }}</p>
          </div>
          <div v-if="selecting && selected.size" class="bulk-controls">
            <span class="selection-count" role="status">{{ selected.size }} selected</span>
            <div class="bulk-buttons">
              <button type="button" class="shelf-action" :disabled="busy" @click="markSelectionRead">
                <font-awesome-icon :icon="faBookOpen" aria-hidden="true" /> Mark as read
              </button>
              <button v-if="destinations.length" type="button" class="shelf-action primary-action"
                      :disabled="busy" @click="openDestinations">
                <font-awesome-icon :icon="faLayerGroup" aria-hidden="true" /> {{ moveLabel }}
              </button>
            </div>
          </div>
        </section>
      </div>
    </template>
  </BookItemList>

  <dialog ref="destinationDialog" class="shelf-dialog" aria-labelledby="move-shelf-title"
          @cancel="busy && $event.preventDefault()">
    <form @submit.prevent="moveSelection">
      <header>
        <h2 id="move-shelf-title">{{ moveLabel }}</h2>
        <button type="button" class="icon-action" :disabled="busy" aria-label="Close" title="Close"
                @click="destinationDialog.close()">
          <font-awesome-icon :icon="faXmark" aria-hidden="true" />
        </button>
      </header>
      <fieldset :disabled="busy">
        <legend>Destination shelf</legend>
        <label v-for="shelf in destinations" :key="shelf.shelveId">
          <input v-model="destination" type="radio" name="destination" :value="shelf.shelve" />
          {{ shelf.shelve }}
        </label>
      </fieldset>
      <p v-if="actionError" role="alert">{{ actionError }}</p>
      <button type="submit" class="shelf-action primary-action" :disabled="busy || !destination">{{ busy ? (unshelved ? 'Assigning…' : 'Moving…') : moveLabel }}</button>
    </form>
  </dialog>
</template>

<script setup>
import { computed, onScopeDispose, ref, useTemplateRef, watch } from 'vue'
import { useRoute } from 'vue-router'
import { faArrowLeft, faBookOpen, faLayerGroup, faListCheck, faRotateLeft, faSquare, faSquareCheck, faXmark } from '@fortawesome/free-solid-svg-icons'
import BookItemList from '@/components/BookItemList.vue'
import api from '@/lib/http.js'
import { fetchShelveById, useShelves } from '@/composables/useLibraries.js'
import { catalogueAccount } from '@/auth/catalogueAccount.js'

const props = defineProps({ unshelved: Boolean })
const route = useRoute()
const { books, loading, error } = fetchShelveById(() => props.unshelved)
const { shelves, moveShelfBooks, undoShelfAssignment } = useShelves()
const selecting = ref(false)
const selectionLabel = computed(() => selecting.value ? 'Cancel selection' : 'Select books')
const selected = ref(new Set())
const busy = ref(false)
const lastMove = ref(null)
const actionError = ref('')
const readFeedback = ref('')
const destination = ref('')
const destinationDialog = useTemplateRef('destinationDialog')
const destinations = computed(() => shelves.value.filter(shelf => shelf.shelve !== route.params.name))
const moveLabel = computed(() => `${props.unshelved ? 'Assign' : 'Move'} ${selected.value.size} ${selected.value.size === 1 ? 'book' : 'books'}`)
let request

function reset() {
  request?.abort()
  request = undefined
  selecting.value = false
  selected.value.clear()
  lastMove.value = null
  readFeedback.value = ''
  actionError.value = ''
  busy.value = false
  if (destinationDialog.value?.open) destinationDialog.value.close()
}

watch([() => route.params.name, () => props.unshelved, catalogueAccount], reset, { flush: 'sync' })
onScopeDispose(() => request?.abort())

function toggleSelection() {
  selecting.value = !selecting.value
  selected.value.clear()
  actionError.value = ''
}

function toggleBook(id) {
  if (!selected.value.delete(id)) selected.value.add(id)
}

function allSelected(items) {
  return items.every(item => selected.value.has(item.id))
}

function toggleResults(items) {
  const remove = allSelected(items)
  for (const { id } of items) {
    if (remove) selected.value.delete(id)
    else selected.value.add(id)
  }
}

async function markSelectionRead() {
  const operation = new AbortController()
  request = operation
  busy.value = true
  actionError.value = ''
  readFeedback.value = ''
  try {
    const { data } = await api.put('/api/books/reading-status/read',
      { bookIds: [...selected.value] }, { signal: operation.signal })
    if (operation.signal.aborted) return
    const missing = new Set(data.missingBookIds)
    const updateBooks = items => items.filter(book => !missing.has(book.id))
      .map(book => selected.value.has(book.id) ? { ...book, status: 'Read' } : book)
    books.value = updateBooks(books.value)
    if (lastMove.value) lastMove.value.original = updateBooks(lastMove.value.original)
    selected.value.clear()
    readFeedback.value = `${data.succeeded} marked as read.`
    if (missing.size) actionError.value = `No longer in the catalogue: ${missing.size} ${missing.size === 1 ? 'book' : 'books'}.`
  } catch {
    if (!operation.signal.aborted) actionError.value = 'Could not mark the books as read. Try again.'
  } finally {
    if (request === operation) {
      request = undefined
      busy.value = false
    }
  }
}

function openDestinations() {
  actionError.value = ''
  destination.value = ''
  destinationDialog.value.showModal()
}

async function applyMove(move, undo = false) {
  if (busy.value) return false
  const operation = new AbortController()
  request = operation
  busy.value = true
  actionError.value = ''
  try {
    const options = { signal: operation.signal }
    if (undo && move.source === null) {
      await undoShelfAssignment(move.destination, move.ids, move.assignedAt, options, move.existingBookIds)
    } else {
      const result = await moveShelfBooks(undo ? move.destination : move.source,
        undo ? move.source : move.destination, move.ids, options)
      if (move.source === null) {
        move.assignedAt = result.assignedAt
        move.existingBookIds = result.existingBookIds
      }
    }
    return !operation.signal.aborted
  } catch (failure) {
    if (!operation.signal.aborted) {
      actionError.value = failure.response?.status === 409
        ? 'The selection changed. Reload the shelf before trying again.'
        : 'Could not move the books. Try again.'
    }
    return false
  } finally {
    if (request === operation) {
      request = undefined
      busy.value = false
    }
  }
}

async function moveSelection() {
  if (!destination.value || !selected.value.size) return
  const move = { source: props.unshelved ? null : route.params.name, destination: destination.value, ids: [...selected.value], original: books.value }
  if (!await applyMove(move)) return
  const moved = new Set(move.ids)
  books.value = books.value.filter(book => !moved.has(book.id))
  selected.value.clear()
  lastMove.value = move
  destinationDialog.value.close()
}

async function undoMove() {
  const move = lastMove.value
  if (!await applyMove(move, true)) return
  books.value = move.original
  lastMove.value = null
}
</script>

<style scoped>
.selection-toolbar, .feedback-row, .bulk-controls, .bulk-buttons {
  display: flex;
  align-items: center;
  justify-content: space-between;
  flex-wrap: wrap;
  gap: .5rem;
}
.selection-toolbar { justify-content: flex-end; margin-bottom: .75rem; }
.book-checkbox {
  flex: none;
  width: 22px;
  height: 22px;
  color-scheme: dark;
  accent-color: var(--brand);
  cursor: pointer;
}
.icon-action, .shelf-action {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  box-sizing: border-box;
  min-height: 44px;
  gap: .5rem;
  padding: .4rem .8rem;
  border: 1px solid var(--line);
  border-radius: var(--radius);
  background: var(--panel);
  color: var(--fg);
  text-decoration: none;
  font: inherit;
}
.icon-action { min-width: 44px; padding: 0; }
.icon-action:hover, .shelf-action:hover { border-color: var(--brand); }
.icon-action.is-active {
  border-color: var(--brand);
  color: var(--brand-glow);
  background: color-mix(in srgb, var(--brand) 13%, var(--panel));
}
.primary-action {
  background: var(--brand);
  border-color: var(--brand);
  color: #fff;
  font-weight: 650;
}
.icon-action:disabled, .shelf-action:disabled { opacity: .6; }
.bulk-dock { display: flex; justify-content: center; padding-bottom: 7rem; }
.bulk-actions {
  position: fixed;
  bottom: max(.75rem, env(safe-area-inset-bottom));
  z-index: 8;
  box-sizing: border-box;
  width: min(calc(100vw - 2rem), 42rem);
  padding: .65rem .8rem;
  display: grid;
  gap: .5rem;
  background: var(--panel);
  border: 1px solid var(--line);
  border-radius: var(--radius);
  box-shadow: 0 8px 26px rgb(0 0 0 / 35%);
}
.bulk-feedback { display: grid; gap: .5rem; }
.selection-count { color: var(--sub); }
.move-error { margin: 0; color: var(--error); }
@media (max-width: 550px) {
  .bulk-buttons { width: 100%; }
  .bulk-buttons > button { flex: 1 1 auto; }
}
.shelf-dialog {
  box-sizing: border-box;
  width: min(30rem, calc(100vw - 2rem));
  max-height: 85dvh;
  background: var(--panel);
  color: var(--fg);
  border: 1px solid var(--line);
  border-radius: var(--radius);
  padding: 1rem;
}
.shelf-dialog::backdrop { background: rgb(2 7 18 / 72%); }
.shelf-dialog header { display: flex; justify-content: space-between; align-items: center; gap: .5rem; }
.shelf-dialog h2 { margin: 0; font-size: 1.15rem; }
.shelf-dialog fieldset { border: 0; margin: 1rem 0; padding: 0; }
.shelf-dialog legend { color: var(--sub); margin-bottom: .5rem; }
.shelf-dialog label {
  display: flex;
  align-items: center;
  gap: .65rem;
  padding: .65rem;
  min-height: 44px;
  box-sizing: border-box;
  border: 1px solid var(--line);
  border-radius: var(--radius);
  margin-bottom: .4rem;
}
.shelf-dialog input { accent-color: var(--brand); }
@media (max-width: 650px) {
  .shelf-dialog {
    width: 100%;
    max-width: none;
    margin: auto 0 0;
    border-radius: 18px 18px 0 0;
    padding-bottom: max(1rem, env(safe-area-inset-bottom));
  }
}
</style>
