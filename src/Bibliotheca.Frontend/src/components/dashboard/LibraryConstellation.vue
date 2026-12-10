<template>
  <section class="insight-panel constellation" aria-labelledby="constellation-title">
    <header class="between">
      <h2 id="constellation-title"><font-awesome-icon :icon="faCircleNodes" aria-hidden="true" /> Library constellation</h2>
      <div v-if="books.length" class="connection-types" role="group" aria-label="Connection types">
        <button v-for="type in types" :key="type.key" type="button" :aria-pressed="active.has(type.key)"
          :style="{ '--connection': type.color }" @click="toggle(type.key)">
          <font-awesome-icon :icon="type.icon" aria-hidden="true" /> {{ type.label }}
        </button>
      </div>
    </header>
    <p v-if="!books.length" class="muted">No books in your library yet.</p>
    <template v-else-if="selected">
      <div class="between graph-controls">
        <label>Explore from
          <select v-model="selectedId">
            <option v-for="book in books" :key="book.id" :value="book.id">{{ book.title }}</option>
          </select>
        </label>
        <div v-if="neighbors.length" class="zoom-controls" role="group" aria-label="Graph zoom">
          <button type="button" aria-label="Zoom out" :disabled="zoom <= 1" @click="zoom -= .25">−</button>
          <span>{{ Math.round(zoom * 100) }}%</span>
          <button type="button" aria-label="Zoom in" :disabled="zoom >= 2" @click="zoom += .25">+</button>
        </div>
      </div>

      <div class="constellation-layout">
        <div class="graph-scroll" ref="graphScroll">
          <div class="graph" :style="{ width: zoom * 100 + '%', height: (neighbors.length ? zoom * 360 : 190) + 'px' }">
            <canvas v-if="neighbors.length" ref="canvas" aria-hidden="true"></canvas>
            <div class="orbit orbit--outer" aria-hidden="true"></div>
            <div class="orbit orbit--inner" aria-hidden="true"></div>
            <div class="center node" tabindex="-1">
              <div :key="selected.id" class="focus-cover" aria-hidden="true">
                <font-awesome-icon :icon="faBook" />
                <img :src="cover(selected.id)" alt="" @error="$event.target.hidden = true">
              </div>
              <strong>{{ selected.title }}</strong>
            </div>
            <button v-for="node in nodes" :key="node.book.id" type="button" class="node satellite"
              :style="{ left: node.x + '%', top: node.y + '%', '--connection': node.links[0].color }"
              :aria-label="description(node)" :title="description(node)" @click="focusBook(node.book.id)">
              <span class="satellite-title">{{ node.book.title }}</span>
              <span class="satellite-types" aria-hidden="true">
                <font-awesome-icon v-for="type in node.types" :key="type.key" :icon="type.icon" :style="{ color: type.color }" />
              </span>
            </button>
          </div>
        </div>

        <div class="graph-detail">
          <h3>{{ selected.title }}</h3>
          <p v-if="selected.authors.length" class="muted">{{ selected.authors.map(author => author.name).join(', ') }}</p>
          <RouterLink class="open-book" :to="{ name: 'book', params: { id: selected.id } }">
            Open book <font-awesome-icon :icon="faArrowRight" aria-hidden="true" />
          </RouterLink>
          <p v-if="!neighbors.length" class="muted">{{ active.size
            ? 'No other books share the selected connections.'
            : 'Turn on a connection type to explore related books.' }}</p>
          <details v-else>
            <summary>Connections <span>{{ neighbors.length }}</span></summary>
            <ul>
              <li v-for="node in neighbors" :key="node.book.id">
                <button type="button" @click="focusBook(node.book.id)">{{ node.book.title }}</button>
                <span class="muted">{{ node.links.map(link => link.name).join(', ') }}</span>
              </li>
            </ul>
          </details>
        </div>
      </div>
    </template>
  </section>
</template>

<script setup>
import { computed, nextTick, ref, watch, watchEffect } from 'vue'
import { faArrowRight, faBook, faCircleNodes, faLayerGroup, faShapes, faUserPen } from '@fortawesome/free-solid-svg-icons'
import { getApiBase } from '@/lib/getApiBase'

const props = defineProps({ books: { type: Array, required: true } })
const types = [
  { key: 'authors', label: 'Authors', icon: faUserPen, color: '#78aaff' },
  { key: 'genres', label: 'Genres', icon: faShapes, color: '#61d8be' },
  { key: 'series', label: 'Series', icon: faLayerGroup, color: '#c4a3ff' },
]
const active = ref(new Set(['authors', 'genres']))
const selectedId = ref(null)
const zoom = ref(1)
const canvas = ref(null)
const graphScroll = ref(null)
const cover = id => getApiBase() + '/api/books/' + id + '/cover'
const selected = computed(() => props.books.find(book => book.id === selectedId.value))
watch(() => props.books, books => {
  if (!books.some(book => book.id === selectedId.value)) selectedId.value = books[0]?.id ?? null
}, { immediate: true })
watch(selectedId, () => {
  zoom.value = 1
  graphScroll.value?.scrollTo(0, 0)
})

async function focusBook(id) {
  selectedId.value = id
  await nextTick()
  graphScroll.value?.querySelector('.center')?.focus({ preventScroll: true })
}
function toggle(key) {
  if (!active.value.delete(key)) active.value.add(key)
}
const tags = (book, type) => type === 'series' ? (book.series ? [book.series] : []) : book[type]
const neighbors = computed(() => {
  if (!selected.value) return []
  const selectedTypes = types.filter(type => active.value.has(type.key)).map(type => ({
    ...type, ids: new Set(tags(selected.value, type.key).map(tag => tag.id)),
  }))
  return props.books.filter(book => book.id !== selectedId.value).map(book => {
    const links = selectedTypes.flatMap(type => tags(book, type.key)
      .filter(tag => type.ids.has(tag.id)).map(tag => ({ ...type, name: tag.name })))
    return { book, links, types: types.filter(type => links.some(link => link.key === type.key)) }
  }).filter(node => node.links.length)
    .sort((a, b) => b.links.length - a.links.length || a.book.title.localeCompare(b.book.title))
    .slice(0, 8)
})

const description = node => node.book.title + ' · ' + node.links.map(link => link.name).join(', ')
const nodes = computed(() => neighbors.value.map((node, index, list) => {
  const angle = 2 * Math.PI * index / list.length - Math.PI / 2
  return { ...node, x: 50 + 33 * Math.cos(angle), y: 50 + 37 * Math.sin(angle) }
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
    for (const node of points) {
      const x = width * node.x / 100
      const y = height * node.y / 100
      const middleX = width / 2
      const middleY = height / 2
      node.types.forEach((type, index) => {
        const bend = 12 + index * 10
        const gradient = context.createLinearGradient(middleX, middleY, x, y)
        gradient.addColorStop(0, type.color + '30')
        gradient.addColorStop(1, type.color + 'd0')
        context.strokeStyle = gradient
        context.lineWidth = 1.5
        context.beginPath()
        context.moveTo(middleX, middleY)
        context.quadraticCurveTo((middleX + x) / 2 + bend, (middleY + y) / 2 - bend, x, y)
        context.stroke()
      })
    }
  }
  const observer = new ResizeObserver(draw)
  observer.observe(element)
  onCleanup(() => observer.disconnect())
}, { flush: 'post' })
</script>

<style scoped src="./insight-panel.css"></style>
<style scoped>
.constellation h2 svg { margin-inline-end: .3rem; color: var(--brand-glow); }
.connection-types, .zoom-controls { display: flex; flex-wrap: wrap; align-items: center; gap: .4rem; }
.connection-types button { display: inline-flex; align-items: center; gap: .4rem; }
.connection-types button[aria-pressed="true"] { border-color: var(--connection); color: var(--connection); }
.graph-controls { margin-top: .8rem; }
.graph-controls label { display: flex; flex-wrap: wrap; align-items: center; gap: .4rem; max-width: 100%; }
.graph-controls select { max-width: min(100%, 22rem); }
.zoom-controls { font-variant-numeric: tabular-nums; color: var(--sub); }
.zoom-controls button { min-width: 44px; }
.constellation-layout { display: grid; grid-template-columns: minmax(0, 1fr) minmax(10rem, 27%); gap: .7rem; margin-top: .75rem; }
.graph-scroll {
  overflow: auto;
  max-height: 480px;
  border: 1px solid var(--line);
  border-radius: var(--radius);
  background: var(--bg);
}
.graph {
  position: relative;
  isolation: isolate;
  overflow: hidden;
  background:
    radial-gradient(ellipse at 50% 50%, color-mix(in srgb, var(--brand) 24%, transparent), transparent 58%),
    radial-gradient(circle, rgb(145 178 234 / 22%) 1px, transparent 1px) 0 0 / 23px 23px,
    linear-gradient(160deg, var(--panel), var(--bg));
}
.orbit {
  position: absolute;
  inset: 13% 17%;
  border: 1px solid rgb(120 170 255 / 13%);
  border-radius: 50%;
  pointer-events: none;
  z-index: -1;
}
.orbit--inner { inset: 25% 28%; }
canvas { position: absolute; width: 100%; height: 100%; inset: 0; pointer-events: none; }
.graph .node { position: absolute; transform: translate(-50%, -50%); }
.graph .satellite {
  display: grid;
  justify-items: center;
  align-content: center;
  gap: .18rem;
  width: min(30%, 11rem);
  min-height: 48px;
  padding: .3rem .4rem;
  border-color: color-mix(in srgb, var(--connection) 45%, var(--line));
  background: color-mix(in srgb, var(--connection) 8%, var(--panel));
  box-shadow: 0 4px 14px rgb(0 0 0 / 32%);
  font-size: .78rem;
}
@media (prefers-reduced-motion: no-preference) {
  .graph .satellite { transition: border-color .16s ease, box-shadow .16s ease; }
}
.graph .satellite:hover, .graph .satellite:focus-visible {
  border-color: var(--connection);
  box-shadow: 0 0 16px color-mix(in srgb, var(--connection) 32%, transparent);
}
.satellite-title { max-width: 100%; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.satellite-types { display: flex; gap: .3rem; font-size: .72rem; }
.center {
  left: 50%;
  top: 50%;
  display: grid;
  justify-items: center;
  gap: .4rem;
  max-width: 30%;
  text-align: center;
}
.center strong {
  max-width: 100%;
  padding: .22rem .45rem;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  border-radius: .4rem;
  background: var(--panel);
  font-size: .8rem;
}
.focus-cover {
  position: relative;
  display: grid;
  place-items: center;
  width: 59px;
  height: 87px;
  overflow: hidden;
  border-radius: .45rem;
  border: 1px solid var(--brand-glow);
  background: var(--panel);
  color: var(--brand-glow);
  box-shadow: 0 0 24px color-mix(in srgb, var(--brand) 58%, transparent);
}
.focus-cover img { position: absolute; inset: 0; width: 100%; height: 100%; object-fit: cover; }
.graph-detail { padding: .8rem; border: 1px solid var(--line); border-radius: var(--radius); background: var(--bg); overflow-wrap: anywhere; }
.graph-detail h3 { margin: 0; font-size: 1rem; }
.graph-detail p { margin: .35rem 0 .65rem; }
.open-book { display: inline-flex; align-items: center; gap: .4rem; }
.graph-detail details { margin-top: .85rem; border-top: 1px solid var(--line); padding-top: .6rem; }
.graph-detail summary { cursor: pointer; }
.graph-detail summary span { color: var(--sub); margin-inline-start: .2rem; }
.graph-detail ul { margin: .5rem 0 0; padding: 0; list-style: none; }
.graph-detail li + li { margin-top: .4rem; }
.graph-detail li span { display: block; font-size: .8rem; }
.graph-detail li button { text-align: start; overflow-wrap: anywhere; }
@media (max-width: 760px) {
  .constellation-layout { grid-template-columns: minmax(0, 1fr); }
}
</style>
