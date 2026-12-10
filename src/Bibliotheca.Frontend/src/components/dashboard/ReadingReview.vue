<template>
  <section class="insight-panel" aria-labelledby="reading-review-title">
    <header class="between">
      <h2 id="reading-review-title">Reading year in review</h2>
      <div class="between">
        <label>Year <select v-model="year"><option v-for="option in years" :key="option">{{ option }}</option></select></label>
        <button type="button" class="primary" :disabled="!finished.length || exporting" @click="exportReview">
          Export PDF
        </button>
        <button type="button" :disabled="!finished.length" @click="shareReview">Share</button>
      </div>
    </header>
    <p v-if="message" role="status">{{ message }}</p>
    <p v-if="!finished.length" class="muted">No completed books with a reading date this year.</p>
    <div v-else ref="report" class="report">
      <h3>My reading year · {{ year }}</h3>
      <dl class="summary">
        <div><dt>Books read</dt><dd>{{ finished.length }}</dd></div>
        <div><dt>Pages read (known)</dt><dd>{{ number.format(pages) }}</dd></div>
        <div><dt>Genres read</dt><dd>{{ genreCount }}</dd></div>
      </dl>
      <ol class="months" aria-label="Books finished by month">
        <li v-for="(count, index) in months" :key="index">
          <span class="month-count">{{ count }}</span>
          <div class="month-bar" :style="{ height: count / monthPeak * 48 + 'px' }" aria-hidden="true"></div>
          <span>{{ monthNames[index] }}</span>
        </li>
      </ol>
      <template v-if="favorites.length">
        <h4>Favourite reads</h4>
        <ul class="favorites">
          <li v-for="book in favorites" :key="book.id">
            <img :src="getApiBase() + '/api/books/' + book.id + '/cover'" alt="" @error="$event.target.hidden = true">
            <div>
              <RouterLink :to="{ name: 'book', params: { id: book.id } }">{{ book.title }}</RouterLink>
              <small>{{ book.authors.map(author => author.name).join(', ') }}</small>
            </div>
          </li>
        </ul>
      </template>
    </div>
  </section>
</template>

<script setup>
import { computed, onScopeDispose, ref } from 'vue'
import { getApiBase } from '@/lib/getApiBase'

const props = defineProps({ books: { type: Array, required: true } })
const currentYear = new Date().getFullYear()
const year = ref(currentYear)
const report = ref(null)
const message = ref('')
const exporting = ref(false)
const number = new Intl.NumberFormat()
const monthNames = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec']
const completed = computed(() => props.books.filter(book => book.status === 'Read' && book.finishedOn))
const years = computed(() => [...new Set([currentYear, ...completed.value.map(book => Number(book.finishedOn.slice(0, 4)))])]
  .sort((a, b) => b - a))
const finished = computed(() => completed.value.filter(book => book.finishedOn.startsWith(String(year.value) + '-')))
const pages = computed(() => finished.value.reduce((sum, book) => sum + (book.pages ?? 0), 0))
const genreCount = computed(() => new Set(finished.value.flatMap(book => book.genres.map(genre => genre.id))).size)
const favorites = computed(() => finished.value.filter(book => book.favorite || book.rating >= 4)
  .sort((a, b) => Number(b.favorite) - Number(a.favorite) || (b.rating ?? 0) - (a.rating ?? 0)
    || b.finishedOn.localeCompare(a.finishedOn) || a.id - b.id).slice(0, 4))
const months = computed(() => {
  const values = Array(12).fill(0)
  for (const book of finished.value) values[Number(book.finishedOn.slice(5, 7)) - 1]++
  return values
})
const monthPeak = computed(() => Math.max(1, ...months.value))

async function shareReview() {
  const title = 'My reading year · ' + year.value
  const lines = [title, `${finished.value.length} books read · ${number.format(pages.value)} known pages · ${genreCount.value} genres`]
  if (favorites.value.length) lines.push('Favourite reads: ' + favorites.value.map(book => book.title).join(', '))
  const text = lines.join('\n')
  message.value = ''
  try {
    if (navigator.share) await navigator.share({ title, text })
    else {
      await navigator.clipboard.writeText(text)
      message.value = 'Reading summary copied.'
    }
  } catch (error) {
    if (error.name !== 'AbortError') message.value = 'Could not share the reading summary.'
  }
}

let printFrame
onScopeDispose(() => printFrame?.remove())

async function exportReview() {
  if (exporting.value || !report.value) return
  exporting.value = true
  message.value = ''
  printFrame?.remove()
  const frame = document.createElement('iframe')
  printFrame = frame
  frame.title = 'Printable reading review'
  frame.style.cssText = 'position:fixed;inset:auto 0 0 auto;width:1px;height:1px;border:0;opacity:0'
  document.body.append(frame)
  try {
    const doc = frame.contentDocument
    doc.title = 'Reading year ' + year.value
    const style = doc.createElement('style')
    style.textContent = `
      body{color:#172235;font:15px system-ui;padding:20px}
      .summary,.months,.favorites{display:flex;flex-wrap:wrap;gap:12px;padding:0;list-style:none}
      .summary div,.favorites li{padding:10px;border:1px solid #ccd4df}
      dd{margin:0;font-size:1.5rem;font-weight:bold}
      .months li{text-align:center;min-width:28px;display:grid;align-content:end}
      .month-bar{background:#356fcb;print-color-adjust:exact}
      .favorites img{display:block;width:52px;height:78px;object-fit:cover}
      .favorites small{display:block}a{color:inherit;text-decoration:none}`
    doc.head.append(style)
    doc.body.append(doc.importNode(report.value, true))
    await Promise.race([
      Promise.all([...doc.images].map(image => image.decode().catch(() => { image.hidden = true }))),
      new Promise(resolve => setTimeout(resolve, 2000)),
    ])
    if (frame.isConnected) frame.contentWindow.print()
  } catch {
    message.value = 'Could not open the print dialog.'
  } finally {
    exporting.value = false
  }
}
</script>

<style scoped src="./insight-panel.css"></style>
<style scoped>
.report { margin-top: .8rem; }
.report h3, .report h4 { margin: .6rem 0; }
.summary { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: .5rem; }
.summary div { padding: .55rem; border: 1px solid var(--line); border-radius: .5rem; }
.summary dt, .favorites small { color: var(--sub); font-size: .85rem; }
.summary dd { margin: 0; font-size: 1.25rem; font-weight: 700; }
.months { display: grid; grid-template-columns: repeat(12, minmax(0,1fr)); gap: .2rem; padding: 0; list-style: none; }
.months li { display: grid; align-content: end; gap: .2rem; text-align: center; font-size: .7rem; }
.month-bar { background: var(--brand); border-radius: .2rem .2rem 0 0; }
.favorites { display: flex; flex-wrap: wrap; gap: .6rem; padding: 0; list-style: none; }
.favorites li { display: flex; align-items: center; gap: .5rem; flex: 1 1 180px; }
.favorites img { width: 42px; height: 63px; object-fit: cover; border-radius: .25rem; }
.favorites small { display: block; }
</style>
