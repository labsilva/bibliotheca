<template>
    <section v-if="filters" aria-labelledby="filtered-library-title">
      <header class="filtered-heading">
        <h1 id="filtered-library-title">My library</h1>
        <RouterLink :to="{ name: 'user-library' }">Clear filter</RouterLink>
      </header>
      <BookCarousel :title="filterTitle" :books="filtered" empty-message="No matching books in your library"
        :loading="loadingFiltered" :error="errFiltered" :retry="retryFiltered" :load-more="moreFiltered"
        :has-more="hasFiltered" :loading-more="loadingMoreFiltered" :more-error="moreErrorFiltered" />
    </section>
    <template v-else>
    <BookCarousel v-if="store.loaded && store.library.showReadingBooks" title="Reading books" :books="reading" empty-message="No books are being read" :loading="loadingReading" :error="errReading" :retry="retryReading" :load-more="moreReading" :has-more="hasReading" :loading-more="loadingMoreReading" :more-error="moreErrorReading" />
    <div id="unread-books">
      <BookCarousel v-if="showUnread" title="Unread books" :books="unread" empty-message="No unread books" :loading="loadingUnread" :error="errUnread" :retry="retryUnread" :load-more="moreUnread" :has-more="!showAllUnread && hasUnread" :loading-more="loadingMoreUnread" :more-error="moreErrorUnread" />
      <nav v-if="showAllUnread && unreadTotal > 20" aria-label="Unread book pages">
        <button type="button" :disabled="unreadPage === 0 || loadingUnread" @click="unreadPage--">Previous page</button>
        <span> Page {{ unreadPage + 1 }} </span>
        <button type="button" :disabled="(unreadPage + 1) * 20 >= unreadTotal || loadingUnread" @click="unreadPage++">Next page</button>
      </nav>
    </div>
    <BookCarousel v-if="store.loaded && store.library.showReadBooks" title="Read books" :books="read" empty-message="No read books" :loading="loadingRead" :error="errRead" :retry="retryRead" :load-more="moreRead" :has-more="hasRead" :loading-more="loadingMoreRead" :more-error="moreErrorRead" />
    <hr />
    <BookCarousel
      v-if="store.loaded && store.library.showShelves && (shelvesError || (loadingShelves && !shelves.length))"
      title="Shelves"
      error-message="Could not load shelves."
      :error="shelvesError"
      :loading="loadingShelves"
      :retry="retryShelves"
    />
    <ShelfBookCarousel v-for="shelf in visibleShelves" :key="shelf.shelve" :name="shelf.shelve" />
    </template>
</template>

<script setup>
import { computed, ref, watch, onMounted } from 'vue'
import { useRoute } from 'vue-router'
import { useSettingsStore } from '@/stores/settingsStore.js'
import BookCarousel from '@/components/BookCarousel.vue'
import ShelfBookCarousel from '@/components/ShelfBookCarousel.vue'
import { useShelves, fetchBooks } from '@/composables/useLibraries.js'

const store = useSettingsStore()
const route = useRoute()
const filters = computed(() => {
  const { genreId, authorId } = route?.query ?? {}
  if (typeof genreId === 'string' && /^\d+$/.test(genreId)) return { genreId }
  if (typeof authorId === 'string' && /^[1-9]\d*$/.test(authorId)) return { authorId }
  return null
})
const filterTitle = computed(() => {
  const label = route?.query.label
  return typeof label === 'string' && label ? label : 'Matching books'
})
const {
  books: filtered, loading: loadingFiltered, error: errFiltered, refetch: retryFiltered,
  loadMore: moreFiltered, hasMore: hasFiltered, loadingMore: loadingMoreFiltered, moreError: moreErrorFiltered,
} = fetchBooks({ filters, enabled: () => Boolean(filters.value) })
const showAllUnread = computed(() => route?.hash === '#unread-books')
const showUnread = computed(() => showAllUnread.value || (store.loaded && store.library.showUnreadBooks))
const unreadPage = ref(0)
watch(showAllUnread, () => { unreadPage.value = 0 })

onMounted(() => {
  store.initialize()
})

const { books: unread, total: unreadTotal, loading: loadingUnread, error: errUnread, refetch: retryUnread, loadMore: moreUnread, hasMore: hasUnread, loadingMore: loadingMoreUnread, moreError: moreErrorUnread } = fetchBooks({
  list: 'unread',
  page: () => showAllUnread.value ? unreadPage.value : 0,
  size: () => showAllUnread.value ? 20 : store.library.unreadBooksCount,
  enabled: () => !filters.value && showUnread.value,
})
const { books: read, loading: loadingRead, error: errRead, refetch: retryRead, loadMore: moreRead, hasMore: hasRead, loadingMore: loadingMoreRead, moreError: moreErrorRead } = fetchBooks({
  list: 'read',
  page: 0,
  size: () => store.library.readBooksCount,
  enabled: () => !filters.value && store.loaded && store.library.showReadBooks,
})
const { books: reading, loading: loadingReading, error: errReading, refetch: retryReading, loadMore: moreReading, hasMore: hasReading, loadingMore: loadingMoreReading, moreError: moreErrorReading } = fetchBooks({
  list: 'reading',
  page: 0,
  size: () => store.library.readingBooksCount,
  enabled: () => !filters.value && store.loaded && store.library.showReadingBooks,
})
const { shelves, loading: loadingShelves, error: shelvesError, refetch: retryShelves } = useShelves()

const visibleShelves = computed(() => store.loaded && store.library.showShelves ? shelves.value : [])
</script>

<style scoped>
.filtered-heading { display: flex; justify-content: space-between; align-items: center; gap: .75rem; }
.filtered-heading a { color: var(--brand-glow); }

hr {
  color: var(--brand-glow);
  box-shadow: 0 0 6px var(--brand-glow);
  margin-bottom: 16px;
}
</style>
