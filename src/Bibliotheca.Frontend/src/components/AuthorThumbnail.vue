<script setup>
import { computed, ref, watch } from 'vue'
const props = defineProps({ name: { type: String, required: true }, url: { type: String, default: null }, initials: Boolean })
const failed = ref(false)
const initials = computed(() => {
  const words = props.name.trim().split(/\s+/)
  return [words[0], words.length > 1 ? words.at(-1) : ''].map(word => Array.from(word)[0] ?? '').join('').toUpperCase()
})
watch(() => props.url, () => { failed.value = false })
</script>
<template>
  <img v-if="url && !failed" class="thumbnail" :src="url" :alt="`Portrait of ${name}`"
    loading="lazy" referrerpolicy="no-referrer" @error="failed = true" />
  <span v-else class="thumbnail placeholder" role="img" aria-label="No author photo available">
    <span v-if="props.initials" aria-hidden="true">{{ initials }}</span>
    <font-awesome-icon v-else icon="fa-solid fa-feather-pointed" aria-hidden="true" />
  </span>
</template>
<style scoped>
.thumbnail { width: var(--author-thumbnail-size, 48px); height: var(--author-thumbnail-size, 48px); border-radius: 50%; object-fit: cover; display: block; }
.placeholder { display: grid; place-items: center; background: var(--panel); color: var(--sub); }
</style>
