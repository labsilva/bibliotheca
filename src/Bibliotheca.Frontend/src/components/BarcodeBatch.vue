<template>
  <section class="batch">
    <label for="batch-shelf">Destination shelf</label>
    <select id="batch-shelf" v-model="shelfId" :disabled="loadingShelves || batchId !== null">
      <option :value="null">Leave unshelved</option>
      <option v-for="shelf in shelves" :key="shelf.shelveId" :value="shelf.shelveId">{{ shelf.shelve }}</option>
    </select>
    <ImportReadingStatus v-model="initialReadingStatus" :disabled="batchId !== null" />
    <p v-if="shelfError" role="status">Could not load shelves. <button type="button" @click="loadShelves">Retry</button></p>
    <BarcodeCamera v-if="cameraActive" @ready="startBatch" @decoded="queueBarcode" />
    <p v-if="feedback" role="status">{{ feedback }}</p>
    <div role="status">
      <p>{{ Math.max(progress?.total ?? 0, queued) }} queued for import</p>
      <p v-if="progress">{{ progress.succeeded }} imported, {{ progress.failed }} failed, {{ progress.pending }} pending</p>
    </div>
    <button v-if="failed.size" type="button" @click="failed.clear()">Allow failed submissions to scan again</button>
    <button v-if="cameraActive" type="button" @click="stopCamera">Pause camera</button>
    <button v-else type="button" :disabled="loadingShelves" @click="startCamera">
      {{ batchId ? 'Resume camera' : 'Start camera' }}
    </button>
    <button v-if="batchId" type="button" @click="emit('finished')">Finish batch</button>
  </section>
</template>

<script setup>
import { onBeforeUnmount, onMounted, ref } from 'vue'
import BarcodeCamera from './BarcodeCamera.vue'
import ImportReadingStatus from './ImportReadingStatus.vue'
import api from '@/lib/http.js'

defineProps({ progress: Object })
const emit = defineEmits(['batch-started', 'queued', 'finished'])
const shelfId = ref(null)
const initialReadingStatus = ref(null)
const shelves = ref([])
const loadingShelves = ref(false)
const shelfError = ref(false)
const cameraActive = ref(false)
const feedback = ref('')
const queued = ref(0)
const batchId = ref(null)
const scans = new Set()
const failed = ref(new Set())
const lifecycle = new AbortController()
let audio

async function loadShelves() {
  loadingShelves.value = true
  shelfError.value = false
  try {
    const { data } = await api.get('/api/library/shelves', { signal: lifecycle.signal })
    shelves.value = data.shelves || []
  } catch {
    shelfError.value = !lifecycle.signal.aborted
  } finally {
    loadingShelves.value = false
  }
}

function startCamera() {
  cameraActive.value = true
  try {
    if (!audio && window.AudioContext) {
      audio = new window.AudioContext()
      audio.resume().catch(() => {})
    }
  } catch {
    // Camera scanning also works on devices without audio feedback.
  }
}

function stopCamera() {
  cameraActive.value = false
}

function startBatch() {
  if (batchId.value) return
  batchId.value = crypto.randomUUID()
  emit('batch-started', batchId.value)
}

async function queueBarcode(isbn) {
  if (scans.has(isbn) || failed.value.has(isbn)) return

  scans.add(isbn)
  try {
    const { data } = await api.put('/api/fetch/isbn', {
      isbns: [isbn], shelfId: shelfId.value, batchId: batchId.value,
      ...(initialReadingStatus.value && { initialReadingStatus: initialReadingStatus.value }),
    })
    if (lifecycle.signal.aborted) return
    queued.value++
    emit('queued', data)
    feedback.value = 'Queued ' + isbn
    acknowledgeScan()
  } catch (exception) {
    if (lifecycle.signal.aborted) return
    scans.delete(isbn)
    failed.value.add(isbn)
    feedback.value = exception.response?.status === 429
      ? 'The import queue is full. Try the scan again when it has room.'
      : 'Could not queue ' + isbn + '. Check your connection and destination shelf.'
  }
}

function acknowledgeScan() {
  try {
    if (navigator.vibrate?.(80) || audio?.state !== 'running') return
    const tone = audio.createOscillator()
    const volume = audio.createGain()
    volume.gain.value = 0.1
    tone.frequency.value = 700
    tone.connect(volume).connect(audio.destination)
    tone.start()
    tone.stop(audio.currentTime + 0.12)
  } catch {
    // The on-screen confirmation remains available.
  }
}

onMounted(loadShelves)
onBeforeUnmount(() => {
  lifecycle.abort()
  stopCamera()
  audio?.close().catch(() => {})
})
</script>

<style scoped>
.batch {
  display: grid;
  gap: 8px;
  padding: 16px 24px;
}
select, button {
  min-height: 44px;
  font: inherit;
}
p { margin: 0; }
</style>
