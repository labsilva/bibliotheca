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
  gap: .35rem;
  min-width: 44px;
  height: 36px;
  padding: 0 .55rem;
  border: 1px solid var(--brand);
  border-radius: 10px;
  background: #2759ba;
  color: #f0f5ff;
  font: inherit;
  font-size: .875rem;
  font-weight: 650;
  white-space: nowrap;
}
.add-book:hover, .add-book:focus-visible { background: #3067cf; }
@media (max-width: 768px) {
  .add-book {
    box-sizing: border-box;
    height: 44px;
    padding: 0;
    border: 4px solid transparent;
    border-radius: 12px;
    background-clip: padding-box;
  }
  .add-book span { display: none; }
}
</style>
