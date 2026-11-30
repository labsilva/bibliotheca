<script setup>
import { computed, onMounted, shallowRef } from 'vue'

const props = defineProps({
  wishlist: { type: Object, required: true },
  bookId: Number,
  isbn: String,
  source: Object,
})
const busy = shallowRef(false)
const actionError = shallowRef(false)
const entry = computed(() => props.wishlist.items.value.find(item =>
  (props.bookId && props.bookId === item.bookId) ||
  (props.isbn && props.isbn.replace(/[- ]/g, '') === item.isbn) ||
  (props.source && props.source.providerId === item.providerId && props.source.externalId === item.externalId),
))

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
  <div class="wishlist-toggle">
    <button type="button" :disabled="busy || wishlist.loading.value" @click.stop="toggle">
      {{ wishlist.error.value ? 'Retry wishlist' : entry ? 'Remove from wishlist' : 'Add to wishlist' }}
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
</style>
