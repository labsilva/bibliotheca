<script setup>
import { computed, onMounted, shallowRef } from 'vue'
import { faBookmark } from '@fortawesome/free-solid-svg-icons'

const props = defineProps({
  wishlist: { type: Object, required: true },
  bookId: Number,
  isbn: String,
  source: Object,
  iconOnly: Boolean,
})
const busy = shallowRef(false)
const actionError = shallowRef(false)
const entry = computed(() => props.wishlist.items.value.find(item =>
  (props.bookId && props.bookId === item.bookId) ||
  (props.isbn && props.isbn.replace(/[- ]/g, '') === item.isbn) ||
  (props.source && props.source.providerId === item.providerId && props.source.externalId === item.externalId),
))
const label = computed(() => props.wishlist.error.value
  ? 'Retry wishlist'
  : entry.value ? 'Remove from wishlist' : 'Add to wishlist')

onMounted(() => props.wishlist.load())

async function toggle() {
  if (busy.value) return
  if (!props.wishlist.loaded.value) {
    await props.wishlist.load()
    return
  }
  busy.value = true
  actionError.value = false
  try {
    if (entry.value) await props.wishlist.remove(entry.value.id)
    else if (props.source) {
      const { providerId, externalId } = props.source
      await props.wishlist.add({ providerId, externalId })
    } else await props.wishlist.add({ bookId: props.bookId })
  } catch {
    actionError.value = true
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="wishlist-toggle" :class="{ 'icon-only': iconOnly }">
    <button type="button" :disabled="busy || wishlist.loading.value"
            :aria-label="iconOnly ? (wishlist.error.value ? label : 'Wishlist') : undefined"
            :aria-pressed="iconOnly && !wishlist.error.value ? Boolean(entry) : undefined"
            :title="iconOnly ? label : undefined" @click.stop="toggle">
      <font-awesome-icon v-if="iconOnly" :icon="faBookmark" aria-hidden="true" />
      <template v-else>{{ label }}</template>
    </button>
    <p v-if="actionError || wishlist.error.value" role="alert">
      {{ wishlist.error.value || 'Could not update your wishlist. Try again.' }}
    </p>
  </div>
</template>

<style scoped>
button {
  min-height: 44px;
  padding: 6px 12px;
  border: 1px solid var(--line);
  border-radius: 8px;
  background: var(--panel);
  color: var(--text);
  cursor: pointer;
}
p { margin: 4px 0 0; }
.icon-only { position: relative; }
.icon-only button {
  display: grid;
  place-items: center;
  width: 44px;
  padding: 8px 10px;
  border: none;
  border-radius: 10px;
  background: rgb(255 255 255 / 10%);
  color: white;
  font-size: 18px;
}
.icon-only button:hover { background: rgb(255 255 255 / 15%); }
.icon-only button[aria-pressed="true"] {
  color: #ffe59d;
  background: rgb(255 229 157 / 18%);
  box-shadow: 0 0 12px rgb(255 229 157 / 50%);
}
.icon-only p {
  position: absolute;
  pointer-events: none;
  z-index: 1;
  inset-inline-end: 0;
  width: min(220px, 60vw);
  padding: 8px;
  border-radius: 8px;
  background: var(--panel);
  color: var(--text);
}
</style>
