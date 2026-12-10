<template>
  <section class="insight-panel" aria-labelledby="constellation-title">
    <header class="between">
      <h2 id="constellation-title">Library constellation</h2>
      <div v-if="books.length" class="between" role="group" aria-label="Connection types">
        <button v-for="type in types" :key="type.key" type="button" :aria-pressed="active.has(type.key)"
          @click="toggle(type.key)">{{ type.label }}</button>
      </div>
    </header>
    <p v-if="!books.length" class="muted">No books in your library yet.</p>
    <template v-else>
      <div class="between graph-controls">
        <label>Explore from
          <select v-model="selectedId">
            <option v-for="book in books" :key="book.id" :value="book.id">{{ book.title }}</option>
          </select>
        </label>
        <div class="between" role="group" aria-label="Graph zoom">
          <button type="button" aria-label="Zoom out" :disabled="zoom <= 1" @click="zoom -= .25">−</button>
          <button type="button" aria-label="Zoom in" :disabled="zoom >= 2" @click="zoom += .25">+</button>
        </div>
      </div>
      <p v-if="!neighbors.length" class="muted">No other books share the selected connections.</p>
      <div v-else class="graph-scroll">
        <div class="graph" :style="{ width: zoom * 100 + '%', height: zoom * 290 + 'px' }">
          <canvas ref="canvas" aria-hidden="true"></canvas>
          <strong class="center node">{{ selected.title }}</strong>
          <button v-for="node in nodes" :key="node.book.id" type="button" class="node"
            :style="{ left: node.x + '%', top: node.y + '%' }"
            :aria-label="node.book.title + ' · ' + node.links.join(', ')"
            :title="node.book.title + ' · ' + node.links.join(', ')" @click="selectedId = node.book.id">{{ node.book.title }}</button>
        </div>
      </div>
      <div class="between graph-detail" v-if="selected">
        <div>
          <strong>{{ selected.title }}</strong>
          <p class="muted">{{ selected.authors.map(author => author.name).join(', ') }}</p>
          <details v-if="neighbors.length">
            <summary>Connections</summary>
            <ul>
              <li v-for="node in neighbors" :key="node.book.id">
                <button type="button" @click="selectedId = node.book.id">{{ node.book.title }}</button>
                <span class="muted"> {{ node.links.join(', ') }}</span>
              </li>
            </ul>
          </details>
        </div>
        <RouterLink :to="{ name: 'book', params: { id: selected.id } }">Open book</RouterLink>
      </div>
    </template>
  </section>
</template>

<script setup>
import { computed, ref, watch, watchEffect } from 'vue'

const props = defineProps({ books: { type: Array, required: true } })
const types = [{ key: 'authors', label: 'Authors' }, { key: 'genres', label: 'Genres' }, { key: 'series', label: 'Series' }]
const active = ref(new Set(['authors', 'genres']))
const selectedId = ref(null)
const zoom = ref(1)
const canvas = ref(null)
const selected = computed(() => props.books.find(book => book.id === selectedId.value))
watch(() => props.books, books => {
  if (!books.some(book => book.id === selectedId.value)) selectedId.value = books[0]?.id ?? null
}, { immediate: true })
watch(selectedId, () => { zoom.value = 1 })
function toggle(key) {
  if (!active.value.delete(key)) active.value.add(key)
}
const tags = (book, type) => type === 'series' ? (book.series ? [book.series] : []) : book[type]
const neighbors = computed(() => {
  if (!selected.value) return []
  const links = new Map([...active.value].map(type => [type, new Map(tags(selected.value, type).map(tag => [tag.id, tag.name]))]))
  return props.books.filter(book => book.id !== selectedId.value).map(book => ({
    book,
    links: [...links].flatMap(([type, matches]) => tags(book, type).filter(tag => matches.has(tag.id)).map(tag => tag.name)),
  })).filter(node => node.links.length)
    .sort((a, b) => b.links.length - a.links.length || a.book.title.localeCompare(b.book.title))
    .slice(0, 8)
})
const nodes = computed(() => neighbors.value.map((node, index, list) => {
  const angle = 2 * Math.PI * index / list.length - Math.PI / 2
  return { ...node, x: 50 + 34 * Math.cos(angle), y: 50 + 34 * Math.sin(angle) }
}))

watchEffect(onCleanup => {
  const element = canvas.value
  const points = nodes.value
  if (!element) return
  const draw = () => {
    const { width, height } = element.getBoundingClientRect()
    const scale = window.devicePixelRatio || 1
    element.width = width * scale
    element.height = height * scale
    const context = element.getContext('2d')
    if (!context) return
    context.scale(scale, scale)
    context.strokeStyle = '#5276a5'
    for (const node of points) {
      context.beginPath()
      context.moveTo(width / 2, height / 2)
      context.lineTo(width * node.x / 100, height * node.y / 100)
      context.stroke()
    }
  }
  const observer = new ResizeObserver(draw)
  observer.observe(element)
  onCleanup(() => observer.disconnect())
}, { flush: 'post' })
</script>

<style scoped src="./insight-panel.css"></style>
<style scoped>
.graph-controls, .graph-detail { margin-top: .75rem; }
.graph-controls label { display: flex; flex-wrap: wrap; align-items: center; gap: .4rem; max-width: 100%; }
.graph-controls select { max-width: min(100%, 22rem); }
.graph-scroll { overflow: auto; margin-top: .75rem; border: 1px solid var(--line); border-radius: .6rem; }
.graph { position: relative; background: radial-gradient(circle, var(--line) 1px, transparent 1px); background-size: 17px 17px; }
canvas { position: absolute; width: 100%; height: 100%; inset: 0; pointer-events: none; }
.graph .node {
  position: absolute; transform: translate(-50%, -50%); max-width: min(30%, 11rem);
  overflow: hidden; white-space: nowrap; text-overflow: ellipsis; font-size: .78rem;
}
.graph .center { left: 50%; top: 50%; padding: .5rem; border-radius: .5rem; color: var(--text); background: #27529a; }
.graph-detail ul { margin: .5rem 0; padding-inline-start: 1rem; }
.graph-detail li + li { margin-top: .2rem; }
</style>
