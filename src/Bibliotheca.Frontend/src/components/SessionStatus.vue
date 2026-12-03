<script setup>
defineProps({
  title: { type: String, required: true },
  message: { type: String, default: '' },
  error: { type: Boolean, default: false },
  compact: { type: Boolean, default: false },
})
</script>

<template>
  <section class="session-status" :class="{ compact }" :role="error ? 'alert' : 'status'">
    <img v-if="!compact" src="/logo.png" width="56" height="56" alt="" />
    <h1 v-if="!compact">{{ title }}</h1>
    <strong v-else>{{ title }}</strong>
    <p v-if="message">{{ message }}</p>
    <slot />
  </section>
</template>

<style scoped>
.session-status {
  box-sizing: border-box;
  width: min(32rem, calc(100% - 2rem));
  margin: clamp(2rem, 16vh, 9rem) auto 1rem;
  padding: clamp(1rem, 4vw, 2rem);
  border: 1px solid var(--line);
  border-radius: var(--radius);
  background: var(--panel);
  color: var(--text);
  text-align: center;
}

.session-status.compact {
  width: min(48rem, calc(100% - 2rem));
  margin: 1rem auto;
  padding: 1rem;
}

h1 { margin-block: .75rem; font-size: 1.4rem; }
p { color: var(--sub); margin-block: .5rem; }
.session-status :deep(button) { margin-top: .5rem; padding: .5rem 1rem; }
</style>
