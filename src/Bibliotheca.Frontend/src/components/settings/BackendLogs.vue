<script setup>
import { onMounted, onScopeDispose, ref, shallowRef, useTemplateRef } from 'vue'
import api from '@/lib/http.js'
import SettingsSection from './SettingsSection.vue'

const levels = { Info: 'Information', Warn: 'Warning', Error: 'Error', Fatal: 'Critical' }
const level = ref('')
const search = ref('')
const entries = shallowRef([])
const selected = ref(new Set())
const cursor = ref(null)
const busy = ref(false)
const loaded = ref(false)
const error = ref('')
const copyStatus = ref('')
const lifecycle = new AbortController()
const live = ref(true)
const liveError = ref(false)
const pending = shallowRef([])
const listStart = useTemplateRef('listStart')
let filters = {}
let liveCursor = null
let nextKey = 0
let pollRequest
let interval

onScopeDispose(() => {
  lifecycle.abort()
  pollRequest?.abort()
  clearInterval(interval)
  document.removeEventListener('visibilitychange', onVisibilityChange)
})

onMounted(async () => {
  document.addEventListener('visibilitychange', onVisibilityChange)
  interval = setInterval(poll, 3000)
  await load()
})

function onVisibilityChange() {
  if (document.hidden) pollRequest?.abort()
  else poll()
}

function toggleLive() {
  live.value = !live.value
  liveError.value = false
  if (live.value) poll()
  else pollRequest?.abort()
}

function withKeys(page) {
  return page.map(entry => ({ ...entry, key: nextKey++ }))
}

async function poll() {
  if (!live.value || document.hidden || !liveCursor || busy.value || pollRequest) return
  const request = new AbortController()
  pollRequest = request
  try {
    const { data } = await api.get('/api/admin/logs', {
      params: { ...filters, after: liveCursor },
      signal: request.signal,
    })
    if (request.signal.aborted) return
    liveCursor = data.liveCursor
    liveError.value = false
    const fresh = withKeys(data.entries).reverse()
    if (!fresh.length) return
    const anchor = listStart.value
    const viewportTop = anchor?.closest('.content')?.getBoundingClientRect().top ?? 0
    if (pending.value.length || selected.value.size || (anchor && anchor.getBoundingClientRect().top < viewportTop)) {
      pending.value = [...fresh, ...pending.value]
    } else {
      entries.value = [...fresh, ...entries.value]
    }
  } catch {
    if (!request.signal.aborted) liveError.value = true
  } finally {
    pollRequest = undefined
  }
}

function showNewEntries() {
  entries.value = [...pending.value, ...entries.value]
  pending.value = []
  listStart.value?.scrollIntoView({ block: 'start' })
}


async function load(before = null) {
  if (busy.value) return
  busy.value = true
  if (!before) pollRequest?.abort()
  error.value = ''
  copyStatus.value = ''
  const query = before ? filters : { level: level.value || undefined, search: search.value.trim() || undefined }
  try {
    const { data } = await api.get('/api/admin/logs', {
      params: { ...query, before: before || undefined },
      signal: lifecycle.signal,
    })
    if (lifecycle.signal.aborted) return
    if (!before) {
      selected.value = new Set()
      filters = query
      liveCursor = data.liveCursor
      liveError.value = false
      pending.value = []
      nextKey = 0
    }
    const page = withKeys(data.entries)
    entries.value = before ? [...entries.value, ...page] : page
    cursor.value = data.nextCursor
    loaded.value = true
  } catch {
    if (!lifecycle.signal.aborted) error.value = 'Could not load the logs. Try again.'
  } finally {
    busy.value = false
  }
}

async function copySelected() {
  const lines = entries.value.filter(entry => selected.value.has(entry.key))
    .map(entry => `${entry.timestamp} ${entry.level} ${entry.category} ${entry.message}`)
  try {
    await navigator.clipboard.writeText(lines.join('\n'))
    copyStatus.value = 'Selected entries copied.'
  } catch {
    copyStatus.value = 'Could not copy the selected entries.'
  }
}
</script>

<template>
  <SettingsSection title="Backend logs">
    <form class="filters" @submit.prevent="load()">
      <label>
        Level
        <select v-model="level">
          <option value="">All levels</option>
          <option v-for="(label, value) in levels" :key="value" :value="value">{{ label }}</option>
        </select>
      </label>
      <label>
        Search logs
        <input v-model="search" type="search" maxlength="200" />
      </label>
      <button type="submit" :disabled="busy">Apply filters</button>
    </form>
    <div ref="listStart" class="live-controls">
      <button type="button" :aria-pressed="live" @click="toggleLive">{{ live ? 'Live' : 'Paused' }}</button>
      <span v-if="liveError" role="status">Live updates unavailable. Retrying…</span>
      <button v-if="pending.length" type="button" class="new-entries" @click="showNewEntries">
        Show {{ pending.length }} new {{ pending.length === 1 ? 'entry' : 'entries' }}
      </button>
    </div>
    <p v-if="busy" role="status">Loading logs…</p>
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-if="loaded && !entries.length && !busy && !error">No entries match these filters.</p>
    <template v-if="entries.length">
      <div class="actions">
        <button type="button" :disabled="!selected.size" @click="copySelected">Copy selected ({{ selected.size }})</button>
        <span v-if="copyStatus" role="status">{{ copyStatus }}</span>
      </div>
      <ul class="entries">
        <li v-for="entry in entries" :key="entry.key">
          <label class="entry">
            <input v-model="selected" type="checkbox" :value="entry.key" />
            <span class="entry-body">
              <time :datetime="entry.timestamp">{{ new Date(entry.timestamp).toLocaleString() }}</time>
              <strong class="level" :data-level="entry.level">{{ levels[entry.level] ?? entry.level }}</strong>
              <span class="category">{{ entry.category }}</span>
              <span class="message">{{ entry.message }}</span>
            </span>
          </label>
        </li>
      </ul>
      <button v-if="cursor" type="button" :disabled="busy" @click="load(cursor)">Load older entries</button>
    </template>
  </SettingsSection>
</template>

<style scoped>
.filters, .actions { display: flex; flex-wrap: wrap; align-items: end; gap: .75rem; }
.filters label { display: grid; gap: .25rem; min-width: 0; }
input[type="search"], select, button {
  box-sizing: border-box;
  min-height: 44px;
  max-width: 100%;
  border: 1px solid var(--line);
  padding: .5rem .75rem;
  color: var(--text);
  background: var(--panel);
  border-radius: .5rem;
  font: inherit;
}
button:disabled { opacity: .6; }
.live-controls { display: flex; flex-wrap: wrap; align-items: center; gap: .75rem; margin-top: .75rem; }
.live-controls button[aria-pressed="true"], .new-entries { border-color: var(--brand); }
.new-entries { position: fixed; z-index: 10; inset-inline-end: 1rem; inset-block-end: max(1rem, env(safe-area-inset-bottom)); }
.actions { align-items: center; margin-top: 1rem; }
.entries { list-style: none; padding: 0; margin: 1rem 0; }
.entry { display: flex; align-items: start; gap: .65rem; padding: .75rem 0; border-top: 1px solid var(--line); }
.entry input { margin: .25rem; inline-size: 1.15rem; block-size: 1.15rem; flex: none; }
.entry-body { display: block; min-width: 0; overflow-wrap: anywhere; }
.entry time, .category { color: var(--sub); font-size: .85rem; }
.level { margin-inline-start: .5rem; }
.level[data-level="Warn"] { color: #ffd180; }
.level[data-level="Error"], .level[data-level="Fatal"] { color: #ff9a9a; }
.category, .message { display: block; }
.message { white-space: pre-wrap; font-family: var(--font-mono, monospace); }
@media (max-width: 640px) {
  .filters { display: grid; grid-template-columns: minmax(0, 1fr); }
  .filters input, .filters select { width: 100%; }
}
</style>
