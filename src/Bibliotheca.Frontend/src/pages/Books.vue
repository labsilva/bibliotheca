<template>
  <header class="catalogue-heading">
    <h1>Books</h1>
    <div class="header-actions">
      <div class="view-switch" role="group" aria-label="Books view">
        <button type="button" aria-label="Carousels" title="Carousels"
                :aria-pressed="store.library.booksView !== 'list'" @click="store.library.booksView = 'carousel'">
          <font-awesome-icon :icon="faTableColumns" aria-hidden="true" />
        </button>
        <button type="button" aria-label="List" title="List"
                :aria-pressed="store.library.booksView === 'list'" @click="store.library.booksView = 'list'">
          <font-awesome-icon :icon="faListUl" aria-hidden="true" />
        </button>
      </div>
      <RouterLink class="organise-action" to="/library/unshelved" title="Organise unshelved books"
                  aria-label="Organise unshelved books"
                  :aria-describedby="!loadingUnshelved && !errUnshelved ? 'unshelved-count' : undefined">
        <font-awesome-icon :icon="faLayerGroup" aria-hidden="true" />
        <span class="organise-label">Organise unshelved</span>
        <span v-if="!loadingUnshelved && !errUnshelved" id="unshelved-count" class="unshelved-count">
          {{ totalUnshelved }}
        </span>
      </RouterLink>
    </div>
    <dl class="metrics" aria-label="Book counts">
      <div v-for="{ label, total, icon } in metrics" :key="label" class="metric">
        <dt><font-awesome-icon :icon="icon" aria-hidden="true" /> {{ label }}</dt>
        <dd>{{ total ?? '—' }}</dd>
      </div>
    </dl>
  </header>
  <BookListView v-if="store.loaded && store.library.booksView === 'list'" />
  <template v-else>
    <BookCarousel title="Recently Added" :books="recent" emptyMessage="No recent books, start by adding one" 
                  @book-menu="onMenu" :loading="loadingRecent" :error="errRecent" :retry="retryRecent" :load-more="moreRecent" :has-more="hasRecent" :loading-more="loadingMoreRecent" :more-error="moreErrorRecent" />
    <BookCarousel title="Reading" :books="reading" emptyMessage="No books currently being read" 
                  @book-menu="onMenu" :loading="loadingReading" :error="errReading" :retry="retryReading" :load-more="moreReading" :has-more="hasReading" :loading-more="loadingMoreReading" :more-error="moreErrorReading" />
    <BookCarousel title="Latest read" :books="read" emptyMessage="No books read recently" 
                  @book-menu="onMenu" :loading="loadingRead" :error="errRead" :retry="retryRead" :load-more="moreRead" :has-more="hasRead" :loading-more="loadingMoreRead" :more-error="moreErrorRead" />
    <BookCarousel id="unshelved-books" title="Unshelved books" :books="unshelved" emptyMessage="No books unshelved"
                  @book-menu="onMenu" :loading="loadingUnshelved" :error="errUnshelved" :retry="retryUnshelved" :load-more="moreUnshelved" :has-more="hasUnshelved" :loading-more="loadingMoreUnshelved" :more-error="moreErrorUnshelved" />
  </template>
</template>

<script setup>
import { computed, onMounted } from 'vue'
import { faBook, faBookOpen, faCircleCheck, faLayerGroup, faListUl, faTableColumns } from '@fortawesome/free-solid-svg-icons'
import { useSettingsStore } from '@/stores/settingsStore.js'
import BookListView from '@/components/BookListView.vue'
import BookCarousel from '@/components/BookCarousel.vue'
import { getBooks } from '@/composables/useBooks.js'

const store = useSettingsStore()
onMounted(() => store.initialize())

const { books: recent, total: totalRecent, loading: loadingRecent, error: errRecent, refetch: retryRecent, loadMore: moreRecent, hasMore: hasRecent, loadingMore: loadingMoreRecent, moreError: moreErrorRecent } =
  getBooks({ list: 'recent', page: 0, size: 20 })

const { books: reading, total: totalReading, loading: loadingReading, error: errReading, refetch: retryReading, loadMore: moreReading, hasMore: hasReading, loadingMore: loadingMoreReading, moreError: moreErrorReading } =
  getBooks({ list: 'reading', page: 0, size: 100 })

const { books: read, total: totalRead, loading: loadingRead, error: errRead, refetch: retryRead, loadMore: moreRead, hasMore: hasRead, loadingMore: loadingMoreRead, moreError: moreErrorRead } =
  getBooks({ list: 'read', page: 0, size: 10 })

const { books: unshelved, total: totalUnshelved, loading: loadingUnshelved, error: errUnshelved, refetch: retryUnshelved, loadMore: moreUnshelved, hasMore: hasUnshelved, loadingMore: loadingMoreUnshelved, moreError: moreErrorUnshelved } =
  getBooks({ list: 'unshelved', page: 0, size: 10 })

function onMenu(book){
  // Placeholder para menu de contexto
}
const metrics = computed(() => [
  { label: 'Shared catalogue', total: totalRecent.value, icon: faBook },
  { label: 'My reading', total: totalReading.value, icon: faBookOpen },
  { label: 'My read', total: totalRead.value, icon: faCircleCheck },
])
</script>

<style scoped>
.catalogue-heading {
  display: grid;
  grid-template-columns: minmax(0, 1fr) auto;
  align-items: center;
  gap: 12px;
  margin-bottom: 16px;
}
.catalogue-heading h1 { margin: 0; }
.header-actions, .view-switch { display: flex; align-items: center; flex-wrap: wrap; gap: 8px; }
.header-actions { justify-content: flex-end; }
.metrics {
  grid-column: 1 / -1;
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin: 0;
}
.metric {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: .75rem;
  padding: .5rem .7rem;
  border: 1px solid var(--line);
  border-radius: var(--radius);
  background: var(--panel);
  font-size: .875rem;
}
.metric dt { color: var(--sub); }
.metric dt svg { margin-inline-end: .3rem; color: var(--brand-glow); }
.metric dd {
  margin: 0;
  padding: .15rem .5rem;
  border-radius: 999px;
  background: color-mix(in srgb, var(--brand) 13%, var(--panel));
  color: var(--text);
  font-weight: 650;
  font-variant-numeric: tabular-nums;
}
.header-actions button, .organise-action {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  box-sizing: border-box;
  min-width: 44px;
  min-height: 44px;
  gap: 8px;
  padding: 0 11px;
  border: 1px solid var(--line);
  border-radius: var(--radius);
  background: var(--panel);
  color: var(--fg);
  text-decoration: none;
  font: inherit;
}
.header-actions button:hover, .organise-action:hover { border-color: var(--brand); }
.view-switch button[aria-pressed="true"] {
  border-color: var(--brand);
  color: var(--brand-glow);
  background: color-mix(in srgb, var(--brand) 13%, var(--panel));
}
.unshelved-count {
  padding: .12rem .45rem;
  border-radius: 999px;
  color: var(--brand-glow);
  background: color-mix(in srgb, var(--brand) 18%, var(--panel));
  font-variant-numeric: tabular-nums;
}
@media (max-width: 650px) {
  .organise-label { display: none; }
}
</style>
