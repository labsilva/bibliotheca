<template>
  <div class="history">
    <div v-if="consolidated" class="history-toolbar">
      <nav class="history-tabs" aria-label="Import history views">
        <button type="button" class="import-control" :aria-pressed="!showFailures" @click="showFailures = false">
          <font-awesome-icon :icon="faLayerGroup" aria-hidden="true" /> All batches
        </button>
        <button type="button" class="import-control" :aria-pressed="showFailures" @click="openFailures()">
          <font-awesome-icon :icon="faCircleExclamation" aria-hidden="true" /> Failed ISBNs
        </button>
      </nav>
      <button type="button" class="import-control import-control--icon" title="Check import status"
              aria-label="Check import status" :disabled="loading" @click="refresh">
        <font-awesome-icon :icon="faRotateRight" aria-hidden="true" />
      </button>
    </div>
    <NeonButton v-else :disabled="loading" @click="refresh">Check import status</NeonButton>
    <p v-if="error" role="alert">{{ error }}</p>
    <ImportFailureInbox v-if="showFailures" :batch-id="batchId" :revision="imports" @clear-batch="batchId = null" />
    <div v-else aria-live="polite">
      <p v-if="loading && !imports.length">Loading imports…</p>
      <p v-else-if="!imports.length && !error">No imports yet.</p>
      <ul v-else>
        <li v-for="entry in imports" :key="entry.id">
          <time :datetime="entry.createdAtUtc">{{ new Date(entry.createdAtUtc).toLocaleString() }}</time>
          <strong>{{ statusLabels[entry.status] }}</strong>
          <span>{{ entry.succeeded }} of {{ entry.total }} imported, {{ entry.failed }} failed, {{ entry.pending }} pending</span>
          <button v-if="consolidated && entry.isbnFailureCount" type="button" class="import-control failure-link"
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
import { faCircleExclamation, faLayerGroup, faRotateRight } from '@fortawesome/free-solid-svg-icons'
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

<style scoped src="./import-controls.css"></style>

<style scoped>
.history { margin-top: 1rem; }
.history-toolbar, .history-tabs { display: flex; align-items: center; flex-wrap: wrap; gap: .5rem; }
.history-toolbar { justify-content: space-between; margin-block-end: 1rem; }
.failure-link { margin-top: .35rem; }
ul { padding-inline-start: 1.25rem; }
li > * { display: block; }
li + li { margin-top: .75rem; }
</style>
