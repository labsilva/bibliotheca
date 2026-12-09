<template>
  <label class="import-reading-status">
    Initial reading status
    <select v-model="status" :disabled="disabled">
      <option :value="null">Default</option>
      <option value="Unread">Unread</option>
      <option value="Reading">Reading</option>
      <option value="Read">Read</option>
    </select>
  </label>
</template>

<script setup>
defineProps({ disabled: Boolean })
const status = defineModel({ type: String, default: null })
</script>

<style scoped>
.import-reading-status {
  display: grid;
  gap: 0.35rem;
  margin-block: 0.75rem;
}
.import-reading-status select {
  color: var(--text);
  background: var(--panel);
  border: 1px solid var(--line);
  border-radius: 0.5rem;
  padding: 0.5rem;
}
</style>
