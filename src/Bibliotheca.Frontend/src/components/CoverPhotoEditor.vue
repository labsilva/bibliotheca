<script setup>
import { computed, nextTick, onBeforeUnmount, onMounted, ref, shallowRef } from 'vue'
import { photoCanvas, straightenCover, validCoverCorners } from '@/lib/coverPhoto'

const emit = defineEmits(['close', 'save'])
const dialog = ref(null)
const video = ref(null)
const fileInput = ref(null)
const photo = shallowRef(null)
const preview = shallowRef(null)
const ready = ref(false)
const opening = ref(false)
const saving = ref(false)
const error = ref('')
const corners = ref([])
const cornerNames = ['Top left', 'Top right', 'Bottom right', 'Bottom left']
let stream
let cameraRequest = 0
let closed = false

const photoUrl = computed(() => photo.value?.toDataURL())
const previewUrl = computed(() => preview.value?.toDataURL())
const selection = computed(() => `polygon(${corners.value.map(point => `${point.x * 100}% ${point.y * 100}%`).join(',')})`)

onMounted(() => dialog.value.showModal())
onBeforeUnmount(() => {
  closed = true
  stopCamera()
  dialog.value?.close()
})

function stopCamera() {
  cameraRequest++
  stream?.getTracks().forEach(track => track.stop())
  stream = null
  ready.value = false
  opening.value = false
}

async function startCamera() {
  if (!navigator.mediaDevices?.getUserMedia) {
    fileInput.value.click()
    return
  }
  stopCamera()
  const request = cameraRequest
  opening.value = true
  error.value = ''
  try {
    const camera = await navigator.mediaDevices.getUserMedia({ audio: false, video: { facingMode: { ideal: 'environment' } } })
    if (request !== cameraRequest) {
      camera.getTracks().forEach(track => track.stop())
      return
    }
    stream = camera
    await nextTick()
    video.value.srcObject = stream
  } catch {
    if (request === cameraRequest) {
      stopCamera()
      error.value = 'Could not open the camera. You can use the device camera or choose a photo below.'
    }
  } finally {
    if (request === cameraRequest) opening.value = false
  }
}

function resetCorners() {
  corners.value = [{ x: 0, y: 0 }, { x: 1, y: 0 }, { x: 1, y: 1 }, { x: 0, y: 1 }]
  preview.value = null
}

function loadPhoto(source, width, height) {
  const canvas = photoCanvas(width, height)
  canvas.getContext('2d').drawImage(source, 0, 0, canvas.width, canvas.height)
  stopCamera()
  photo.value = canvas
  resetCorners()
}

function capture() {
  const image = video.value
  if (image?.videoWidth && image.videoHeight) loadPhoto(image, image.videoWidth, image.videoHeight)
}

async function selectPhoto(event) {
  const file = event.target.files?.[0]
  event.target.value = ''
  if (!file) return
  const url = URL.createObjectURL(file)
  try {
    const image = new Image()
    image.src = url
    await image.decode()
    if (!closed) {
      error.value = ''
      loadPhoto(image, image.naturalWidth, image.naturalHeight)
    }
  } catch {
    if (!closed) error.value = 'Could not read the photo. Choose a JPEG, PNG or WebP image.'
  } finally {
    URL.revokeObjectURL(url)
  }
}

function rotate() {
  const source = photo.value
  const canvas = photoCanvas(source.height, source.width)
  const context = canvas.getContext('2d')
  context.translate(canvas.width, 0)
  context.rotate(Math.PI / 2)
  context.drawImage(source, 0, 0)
  photo.value = canvas
  resetCorners()
}

function moveCorner(index, x, y) {
  const next = corners.value.map((point, current) => current === index
    ? { x: Math.max(0, Math.min(1, x)), y: Math.max(0, Math.min(1, y)) }
    : point)
  if (validCoverCorners(next)) corners.value = next
}

function dragCorner(event, index) {
  if (!event.currentTarget.hasPointerCapture(event.pointerId)) return
  const box = event.currentTarget.parentElement.getBoundingClientRect()
  moveCorner(index, (event.clientX - box.left) / box.width, (event.clientY - box.top) / box.height)
}

function moveWithKey(event, index) {
  const direction = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[event.key]
  if (!direction) return
  event.preventDefault()
  const point = corners.value[index]
  const step = event.shiftKey ? 0.05 : 0.01
  moveCorner(index, point.x + step * direction[0], point.y + step * direction[1])
}

async function retake() {
  photo.value = null
  preview.value = null
  await nextTick()
  startCamera()
}

function makePreview() {
  if (!validCoverCorners(corners.value)) return
  preview.value = straightenCover(photo.value, corners.value)
}

function save() {
  saving.value = true
  error.value = ''
  preview.value.toBlob(blob => {
    if (closed) return
    if (!blob || blob.size > 5 * 1024 * 1024) {
      saving.value = false
      error.value = 'Could not create a cover image within the 5 MB limit.'
      return
    }
    emit('save', new File([blob], 'cover.jpg', { type: 'image/jpeg' }), success => {
      saving.value = false
      if (success) emit('close')
      else error.value = 'Could not save the cover. Please try again.'
    })
  }, 'image/jpeg', 0.9)
}
</script>

<template>
  <dialog ref="dialog" class="photo-dialog" aria-labelledby="cover-photo-title" @cancel.prevent="!saving && emit('close')">
    <h2 id="cover-photo-title">Photograph cover</h2>
    <p v-if="error" role="alert">{{ error }}</p>

    <template v-if="!photo">
      <video ref="video" playsinline muted autoplay @loadeddata="ready = Boolean(video?.srcObject?.active)" v-show="ready" />
      <p v-if="opening" role="status">Opening camera…</p>
      <button v-if="ready" type="button" @click="capture">Take photo</button>
      <button v-else type="button" :disabled="opening" @click="startCamera">Open camera</button>
      <input ref="fileInput" type="file" accept="image/*" capture="environment" hidden @change="selectPhoto" />
      <button type="button" @click="fileInput.click()">Use device camera or choose photo</button>
    </template>

    <template v-else-if="!preview">
      <p id="cover-corner-help">Move the four handles to the corners of the cover. You can also use the arrow keys.</p>
      <div class="photo-corners">
        <img :src="photoUrl" alt="Photo to straighten" draggable="false" />
        <span class="selection" :style="{ clipPath: selection }" aria-hidden="true"></span>
        <button v-for="(point, index) in corners" :key="index" type="button" class="corner"
                :aria-label="cornerNames[index]" aria-describedby="cover-corner-help"
                :style="{ left: `${point.x * 100}%`, top: `${point.y * 100}%` }"
                @pointerdown="$event.currentTarget.setPointerCapture($event.pointerId)"
                @pointermove="dragCorner($event, index)" @keydown="moveWithKey($event, index)" />
      </div>
      <button type="button" @click="rotate">Rotate right</button>
      <button type="button" @click="resetCorners">Reset corners</button>
      <button type="button" @click="retake">Retake photo</button>
      <button type="button" @click="makePreview">Preview cover</button>
    </template>

    <template v-else>
      <img class="preview" :src="previewUrl" alt="Corrected cover preview" />
      <button type="button" :disabled="saving" @click="preview = null">Adjust corners</button>
      <button type="button" :disabled="saving" @click="save">{{ saving ? 'Saving…' : 'Save cover' }}</button>
    </template>
    <button type="button" :disabled="saving" @click="emit('close')">Cancel</button>
  </dialog>
</template>

<style scoped>
.photo-dialog {
  width: min(94vw, 42rem);
  max-height: 92dvh;
  overflow: auto;
  border: 1px solid #52525b;
  border-radius: .75rem;
  padding: 1.25rem;
  background: #18181b;
  color: #fafafa;
}
.photo-dialog::backdrop { background: rgb(0 0 0 / .7); }
h2 { margin: 0 0 .75rem; font-size: 1.2rem; }
p { margin: .5rem 0; }
[role="alert"] { color: #fca5a5; }
video, img { display: block; max-width: 100%; max-height: 55dvh; }
video, .preview { margin: 0 auto .75rem; }
.photo-corners { position: relative; width: fit-content; margin: 1rem auto; }
.selection { position: absolute; inset: 0; pointer-events: none; background: rgb(34 197 94 / .15); }
button:not(.corner) { margin: .25rem .4rem .25rem 0; padding: .45rem .65rem; border-radius: .35rem; background: #3f3f46; }
button:disabled { opacity: .6; }
.corner {
  position: absolute;
  width: 28px;
  height: 28px;
  transform: translate(-50%, -50%);
  border: 2px solid #fff;
  border-radius: 50%;
  background: #166534;
  cursor: grab;
  touch-action: none;
}
.corner:focus-visible { outline: 3px solid #facc15; }
</style>
