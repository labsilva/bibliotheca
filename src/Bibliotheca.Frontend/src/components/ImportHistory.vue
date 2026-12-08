<template>
  <div class="history">
    <NeonButton :disabled="loading" @click="refresh">Check import status</NeonButton>
    <p v-if="error" role="alert">{{ error }}</p>
    <nav v-if="consolidated" class="history-tabs" aria-label="Import history views">
      <button type="button" :aria-pressed="!showFailures" @click="showFailures = false">All batches</button>
      <button type="button" :aria-pressed="showFailures" @click="openFailures()">Failed ISBNs</button>
    </nav>
    <ImportFailureInbox v-if="showFailures" :batch-id="batchId" :revision="imports" @clear-batch="batchId = null" />
    <div v-else aria-live="polite">
      <p v-if="loading && !imports.length">Loading imports…</p>
      <p v-else-if="!imports.length && !error">No imports yet.</p>
      <ul v-else>
        <li v-for="entry in imports" :key="entry.id">
          <time :datetime="entry.createdAtUtc">{{ new Date(entry.createdAtUtc).toLocaleString() }}</time>
          <strong>{{ statusLabels[entry.status] }}</strong>
          <span>{{ entry.succeeded }} of {{ entry.total }} imported, {{ entry.failed }} failed, {{ entry.pending }} pending</span>
          <button v-if="consolidated && entry.isbnFailureCount" type="button" class="failure-link"
                  @click="openFailures(entry.id)">
            {{ entry.isbnFailureCount }} ISBN {{ entry.isbnFailureCount === 1 ? 'failure' : 'failures' }}
          </button>
          <ImportFailures v-else-if="entry.isbnFailureCount" :entry="entry" :allow-title-search="allowTitleSearch"
            @search-by-title="$emit('search-by-title', $event)" />
        </li>
      </ul>
    </div>
  </div>
</template>

<script setup>
import { onBeforeUnmount, onMounted, ref } from 'vue'
import ImportFailures from './ImportFailures.vue'
import ImportFailureInbox from './ImportFailureInbox.vue'
import NeonButton from '@/components/settings/NeonButton.vue'
import { importEntries as imports, refreshImportHistory } from '@/composables/useImportHistory'

defineProps({ allowTitleSearch: Boolean, consolidated: Boolean })
defineEmits(['search-by-title'])
const showFailures = ref(false)
const batchId = ref(null)
function openFailures(batch = null) {
  batchId.value = batch
  showFailures.value = true
}

const loading = ref(false)
const error = ref('')
const lifecycle = new AbortController()
const statusLabels = {
  queued: 'Queued',
  processing: 'Processing',
  completed: 'Completed',
  completedWithErrors: 'Completed with errors',
}

async function refresh() {
  if (loading.value) return
  loading.value = true
  error.value = ''
  try {
    await refreshImportHistory()
  } catch {
    if (!lifecycle.signal.aborted) error.value = 'Could not load import status. Try again.'
  } finally {
    loading.value = false
  }
}

onMounted(refresh)
onBeforeUnmount(() => lifecycle.abort())
</script>

<style scoped>
.history { margin-top: 1rem; }
.history-tabs { display: flex; flex-wrap: wrap; gap: .5rem; margin-block: .75rem; }
.history-tabs button[aria-pressed="true"], .failure-link { color: var(--brand-glow); border-color: var(--brand); }
.failure-link { margin-top: .35rem; }
ul { padding-inline-start: 1.25rem; }
li > * { display: block; }
li + li { margin-top: .75rem; }
</style>
