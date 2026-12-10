<script setup>
import { computed, onScopeDispose, reactive, ref, watch } from 'vue'
import api from '@/lib/http.js'
import { faCopy, faPen, faRotateRight, faTrash } from '@fortawesome/free-solid-svg-icons'
import { refreshImportHistory } from '@/composables/useImportHistory'

const props = defineProps({ batchId: String, revision: Array })
defineEmits(['clear-batch'])

const resolved = ref(false)
const page = ref(0)
const size = 20
const data = ref({ items: [], total: 0 })
const selected = reactive(new Map())
const corrections = reactive(new Map())
const editing = ref('')
const loading = ref(false)
const retrying = ref(false)
const discarding = ref(false)
const busy = computed(() => loading.value || retrying.value || discarding.value)
const error = ref('')
const actionError = ref('')
const message = ref('')
const reload = ref(0)
const lifecycle = new AbortController()

const key = row => row.isbn
function groupByBatch(entries) {
  const batches = new Map()
  for (const entry of entries) {
    if (!batches.has(entry.batchId)) batches.set(entry.batchId, [])
    batches.get(entry.batchId).push(entry)
  }
  return batches
}
const retryable = computed(() => resolved.value ? [] : data.value.items.filter(entry => !entry.retrying))
const allSelected = computed(() => retryable.value.length > 0 && retryable.value.every(entry => selected.has(key(entry))))

watch(() => props.batchId, () => {
  setView(false)
  editing.value = ''
})

watch([() => props.batchId, () => props.revision, resolved, page, reload], async (_, __, onCleanup) => {
  const request = new AbortController()
  onCleanup(() => request.abort())
  loading.value = true
  error.value = ''
  try {
    const { data: result } = await api.get('/api/imports/isbn-failures/table', {
      params: { batchId: props.batchId, resolved: resolved.value, page: page.value, size },
      signal: request.signal,
    })
    if (request.signal.aborted) return
    if (!result.items.length && page.value > 0) {
      page.value--
      return
    }
    data.value = result
    for (const entry of result.items) {
      if (entry.retrying) selected.delete(key(entry))
      else if (selected.has(key(entry))) selected.set(key(entry), entry)
    }
  } catch {
    if (!request.signal.aborted) error.value = 'Could not load failed ISBNs.'
  } finally {
    if (!request.signal.aborted) loading.value = false
  }
}, { immediate: true })

onScopeDispose(() => lifecycle.abort())

function setView(value) {
  resolved.value = value
  page.value = 0
  selected.clear()
  editing.value = ''
  message.value = ''
  actionError.value = ''
}

function toggle(entry) {
  if (!selected.delete(key(entry))) selected.set(key(entry), entry)
}

function togglePage() {
  const remove = allSelected.value
  for (const entry of retryable.value) {
    if (remove) selected.delete(key(entry))
    else selected.set(key(entry), entry)
  }
}

function openEditor(entry) {
  corrections.set(key(entry), corrections.get(key(entry)) ?? entry.isbn)
  editing.value = key(entry)
}

async function copy(entry) {
  try {
    await navigator.clipboard.writeText(entry.isbn)
    message.value = 'ISBN copied.'
  } catch {
    actionError.value = 'Could not copy the ISBN.'
  }
}

async function discard(entry) {
  if (busy.value) return
  discarding.value = true
  message.value = ''
  actionError.value = ''
  try {
    await api.put('/api/imports/isbn-failures/discard', {
      isbn: entry.isbn, importId: entry.importId, position: entry.position,
    }, { signal: lifecycle.signal })
    if (lifecycle.signal.aborted) return
    selected.delete(key(entry))
    if (editing.value === key(entry)) editing.value = ''
    message.value = 'ISBN discarded.'
    reload.value++
  } catch {
    if (!lifecycle.signal.aborted) actionError.value = 'Could not discard the ISBN.'
  } finally {
    discarding.value = false
  }
}

async function retry(entries, correctedIsbn) {
  if (busy.value || !entries.length) return
  retrying.value = true
  message.value = ''
  actionError.value = ''
  let queued = 0
  try {
    for (const [batchId, rows] of groupByBatch(entries)) {
      for (let offset = 0; offset < rows.length; offset += 100) {
        const chunk = rows.slice(offset, offset + 100)
        const items = chunk.map(entry => ({
          importId: entry.importId, position: entry.position,
          isbn: (correctedIsbn ?? entry.isbn).trim(),
        }))
        await api.post('/api/imports/' + batchId + '/retry', { items }, { signal: lifecycle.signal })
        queued += chunk.length
        chunk.forEach(entry => selected.delete(key(entry)))
      }
    }
    editing.value = ''
  } catch (exception) {
    if (!lifecycle.signal.aborted)
      actionError.value = exception.response?.data?.detail || 'Could not queue the remaining ISBNs. Try again.'
  } finally {
    retrying.value = false
    if (!lifecycle.signal.aborted && queued) {
      message.value = `${queued} ${queued === 1 ? 'ISBN' : 'ISBNs'} queued for retry.`
      reload.value++
      void refreshImportHistory().catch(() => {})
    }
  }
}

const dateTime = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' })
const reasonLines = entry => (entry.reason || 'Import failed.').split('\n').filter(Boolean)
</script>

<template>
  <div class="failure-inbox" :aria-busy="loading">
    <div class="inbox-toolbar">
      <div>
        <strong>{{ data.total }} {{ data.total === 1 ? 'ISBN' : 'ISBNs' }} {{ resolved ? 'resolved' : 'to resolve' }}</strong>
      </div>
      <div class="inbox-actions">
        <button type="button" :disabled="busy" :aria-pressed="!resolved" @click="setView(false)">Unresolved</button>
        <button type="button" :disabled="busy" :aria-pressed="resolved" @click="setView(true)">Resolved</button>
        <button v-if="batchId" type="button" :disabled="busy" @click="$emit('clear-batch')">Show all batches</button>
      </div>
    </div>

    <div v-if="retryable.length || selected.size" class="inbox-toolbar">
      <button v-if="retryable.length" type="button" :disabled="busy" @click="togglePage">
        {{ allSelected ? 'Clear selection on this page' : `Select all ${retryable.length} on this page` }}
      </button>
      <button v-if="selected.size" type="button" class="retry-selected" :disabled="busy"
              @click="retry([...selected.values()])">Retry {{ selected.size }} selected</button>
    </div>
    <p v-if="loading" role="status">Loading failed ISBNs…</p>
    <p v-if="error" role="alert">{{ error }} <button type="button" @click="reload++">Try again</button></p>
    <p v-if="actionError" role="alert">{{ actionError }}</p>
    <p v-if="message" role="status">{{ message }}</p>
    <p v-if="!loading && !error && !data.items.length">{{ resolved ? 'No resolved ISBNs yet.' : 'No ISBNs to resolve.' }}</p>

    <div v-if="data.items.length" class="table-wrap">
      <table class="failure-table" aria-label="Failed ISBNs">
        <thead>
          <tr>
            <th v-if="!resolved" scope="col">Select</th>
            <th scope="col">ISBN</th>
            <th scope="col">Last attempt</th>
            <th scope="col">Failures</th>
            <th scope="col">Error</th>
            <th scope="col">Actions</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="entry in data.items" :key="key(entry)">
            <td v-if="!resolved" class="select-cell">
              <input type="checkbox" :aria-label="`Select ISBN ${entry.isbn}`"
                     :checked="selected.has(key(entry))" :disabled="entry.retrying || busy" @change="toggle(entry)" />
            </td>
            <th scope="row" class="isbn-cell">{{ entry.isbn || 'Missing ISBN' }}</th>
            <td class="attempt-cell" data-label="Last attempt">
              <time :datetime="entry.lastAttemptAtUtc">{{ dateTime.format(new Date(entry.lastAttemptAtUtc)) }}</time>
              <small v-if="entry.retrying">Retry in progress</small>
            </td>
            <td class="count-cell" data-label="Failures">{{ entry.failureCount }}</td>
            <td class="error-cell">
              {{ reasonLines(entry)[0] }}
              <details v-if="reasonLines(entry).length > 1">
                <summary>Extractor details</summary>
                <ul><li v-for="(line, index) in reasonLines(entry).slice(1)" :key="index">{{ line }}</li></ul>
              </details>
              <form v-if="editing === key(entry)" @submit.prevent="retry([entry], corrections.get(key(entry)))">
                <label>Corrected ISBN
                  <input :value="corrections.get(key(entry))" autocomplete="off" required
                         @input="corrections.set(key(entry), $event.target.value)" />
                </label>
                <button type="submit" :disabled="busy">Retry corrected ISBN</button>
                <button type="button" @click="editing = ''">Cancel</button>
              </form>
            </td>
            <td class="row-actions">
              <div class="inbox-actions">
                <button v-if="entry.isbn" type="button" :aria-label="`Copy ISBN ${entry.isbn}`" title="Copy ISBN" @click="copy(entry)">
                  <font-awesome-icon :icon="faCopy" aria-hidden="true" />
                </button>
                <template v-if="!resolved && !entry.retrying">
                  <button type="button" :aria-label="`Edit ISBN ${entry.isbn}`" title="Edit ISBN" :disabled="busy" @click="openEditor(entry)">
                    <font-awesome-icon :icon="faPen" aria-hidden="true" />
                  </button>
                  <button v-if="entry.isbn" type="button" :aria-label="`Retry ISBN ${entry.isbn}`" title="Retry" :disabled="busy" @click="retry([entry])">
                    <font-awesome-icon :icon="faRotateRight" aria-hidden="true" />
                  </button>
                  <button type="button" :aria-label="`Discard ISBN ${entry.isbn}`" title="Discard" :disabled="busy" @click="discard(entry)">
                    <font-awesome-icon :icon="faTrash" aria-hidden="true" />
                  </button>
                </template>
              </div>
            </td>
          </tr>
        </tbody>
      </table>
    </div>
    <div v-if="page || data.total > size" class="inbox-toolbar">
      <button type="button" :disabled="busy || !page" @click="page--">Previous failures</button>
      <span>Page {{ page + 1 }}</span>
      <button type="button" :disabled="busy || (page + 1) * size >= data.total" @click="page++">Next failures</button>
    </div>
  </div>
</template>

<style scoped>
.failure-inbox { display: grid; min-width: 0; gap: .75rem; }
.inbox-toolbar, .inbox-actions { display: flex; align-items: center; flex-wrap: wrap; gap: .5rem; }
.inbox-toolbar { justify-content: space-between; }
button[aria-pressed="true"], .retry-selected { color: var(--brand-glow); border-color: var(--brand); }
.table-wrap { border: 1px solid var(--line); border-radius: var(--radius); background: var(--panel); overflow: auto; }
.failure-table { width: 100%; border-collapse: collapse; text-align: start; font-size: .9rem; }
th, td { padding: .65rem .6rem; text-align: start; vertical-align: top; }
thead { background: var(--muted); color: var(--sub); }
tbody tr { border-top: 1px solid var(--line); }
.isbn-cell, .count-cell { font-variant-numeric: tabular-nums; }
.attempt-cell, .count-cell { color: var(--sub); }
.attempt-cell small { display: block; color: var(--brand-glow); }
.error-cell { overflow-wrap: anywhere; }
.error-cell details, .error-cell form { margin-top: .35rem; }
.error-cell summary { cursor: pointer; color: var(--brand-glow); }
.error-cell ul { padding-inline-start: 1.25rem; }
.error-cell form input { display: block; max-width: 100%; margin-block: .4rem; }
.select-cell input { width: 18px; height: 18px; accent-color: var(--brand); }
button { min-height: 36px; }
.row-actions button { min-width: 36px; color: var(--text); }
.row-actions .inbox-actions { flex-wrap: nowrap; gap: .3rem; }
@media (max-width: 760px) {
  .failure-table, tbody { display: block; }
  thead { position: absolute; width: 1px; height: 1px; clip-path: inset(50%); overflow: hidden; }
  tbody tr {
    display: grid;
    grid-template-columns: auto minmax(0, 1fr);
    gap: .45rem .6rem;
    padding: .75rem;
  }
  th, td { padding: 0; }
  .isbn-cell { grid-column: 2; align-self: center; }
  .attempt-cell, .count-cell, .error-cell, .row-actions { grid-column: 1 / -1; }
  td[data-label]::before { content: attr(data-label) " · "; }
  .row-actions button { min-width: 44px; }
  button { min-height: 44px; }
}
</style>
