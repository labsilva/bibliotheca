<script setup>
import { computed, shallowRef, watch, onBeforeUnmount } from 'vue'
import { useRouter } from 'vue-router'
import { faArrowLeft, faRotateRight, faTrash } from '@fortawesome/free-solid-svg-icons'
import ConfirmModal from '@/components/ConfirmModal.vue'
import api from '@/lib/http.js'
import BookCarousel from '@/components/BookCarousel.vue'
import { getAuthorById } from '@/composables/useAuthors.js'

const { author, carousel, error, refetch } = getAuthorById()
const refreshing = shallowRef(false)
const refreshError = shallowRef('')
const refreshStatus = shallowRef('')
const deleting = shallowRef(false)
const deleteOpen = shallowRef(false)
const deleteError = shallowRef('')
const router = useRouter()
let refreshRequest
let deleteRequest
onBeforeUnmount(() => {
  refreshRequest?.abort()
  deleteRequest?.abort()
})
const photoFailed = shallowRef(false)
const source = computed(() => {
  const url = author.value?.biographySourceUrl
  if (url?.startsWith('https://en.wikipedia.org/?curid=')) return 'Wikipedia'
  if (url?.startsWith('https://openlibrary.org/authors/')) return 'Open Library'
  if (url?.startsWith('https://www.wook.pt/autor/')) return 'Wook'
  return null
})

watch(author, () => { photoFailed.value = false })
watch(() => author.value?.id, () => {
  refreshRequest?.abort()
  deleteRequest?.abort()
  refreshError.value = ''
  refreshStatus.value = ''
  deleteOpen.value = false
  deleteError.value = ''
})

async function refreshAuthor() {
  if (!author.value?.canManage || refreshing.value || deleting.value) return
  const id = author.value.id
  const request = new AbortController()
  refreshRequest = request
  refreshing.value = true
  refreshError.value = ''
  refreshStatus.value = ''
  try {
    const { data } = await api.post(`/api/author-refresh/authors/${id}`, {}, { signal: request.signal })
    let batch
    do {
      batch = (await api.get(`/api/author-refresh/${data.id}`, { signal: request.signal })).data
      if (!batch.completedAtUtc) await new Promise((resolve, reject) => {
        const onAbort = () => { clearTimeout(timer); reject(new Error('Cancelled')) }
        const timer = setTimeout(() => { request.signal.removeEventListener('abort', onAbort); resolve() }, 2000)
        request.signal.addEventListener('abort', onAbort, { once: true })
      })
    } while (!batch.completedAtUtc && author.value?.id === id)
    if (request.signal.aborted || author.value?.id !== id) return
    if (batch.items[0]?.status === 'failed') throw new Error('Refresh failed')
    await refetch()
    if (error.value) throw error.value
    if (!request.signal.aborted && author.value?.id === id) refreshStatus.value = 'Author metadata refreshed.'
  } catch (cause) {
    if (!request.signal.aborted && author.value?.id === id) refreshError.value = cause.response?.status === 409
      ? 'A metadata refresh is already running. Please try again later.' : 'Could not refresh author metadata.'
  } finally {
    if (refreshRequest === request) { refreshing.value = false; refreshRequest = null }
  }
}

function confirmDeletion() {
  deleteError.value = ''
  deleteOpen.value = true
}

async function deleteAuthor() {
  if (!author.value?.canManage || refreshing.value || deleting.value) return
  const request = new AbortController()
  deleteRequest = request
  deleting.value = true
  deleteError.value = ''
  try {
    await api.delete(`/api/authors/${author.value.id}`, { signal: request.signal })
    if (!request.signal.aborted) {
      deleteOpen.value = false
      await router.push('/authors')
    }
  } catch {
    if (!request.signal.aborted) deleteError.value = 'Could not delete the author. Please try again.'
  } finally {
    if (deleteRequest === request) {
      deleteRequest = null
      deleting.value = false
    }
  }
}
</script>

<template>
  <article class="author-detail">
    <header v-if="author" class="author-heading">
      <img v-if="author.photoUrl && !photoFailed" :src="author.photoUrl" alt=""
        class="author-banner" referrerpolicy="no-referrer" aria-hidden="true" />
      <div class="author-heading-content">
        <img
          v-if="author.photoUrl && !photoFailed"
          :key="author.id"
          :src="author.photoUrl"
          :alt="`Portrait of ${author.name}`"
          class="author-portrait"
          referrerpolicy="no-referrer"
          @error="photoFailed = true"
        />
        <span v-else class="author-portrait portrait-placeholder" role="img" aria-label="No author photo available">
          <font-awesome-icon icon="fa-solid fa-feather-pointed" aria-hidden="true" />
        </span>
        <div class="author-name">
          <h1>{{ author.name }}</h1>
          <p v-if="refreshing" role="status">Refreshing author metadata…</p>
          <p v-if="refreshStatus" role="status">{{ refreshStatus }}</p>
          <p v-if="refreshError" role="alert">{{ refreshError }}</p>
        </div>
        <div class="author-actions">
          <template v-if="author.canManage">
            <button type="button" class="refresh-author" aria-label="Refresh metadata" title="Refresh metadata"
              :disabled="refreshing || deleting" @click="refreshAuthor">
              <font-awesome-icon :icon="faRotateRight" aria-hidden="true" />
            </button>
            <button type="button" class="delete-author" aria-label="Delete author" title="Delete author"
              :disabled="refreshing || deleting" @click="confirmDeletion">
              <font-awesome-icon :icon="faTrash" aria-hidden="true" />
            </button>
            <ConfirmModal v-model="deleteOpen" title="Delete this author?" confirm-text="Delete" :loading="deleting"
              @confirm="deleteAuthor">
              <p>This removes the author from the shared catalogue. Their books and personal libraries are kept.</p>
              <p v-if="deleteError" role="alert">{{ deleteError }}</p>
            </ConfirmModal>
          </template>
          <RouterLink to="/authors" aria-label="Back to authors" title="Back to authors">
            <font-awesome-icon :icon="faArrowLeft" aria-hidden="true" />
          </RouterLink>
        </div>
      </div>
    </header>
    <section v-if="author" class="biography" aria-labelledby="biography-title">
      <h2 id="biography-title">Biography</h2>
      <template v-if="author.biography">
        <p class="summary">{{ author.biography }}</p>
        <p v-if="source" class="attribution">
          <template v-if="source === 'Wikipedia'">
            Excerpt from <a :href="author.biographySourceUrl">Wikipedia contributors</a>
            · <a href="https://creativecommons.org/licenses/by-sa/4.0/">CC BY-SA 4.0</a>
          </template>
          <template v-else>From <a :href="author.biographySourceUrl">{{ source }}</a></template>
        </p>
      </template>
      <p v-else class="empty-biography">No biography available.</p>
    </section>
    <BookCarousel title="Author books" v-bind="carousel"
      error-message="Could not load the author and their books." empty-message="No books for author" />
  </article>
</template>

<style scoped>
.author-detail {
  width: 100%;
  max-width: 1200px;
  margin: 0 auto;
}
.author-heading {
  position: relative;
  overflow: hidden;
  margin-bottom: 16px;
  border: 1px solid var(--line);
  border-radius: 16px;
  background: linear-gradient(120deg, var(--muted), var(--panel) 65%);
}
.author-banner {
  position: absolute;
  inset: 0;
  width: 100%;
  height: 100%;
  object-fit: cover;
  filter: blur(24px) saturate(120%);
  transform: scale(1.1);
  opacity: .46;
}
.author-heading-content {
  position: relative;
  display: grid;
  grid-template-columns: clamp(120px, 18vw, 180px) minmax(0, 1fr) auto;
  gap: clamp(12px, 3vw, 28px);
  align-items: start;
  padding: clamp(16px, 3vw, 32px);
  background: rgb(0 0 0 / 40%);
}
.author-actions { display: flex; justify-content: flex-end; gap: 8px; }
.author-actions button, .author-actions a {
  display: grid;
  place-items: center;
  width: 44px;
  height: 44px;
  border: 0;
  border-radius: 10px;
  color: #fff;
  background: rgb(255 255 255 / 12%);
  font-size: 1.05rem;
  cursor: pointer;
}
.author-actions button:hover:not(:disabled), .author-actions a:hover { background: rgb(255 255 255 / 22%); }
.author-actions .delete-author:hover:not(:disabled) { background: #b42318; }
.author-actions button:disabled { opacity: .55; cursor: not-allowed; }
.biography {
  margin-bottom: 16px;
  padding: clamp(16px, 3vw, 24px);
  border: 1px solid var(--line);
  border-radius: 16px;
  background: var(--panel);
}
.author-heading h1 {
  margin: 0;
  font-size: clamp(1.7rem, 4vw, 2.8rem);
  line-height: 1.1;
  overflow-wrap: anywhere;
}

.author-portrait {
  width: 100%;
  aspect-ratio: 4 / 5;
  border: 1px solid var(--line);
  border-radius: 12px;
  box-sizing: border-box;
  box-shadow: 0 8px 24px #0005;
  background: var(--panel);
  object-fit: cover;
  object-position: center 30%;
}

.portrait-placeholder {
  display: grid;
  place-items: center;
  color: var(--sub);
  font-size: clamp(2.25rem, 5vw, 4rem);
}
.biography h2 { margin: 0; font-size: 1.12rem; }
.biography p { margin: .5rem 0 0; }
.summary { max-width: 70ch; line-height: 1.65; white-space: pre-line; overflow-wrap: anywhere; }
.empty-biography, .attribution { color: var(--sub); line-height: 1.5; }
.biography .attribution { margin-top: 1rem; font-size: .875rem; }
.attribution a { color: #93beff; text-decoration: underline; text-underline-offset: .2em; }
.attribution a:focus-visible { outline: 2px solid var(--brand-glow); outline-offset: 3px; }
@media (max-width: 650px) {
  .author-heading-content { grid-template-columns: minmax(84px, 34%) minmax(0, 1fr); }
  .author-actions { grid-column: 1 / -1; grid-row: 1; }
  .author-name { align-self: center; }
}
</style>
