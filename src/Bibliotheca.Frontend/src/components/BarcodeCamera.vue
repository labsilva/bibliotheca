<script setup>
import { onBeforeUnmount, onMounted, shallowRef } from 'vue'
import { BrowserMultiFormatReader } from '@zxing/browser'

const emit = defineEmits(['decoded', 'ready'])
const preview = shallowRef(null)
const status = shallowRef('Starting camera…')
const failed = shallowRef(false)
const zoomRange = shallowRef(null)
const zoom = shallowRef(1)
let stream
let readerControls
let track
let stopped = false
let pinch
let applyingZoom = false

function stop() {
  if (stopped) return
  stopped = true
  readerControls?.stop()
  stream?.getTracks().forEach(cameraTrack => cameraTrack.stop())
}

async function openCamera() {
  const media = navigator.mediaDevices
  const video = { facingMode: { ideal: 'environment' } }
  if (media.getSupportedConstraints?.().zoom) {
    try {
      return await media.getUserMedia({ audio: false, video: { ...video, zoom: true } })
    } catch (error) {
      if (stopped || error.name !== 'NotAllowedError') throw error
    }
  }
  return media.getUserMedia({ audio: false, video })
}

onMounted(async () => {
  try {
    stream = await openCamera()
    if (stopped) {
      stream.getTracks().forEach(cameraTrack => cameraTrack.stop())
      return
    }

    track = stream.getTracks().find(cameraTrack => cameraTrack.kind === 'video')
    const range = track?.getCapabilities?.().zoom
    if (range?.max > range?.min) {
      zoomRange.value = range
      zoom.value = track.getSettings?.().zoom ?? range.min
    }
    emit('ready')
    const reader = new BrowserMultiFormatReader()
    const controls = await reader.decodeFromStream(stream, preview.value, result => {
      if (stopped || !result) return
      const isbn = result.getText().trim()
      if (!/^97[89]\d{10}$/.test(isbn)) return
      const checksum = [...isbn].reduce((sum, digit, index) => sum + Number(digit) * (index % 2 ? 3 : 1), 0)
      if (checksum % 10 === 0) emit('decoded', isbn)
    })
    if (stopped) controls.stop()
    else {
      readerControls = controls
      status.value = ''
    }
  } catch {
    if (stopped) return
    stop()
    failed.value = true
    status.value = 'Could not start the camera. Check camera access and try again.'
  }
})

onBeforeUnmount(stop)

async function setZoom(value) {
  const range = zoomRange.value
  if (!range) return
  const step = range.step || 0.1
  const next = range.min + Math.round((value - range.min) / step) * step
  zoom.value = Math.min(range.max, Math.max(range.min, next))
  if (applyingZoom) return

  applyingZoom = true
  try {
    let requested
    do {
      requested = zoom.value
      await track.applyConstraints({ advanced: [{ zoom: requested }] })
    } while (!stopped && zoom.value !== requested)
  } catch {
    zoomRange.value = null
  } finally {
    applyingZoom = false
  }
}

function fingerDistance(touches) {
  const [first, second] = touches
  return Math.hypot(first.clientX - second.clientX, first.clientY - second.clientY)
}

function startPinch(event) {
  if (event.touches.length !== 2) return
  event.preventDefault()
  const distance = fingerDistance(event.touches)
  if (distance > 0) pinch = { distance, zoom: zoom.value }
}

function movePinch(event) {
  if (event.touches.length !== 2) return
  event.preventDefault()
  if (pinch) setZoom(pinch.zoom * fingerDistance(event.touches) / pinch.distance)
}

function endPinch() {
  pinch = undefined
}
</script>

<template>
  <div class="scanner">
    <div v-if="!failed" class="viewfinder" @touchstart="startPinch" @touchmove="movePinch"
         @touchend="endPinch" @touchcancel="endPinch">
      <video ref="preview" autoplay muted playsinline aria-hidden="true"></video>
      <div class="guide" aria-hidden="true"></div>
    </div>
    <p v-if="status" :role="failed ? 'alert' : 'status'">{{ status }}</p>
    <p v-else>Align the book’s ISBN barcode inside the guide.</p>
    <label v-if="zoomRange" class="zoom">
      Camera zoom
      <input type="range" :min="zoomRange.min" :max="zoomRange.max" :step="zoomRange.step || 0.1"
             :value="zoom" @input="setZoom($event.target.valueAsNumber)" />
    </label>
  </div>
</template>

<style scoped>
.scanner { display: grid; gap: 8px; }
.scanner p { margin: 0; }
.viewfinder {
  position: relative;
  display: grid;
  place-items: center;
  overflow: hidden;
  border-radius: 8px;
  background: #000;
  touch-action: none;
}
video { display: block; width: 100%; height: min(38dvh, 300px); object-fit: contain; }
.guide {
  position: absolute;
  width: 76%;
  height: 32%;
  border: 2px solid #fff;
  border-radius: 8px;
  box-shadow: 0 0 0 80vmax rgb(0 0 0 / 35%);
  pointer-events: none;
}
.zoom { display: grid; grid-template-columns: auto 1fr; align-items: center; gap: 12px; }
.zoom input { min-width: 0; min-height: 44px; }
</style>
