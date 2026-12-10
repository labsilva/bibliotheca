<template>
  <div class="search-wrap" ref="wrapRef">
    <div class="search-input">
      <font-awesome-icon icon="fa-solid fa-search" class="icon" />
      <input
        v-model="q"
        type="text"
        role="combobox"
        aria-label="Search catalogue"
        placeholder="Search library…"
        aria-autocomplete="list"
        :aria-expanded="open"
        :aria-controls="open ? listId : undefined"
        :aria-activedescendant="open && activeIndex >= 0 ? listId + '-' + activeIndex : undefined"
        @keydown="onKeydown"
        @focus="open = results.length > 0"
      />
      <span v-if="loading" class="spinner" aria-label="A procurar…"></span>
    </div>

    <div v-if="open" class="search-panel">
      <ul :id="listId" role="listbox" aria-label="Search results" :aria-busy="loading">
        <li
          v-for="(item, i) in results"
          :key="item.area + '-' + item.id"
          :id="listId + '-' + i"
          :class="['row', { active: i === activeIndex }]"
          role="option"
          :aria-selected="i === activeIndex"
          @mouseenter="activeIndex = i"
          @mousedown.prevent
          @click="goTo(item)"
        >
          <AuthorThumbnail v-if="item.area === 'Author'" class="author-thumb" :name="item.title"
                           :url="item.photoUrl" initials aria-hidden="true" />
          <span v-else class="result-thumb" :class="{ 'result-thumb--cover': item.area === 'Book' }" aria-hidden="true">
            <font-awesome-icon :icon="resultIcons[item.area] ?? faBook" />
            <img v-if="item.imagePath" :key="item.imagePath" :src="item.imagePath" alt=""
                 @error="$event.target.hidden = true" />
          </span>
          <span class="result-title">{{ item.title }}</span>
          <span class="result-type">
            <span class="pill" :class="toPillClass(item.area)">{{ item.area }}</span>
            <font-awesome-icon :icon="faChevronRight" class="result-arrow" aria-hidden="true" />
          </span>
        </li>
      </ul>

      <ul v-if="bookResults.length" class="wishlist-results" aria-label="Wishlist actions for matching books">
        <li v-for="book in bookResults" :key="book.id">
          <span>{{ book.title }}</span>
          <WishlistToggle :wishlist="wishlist" :book-id="Number(book.id)" :isbn="book.isbn ?? undefined" />
        </li>
      </ul>

      <div v-if="error" class="error" role="status">Erro a pesquisar</div>
      <div v-else-if="!results.length && !loading" class="empty" role="status">Sem resultados</div>
    </div>
  </div>
</template>

<script setup>
import { computed, ref, onMounted, onBeforeUnmount, useId, nextTick } from 'vue'
import { useRouter } from 'vue-router'
import { faBook, faChevronRight, faFolder, faLayerGroup, faListOl } from '@fortawesome/free-solid-svg-icons'
import AuthorThumbnail from '@/components/AuthorThumbnail.vue'
import { useSearch } from '@/composables/useSearch'
import WishlistToggle from '@/components/WishlistToggle.vue'
import { useWishlist } from '@/composables/useWishlist.js'

const resultIcons = { Book: faBook, Collection: faFolder, Series: faListOl, Shelve: faLayerGroup }
const router = useRouter()
const {
  q, results, loading, error, open, activeIndex, close, move, reset
} = useSearch()

const wishlist = useWishlist()
const bookResults = computed(() => results.value.filter(item => item.area === 'Book'))

const wrapRef = ref(null)
const listId = useId()

/* Mapear área → rota */
const areaRoute = {
  'Book':      (item) => ({ name: 'book',        params: { id: item.id } }),
  'Author':    (item) => ({ name: 'author',      params: { id: item.id } }),
  'Collection':(item) => ({ name: 'collection',  params: { id: item.id } }),
  'Series':(item) => ({ name: 'series',  params: { id: item.id } }),
  'Shelve':(item) => ({ name: 'user-library-shelve',  params: { name: item.id } }),
}

function goTo(item) {
  const fn = areaRoute[item.area]
  if (fn) {
    router.push(fn(item))
    reset()
  } 
  close()
}

async function moveWithKeyboard(direction) {
  move(direction)
  await nextTick()
  wrapRef.value?.querySelector('[role="option"][aria-selected="true"]')?.scrollIntoView?.({ block: 'nearest' })
}

function onKeydown(e) {
  if (!open.value && (e.key === 'ArrowDown' || e.key === 'ArrowUp')) {
    if (results.value.length) open.value = true
  }
  switch (e.key) {
    case 'ArrowDown': e.preventDefault(); void moveWithKeyboard(1); break
    case 'ArrowUp':   e.preventDefault(); void moveWithKeyboard(-1); break
    case 'Enter':
      if (open.value && activeIndex.value >= 0) {
        e.preventDefault()
        goTo(results.value[activeIndex.value])
      }
      break
    case 'Escape': close(); break
  }
}

function onClickOutside(ev) {
  if (!wrapRef.value) return
  if (!wrapRef.value.contains(ev.target)) close()
}
onMounted(() => document.addEventListener('click', onClickOutside))
onBeforeUnmount(() => document.removeEventListener('click', onClickOutside))

function toPillClass(area) {
  switch (area) {
    case 'Book': return 'pill--book'
    case 'Author': return 'pill--author'
    case 'Collection': return 'pill--collection'
    case 'Series': return 'pill--series'
    case 'Shelve': return 'pill--shelve'
    default: return 'pill--other'
  }
}
</script>

<style scoped>
.search-wrap { position: relative; width: 100%; }
.search-input {
  position: relative;
  min-width: 0;
  border: 1px solid var(--line);
  border-radius: 14px;
  background: linear-gradient(180deg, #1d2739, #171f2d);
}
@media (prefers-reduced-motion: no-preference) {
  .search-input { transition: border-color .16s ease, box-shadow .16s ease; }
}
@media (hover: hover) {
  .search-input:hover { border-color: #4b6c99; box-shadow: 0 0 12px rgb(57 126 245 / 16%); }
}
.search-input:focus-within {
  border-color: #72a5ff;
  box-shadow: 0 0 0 3px rgb(83 142 255 / 20%), 0 0 22px rgb(52 123 255 / 21%);
}
.search-input input, .search-input input:focus {
  box-sizing: border-box;
  width: 100%;
  height: 42px;
  padding: 0 30px 0 39px;
  border: 0;
  border-radius: inherit;
  background: transparent;
  color: var(--text);
  box-shadow: none;
  outline: none;
}
.search-input input::placeholder { color: var(--sub); }
.search-input .icon {
  position: absolute;
  left: 13px;
  top: 50%;
  transform: translateY(-50%);
  width: 17px;
  height: 17px;
  color: #95acca;
  pointer-events: none;
}
.search-input:hover .icon, .search-input:focus-within .icon { color: #82b5ff; }
.spinner {
  position: absolute; right: 10px; top: 50%; transform: translateY(-50%);
  width: 14px; height: 14px; border-radius: 50%;
  border: 2px solid color-mix(in oklab, var(--sub) 50%, transparent);
  border-top-color: var(--brand);
  animation: spin .8s linear infinite;
}
@keyframes spin { to { transform: translateY(-50%) rotate(360deg) } }

.search-panel {
  position: absolute;
  top: calc(100% + .45rem);
  left: 0;
  width: min(100%, 38rem);
  box-sizing: border-box;
  background: var(--panel);
  border: 1px solid var(--line);
  border-radius: 12px;
  padding: 6px;
  max-height: 75dvh;
  overflow: auto;
  box-shadow: 0 12px 32px rgba(0,0,0,.35);
  z-index: 20;
}
.search-panel ul { list-style: none; margin: 0; padding: 0; }
.row {
  display: grid;
  grid-template-columns: 42px minmax(0, 1fr) auto;
  gap: .65rem;
  align-items: center;
  min-height: 58px;
  padding: .4rem .55rem;
  border: 1px solid transparent;
  border-radius: 9px;
  cursor: pointer;
}
.row:hover, .row.active {
  border-color: #344d75;
  background: color-mix(in srgb, var(--brand) 15%, var(--panel));
}
.result-thumb, .author-thumb {
  box-sizing: border-box;
  border: 1px solid var(--line);
  background: #192a43;
  color: #a6c1ed;
}
.author-thumb { --author-thumbnail-size: 42px; font-size: .75rem; font-weight: 700; }
.result-thumb {
  position: relative;
  display: grid;
  place-items: center;
  width: 42px;
  height: 42px;
  border-radius: 7px;
  overflow: hidden;
}
.result-thumb--cover { height: 56px; }
.result-thumb img { position: absolute; inset: 0; width: 100%; height: 100%; object-fit: cover; }
.result-title { color: var(--text); font-weight: 600; overflow-wrap: anywhere; }
.result-type { display: flex; align-items: center; gap: .5rem; }
.result-arrow { color: #89b5fb; font-size: .7rem; }
.pill {
  display: inline-block;
  padding: 2px 8px;
  border-radius: 999px;
  font-size: 12px;
  line-height: 1.5;
  border: 1px solid var(--line);
}

.pill--book {
  background: color-mix(in oklab, #3ddcff 22%, transparent);
  border-color: #2a9fd6;
  color: #9ad7ff;
}

.pill--series {
  background: color-mix(in oklab, #ca4224 22%, transparent);
  border-color: #f6a58f;
  color: #f6a58f;
}

.pill--author {
  background: color-mix(in oklab, var(--brand) 20%, transparent);
  border-color: #2aa86f;
  color: #9bf0c3;
}

.pill--shelve {
  background: color-mix(in oklab, #d4ff00 22%, transparent);
  border-color: #7a8200;
  color: #c3dd6b;
}

.pill--collection {
  background: color-mix(in oklab, #8b5cf6 22%, transparent);
  border-color: #6d28d9;
  color: #c4b5fd;
}
.pill--other {
  background: color-mix(in oklab, var(--sub) 20%, transparent);
  color: var(--sub);
}
.empty, .error {
  padding: 10px; text-align: center; color: var(--sub);
}

@media (max-width: 768px) {
  .search-wrap { position: static; }
  .search-panel { width: 100%; }
  .search-input input { padding-left: 29px; padding-right: 21px; font-size: 16px; }
  .search-input .icon { left: 8px; width: 15px; height: 15px; }
  .spinner { right: 5px; width: 11px; height: 11px; }
  .row { gap: .45rem; }
}
.wishlist-results { list-style: none; margin: 0; padding: 6px 12px; border-top: 1px solid var(--line); }
.wishlist-results li { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 6px; }
</style>
