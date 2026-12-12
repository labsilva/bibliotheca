<template>
  <div v-if="enabled" class="insights">
    <p v-if="loading" role="status">Loading library insights…</p>
    <p v-else-if="error" role="alert">
      Could not load library insights. <button type="button" @click="revision++">Try again</button>
    </p>
    <template v-else-if="books">
      <section v-if="prefs.showRandomBook" class="insight-panel" aria-labelledby="random-book-title">
        <h2 id="random-book-title">Next book at random</h2>
        <form class="filters" @submit.prevent="draw">
          <label>Shelf
            <select v-model="shelf">
              <option :value="null">All shelves</option>
              <option :value="0">Unshelved</option>
              <option v-for="item in shelves" :key="item.id" :value="item.id">{{ item.name }}</option>
            </select>
          </label>
          <label>Genre
            <select v-model="genre">
              <option :value="null">All genres</option>
              <option :value="0">Unclassified</option>
              <option v-for="item in genres.filter(row => row.id)" :key="item.id" :value="item.id">{{ item.name }}</option>
            </select>
          </label>
          <label>Length
            <select v-model="length">
              <option :value="null">Any length</option>
              <option v-for="max in [200, 300, 500]" :key="max" :value="max">Up to {{ max }} pages</option>
            </select>
          </label>
          <button type="submit" class="primary" :disabled="!matches.length">{{ picked ? 'Draw again' : 'Draw a book' }}</button>
        </form>
        <p class="muted" role="status">{{ matches.length }} unread {{ matches.length === 1 ? 'match' : 'matches' }}</p>
        <article v-if="picked" class="pick" aria-live="polite">
          <img :key="picked.id" :src="cover(picked.id)" alt="" @error="$event.target.hidden = true">
          <div>
            <h3>{{ picked.title }}</h3>
            <p class="muted">{{ picked.authors.map(author => author.name).join(', ') }}
              <template v-if="picked.pages"> · {{ picked.pages }} pages</template>
            </p>
            <RouterLink :to="{ name: 'book', params: { id: picked.id } }">Open book</RouterLink>
          </div>
        </article>
      </section>

      <section v-if="prefs.showGenreMap" class="insight-panel" aria-labelledby="genre-map-title">
        <header class="between">
          <h2 id="genre-map-title">Genre map</h2>
          <div class="legend muted"><span>In my library</span><span>Read</span></div>
        </header>
        <p v-if="!genres.length" class="muted">No books in your library yet.</p>
        <template v-else>
          <p class="muted">Books with several genres count in each genre.</p>
          <ul class="genre-list">
            <li v-for="item in visibleGenres" :key="item.id">
              <div class="between">
                <RouterLink :to="{ name: 'user-library', query: { genreId: item.id, label: item.name } }">{{ item.name }}</RouterLink>
                <span>{{ item.read }} of {{ item.total }} read</span>
              </div>
              <div class="track" aria-hidden="true"><span :style="{ width: item.total / genrePeak * 100 + '%' }" /></div>
              <div class="track" aria-hidden="true"><span class="read-bar" :style="{ width: item.read / genrePeak * 100 + '%' }" /></div>
            </li>
          </ul>
          <button v-if="genres.length > 5" type="button" :aria-expanded="expandGenres" @click="expandGenres = !expandGenres">
            {{ expandGenres ? 'Show fewer genres' : 'Show all genres' }}
          </button>
        </template>
      </section>

      <section v-if="prefs.showAuthorJourney" class="insight-panel" aria-labelledby="author-journey-title">
        <header class="between">
          <h2 id="author-journey-title">Author journey</h2>
          <label v-if="authors.length">Author
            <select v-model="authorId">
              <option v-for="author in authors" :key="author.id" :value="author.id">{{ author.name }}</option>
            </select>
          </label>
        </header>
        <p v-if="!authors.length" class="muted">No authors in your library yet.</p>
        <template v-else>
          <p class="muted">{{ authorRead }} of {{ authorBooks.length }} books read · Publication order</p>
          <progress :value="authorRead" :max="authorBooks.length" aria-label="Books read by this author" />
          <ol class="journey">
            <li v-for="book in authorBooks" :key="book.id">
              <span class="muted">{{ book.publicationYear ?? '—' }}</span>
              <RouterLink :to="{ name: 'book', params: { id: book.id } }">{{ book.title }}</RouterLink>
              <span class="status" :class="{ complete: book.status === 'Read' }">{{ book.status }}</span>
            </li>
          </ol>
        </template>
      </section>
      <ReadingReview v-if="prefs.showReadingReview" :books="books" />
      <LibraryConstellation v-if="prefs.showLibraryConstellation" :books="books" />
    </template>
  </div>
</template>

<script setup>
import { computed, onMounted, ref, watch } from 'vue'
import api from '@/lib/http.js'
import { catalogueAccount } from '@/auth/catalogueAccount.js'
import { dashboardPanels } from '@/config/dashboardPanels.js'
import { getApiBase } from '@/lib/getApiBase'
import { useSettingsStore } from '@/stores/settingsStore.js'
import ReadingReview from './ReadingReview.vue'
import LibraryConstellation from './LibraryConstellation.vue'

const store = useSettingsStore()
const prefs = store.library
const enabled = computed(() => store.loaded && dashboardPanels.some(panel => prefs[panel.key]))
const books = ref(null)
const error = ref(false)
const loading = ref(false)
const revision = ref(0)
const shelf = ref(null)
const genre = ref(null)
const length = ref(null)
const picked = ref(null)
const authorId = ref(null)
const expandGenres = ref(false)
const cover = id => getApiBase() + '/api/books/' + id + '/cover'

onMounted(() => store.initialize())
watch([enabled, catalogueAccount, revision], async ([show], _, onCleanup) => {
  books.value = null
  picked.value = null
  shelf.value = null
  genre.value = null
  length.value = null
  error.value = false
  loading.value = show
  if (!show) return
  const request = new AbortController()
  onCleanup(() => request.abort())
  try {
    const { data } = await api.get('/api/dashboard/library-insights', { signal: request.signal })
    if (!Array.isArray(data)) throw new Error('Invalid library insights response')
    if (!request.signal.aborted) books.value = data
  } catch {
    if (!request.signal.aborted) error.value = true
  } finally {
    if (!request.signal.aborted) loading.value = false
  }
}, { immediate: true })

const matches = computed(() => (books.value ?? []).filter(book => book.status === 'Unread'
  && (shelf.value === null || (book.shelfId ?? 0) === shelf.value)
  && (genre.value === null || (genre.value === 0 ? !book.genres.length : book.genres.some(tag => tag.id === genre.value)))
  && (length.value === null || (book.pages && book.pages <= length.value))))
watch([shelf, genre, length], () => { picked.value = null })
function draw() {
  const options = matches.value.length > 1 ? matches.value.filter(book => book.id !== picked.value?.id) : matches.value
  picked.value = options[Math.floor(Math.random() * options.length)] ?? null
}
const orderedNames = values => [...values].sort((a, b) => a.name.localeCompare(b.name) || a.id - b.id)
const shelves = computed(() => orderedNames(new Map((books.value ?? []).filter(book => book.shelfId != null)
  .map(book => [book.shelfId, { id: book.shelfId, name: book.shelf }])).values()))
const genres = computed(() => {
  const rows = new Map()
  for (const book of books.value ?? []) {
    const tags = book.genres.length ? book.genres : [{ id: 0, name: 'Unclassified' }]
    for (const tag of tags) {
      if (!rows.has(tag.id)) rows.set(tag.id, { ...tag, total: 0, read: 0 })
      const row = rows.get(tag.id)
      row.total++
      if (book.status === 'Read') row.read++
    }
  }
  return orderedNames(rows.values()).sort((a, b) => b.total - a.total)
})
const genrePeak = computed(() => genres.value[0]?.total || 1)
const visibleGenres = computed(() => expandGenres.value ? genres.value : genres.value.slice(0, 5))
const authors = computed(() => orderedNames(new Map((books.value ?? []).flatMap(book =>
  book.authors.map(author => [author.id, author]))).values()))
watch(authors, values => {
  if (!values.some(author => author.id === authorId.value)) authorId.value = values[0]?.id ?? null
}, { immediate: true })
const authorBooks = computed(() => (books.value ?? []).filter(book => book.authors.some(author => author.id === authorId.value))
  .sort((a, b) => (a.publicationYear ?? Infinity) - (b.publicationYear ?? Infinity) || a.title.localeCompare(b.title)))
const authorRead = computed(() => authorBooks.value.filter(book => book.status === 'Read').length)
</script>

<style scoped src="./insight-panel.css"></style>
<style scoped>
.insights { display: grid; gap: .85rem; margin-top: 1.25rem; }
.filters { display: flex; flex-wrap: wrap; align-items: end; gap: .6rem; margin-top: .75rem; }
.filters label { display: grid; gap: .25rem; flex: 1 1 130px; }
.pick { display: flex; align-items: center; gap: 1rem; margin-top: .7rem; }
.pick img { width: 64px; height: 96px; object-fit: cover; border-radius: .4rem; }
.pick h3 { margin: 0; }
.genre-list, .journey { list-style: none; padding: 0; }
.genre-list li + li { margin-top: .65rem; }
.track { height: 5px; background: var(--line); margin-top: .25rem; border-radius: 999px; }
.track span { display: block; height: 100%; background: var(--brand); border-radius: inherit; }
.track .read-bar, .legend span + span::before { background: #57c7ad; }
.legend { display: flex; flex-wrap: wrap; gap: .75rem; font-size: .85rem; }
.legend span::before { content: ''; display: inline-block; width: .55rem; height: .55rem; margin-inline-end: .3rem; border-radius: 50%; background: var(--brand); }
progress { width: 100%; accent-color: var(--brand); }
.journey li { display: grid; grid-template-columns: 3rem minmax(0, 1fr) auto; gap: .5rem; align-items: center; padding: .5rem 0; border-top: 1px solid var(--line); }
.status { color: var(--sub); font-size: .85rem; }
.complete { color: #75d8be; }
</style>
