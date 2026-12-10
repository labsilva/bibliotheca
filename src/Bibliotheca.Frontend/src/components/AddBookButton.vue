<template>
  <button class="add-book" type="button" title="Add book" aria-label="Add book" @click="$emit('click')">
    <font-awesome-icon icon="fa-solid fa-plus" aria-hidden="true" />
    <span>Add book</span>
  </button>
</template>

<script setup>
defineEmits(['click'])
</script>

<style scoped>
.add-book {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: .45rem;
  min-width: 44px;
  height: 44px;
  padding: 0 .75rem;
  border: 1px solid var(--brand);
  border-radius: 10px;
  background: #2759ba;
  color: #f0f5ff;
  font: inherit;
  font-weight: 650;
  white-space: nowrap;
}
.add-book:hover, .add-book:focus-visible { background: #3067cf; }
@media (max-width: 768px) {
  .add-book { padding: 0; }
  .add-book span { display: none; }
}
</style>
