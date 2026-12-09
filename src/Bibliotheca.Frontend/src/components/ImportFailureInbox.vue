<script setup>
import { computed, onScopeDispose, reactive, ref, watch } from 'vue'
import api from '@/lib/http.js'
import { refreshImportHistory } from '@/composables/useImportHistory'

const props = defineProps({ batchId: String, revision: Array })
defineEmits(['clear-batch'])

const resolved = ref(false)
const page = ref(0)
const size = 20
const data = ref({ items: [], total: 0, batchCount: 0 })
const selected = reactive(new Map())
const corrections = reactive(new Map())
const editing = ref('')
const loading = ref(false)
const retrying = ref(false)
const error = ref('')
const actionError = ref('')
const message = ref('')
const reload = ref(0)
const lifecycle = new AbortController()

const key = row => `${row.importId}:${row.position}`
function groupByBatch(entries) {
  const batches = new Map()
  for (const entry of entries) {
    if (!batches.has(entry.batchId)) batches.set(entry.batchId, [])
    batches.get(entry.batchId).push(entry)
  }
  return batches
}
const groups = computed(() => groupByBatch(data.value.items))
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
    const { data: result } = await api.get('/api/imports/isbn-failures', {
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

async function retry(entries) {
  if (retrying.value || loading.value || !entries.length) return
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
          isbn: (corrections.get(key(entry)) ?? entry.isbn).trim(),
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

const reasonLines = entry => (entry.reason || 'Import failed.').split('\n').filter(Boolean)
</script>

<template>
  <div class="failure-inbox" :aria-busy="loading">
    <div class="inbox-toolbar">
      <div>
        <strong>{{ data.total }} {{ data.total === 1 ? 'ISBN' : 'ISBNs' }} {{ resolved ? 'resolved' : 'to resolve' }}</strong>
        <div class="secondary">Across {{ data.batchCount }} {{ data.batchCount === 1 ? 'import batch' : 'import batches' }}</div>
      </div>
      <div class="inbox-actions">
        <button type="button" :disabled="retrying" :aria-pressed="!resolved" @click="setView(false)">Unresolved</button>
        <button type="button" :disabled="retrying" :aria-pressed="resolved" @click="setView(true)">Resolved</button>
        <button v-if="batchId" type="button" :disabled="retrying" @click="$emit('clear-batch')">Show all batches</button>
      </div>
    </div>

    <div v-if="retryable.length || selected.size" class="inbox-toolbar">
      <button v-if="retryable.length" type="button" :disabled="loading || retrying" @click="togglePage">
        {{ allSelected ? 'Clear selection on this page' : `Select all ${retryable.length} on this page` }}
      </button>
      <button v-if="selected.size" type="button" class="retry-selected" :disabled="loading || retrying"
              @click="retry([...selected.values()])">Retry {{ selected.size }} selected</button>
    </div>
    <p v-if="loading" role="status">Loading failed ISBNs…</p>
    <p v-if="error" role="alert">{{ error }} <button type="button" @click="reload++">Try again</button></p>
    <p v-if="actionError" role="alert">{{ actionError }}</p>
    <p v-if="message" role="status">{{ message }}</p>
    <p v-if="!loading && !error && !data.items.length">{{ resolved ? 'No resolved ISBNs yet.' : 'No ISBNs to resolve.' }}</p>

    <section v-for="[id, entries] in groups" :key="id" class="failure-group">
      <header class="group-header">
        <div>
          <strong><time :datetime="entries[0].createdAtUtc">{{ new Date(entries[0].createdAtUtc).toLocaleString() }}</time></strong>
          <div class="secondary">{{ entries[0].shelfName || 'No destination shelf' }}</div>
        </div>
        <span class="secondary">{{ entries[0].batchFailureCount }} {{ resolved ? 'resolved' : 'to resolve' }}</span>
      </header>
      <article v-for="entry in entries" :key="key(entry)" class="failure-row">
        <input v-if="!resolved" type="checkbox" :aria-label="`Select ISBN ${entry.isbn}`"
               :checked="selected.has(key(entry))" :disabled="entry.retrying || retrying || loading" @change="toggle(entry)" />
        <div class="failure-info">
          <strong>{{ entry.isbn || 'Missing ISBN' }}</strong>
          <div class="secondary">{{ reasonLines(entry)[0] }}</div>
          <small v-if="entry.retrying">Retry in progress</small>
          <small v-if="entry.repeatedInBatches > 1">Appears in {{ entry.repeatedInBatches }} batches</small>
        </div>
        <div class="inbox-actions">
          <button v-if="entry.isbn" type="button" @click="copy(entry)">Copy</button>
          <button v-if="!resolved && !entry.retrying" type="button" :disabled="retrying || loading" @click="openEditor(entry)">Edit ISBN</button>
          <button v-if="!resolved && !entry.retrying" type="button" :disabled="retrying || loading" @click="retry([entry])">Retry</button>
        </div>
        <form v-if="editing === key(entry)" class="failure-details" @submit.prevent="retry([entry])">
          <label>Corrected ISBN
            <input :value="corrections.get(key(entry))" autocomplete="off" required
                   @input="corrections.set(key(entry), $event.target.value)" />
          </label>
          <button type="submit" :disabled="retrying || loading">Retry corrected ISBN</button>
          <button type="button" @click="editing = ''">Cancel</button>
        </form>
        <details v-if="reasonLines(entry).length > 1" class="failure-details">
          <summary>Extractor details</summary>
          <ul><li v-for="(line, index) in reasonLines(entry).slice(1)" :key="index">{{ line }}</li></ul>
        </details>
      </article>
    </section>
    <div v-if="page || data.total > size" class="inbox-toolbar">
      <button type="button" :disabled="loading || retrying || !page" @click="page--">Previous failures</button>
      <span>Page {{ page + 1 }}</span>
      <button type="button" :disabled="loading || retrying || (page + 1) * size >= data.total" @click="page++">Next failures</button>
    </div>
  </div>
</template>

<style scoped>
.failure-inbox { display: grid; gap: .75rem; }
.inbox-toolbar, .inbox-actions, .group-header { display: flex; align-items: center; flex-wrap: wrap; gap: .5rem; }
.inbox-toolbar { justify-content: space-between; }
.secondary { color: var(--sub); font-size: .875rem; overflow-wrap: anywhere; }
button[aria-pressed="true"], .retry-selected { color: var(--brand-glow); border-color: var(--brand); }
.failure-group { border: 1px solid var(--line); border-radius: var(--radius); overflow: hidden; background: var(--panel); }
.group-header { justify-content: space-between; padding: .65rem .8rem; background: color-mix(in srgb, var(--brand) 7%, var(--panel)); }
.failure-row {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr) auto;
  align-items: start;
  gap: .5rem;
  padding: .65rem .8rem;
  border-top: 1px solid var(--line);
}
.failure-info { grid-column: 2; overflow-wrap: anywhere; }
.failure-info strong { font-variant-numeric: tabular-nums; }
.failure-info small { display: block; color: var(--brand-glow); margin-top: .2rem; }
.failure-row input[type="checkbox"] { width: 18px; height: 18px; accent-color: var(--brand); }
.failure-details { grid-column: 2 / -1; color: var(--sub); }
.failure-details ul { padding-inline-start: 1.25rem; overflow-wrap: anywhere; }
.failure-details label { display: block; }
.failure-details input { display: block; max-width: 100%; margin-block: .4rem; }
button { min-height: 36px; }
@media (max-width: 650px) {
  .failure-row { grid-template-columns: auto minmax(0, 1fr); }
  .failure-row .inbox-actions { grid-column: 2; }
  button { min-height: 44px; }
}
</style>
