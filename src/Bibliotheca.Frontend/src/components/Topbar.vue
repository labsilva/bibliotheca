<template>
  <div class="topbar-wrap">
    <button class="menu-button" type="button" aria-label="Abrir menu" @click="$emit('toggle-sidebar')">
      <font-awesome-icon icon="fa-solid fa-bars" aria-hidden="true" />
    </button>
    <div class="topbar-center">
      <SearchBox />
    </div>
    <div class="actions">
      <AddBookButton @click="showAdd = true" />
      <div class="secondary-actions">
        <RouterLink class="settings-link" :to="{ name: 'settings' }" aria-label="Settings" title="Settings">
          <font-awesome-icon icon="fa-solid fa-gear" aria-hidden="true" />
        </RouterLink>
        <ProfileMenu />
      </div>
    </div>
  </div>

  <AddBookDialog v-model:open="showAdd" />
</template>

<script setup>
import { ref } from 'vue'
import SearchBox from './SearchBox.vue'
import AddBookButton from './AddBookButton.vue'
import AddBookDialog from './AddBookDialog.vue'
import ProfileMenu from './ProfileMenu.vue'

defineEmits(['toggle-sidebar'])
const showAdd = ref(false)
</script>

<style scoped>
.topbar-wrap, .actions, .secondary-actions {
  display: flex;
  align-items: center;
  gap: .65rem;
}
.topbar-wrap { position: relative; width: 100%; }
.topbar-center { flex: 1 1 auto; min-width: 0; }
.actions { flex: none; }
.secondary-actions { gap: .1rem; padding-inline-start: .45rem; border-inline-start: 1px solid var(--line); }
.menu-button, .settings-link {
  display: inline-grid;
  place-items: center;
  flex: none;
  box-sizing: border-box;
  width: 44px;
  height: 44px;
  padding: 0;
  border: 1px solid transparent;
  border-radius: 10px;
  color: var(--text);
  background: transparent;
  text-decoration: none;
}
.menu-button { border-color: var(--line); background: var(--panel); }
.menu-button:hover, .settings-link:hover { background: var(--brand-hover); color: var(--brand-glow); }
.settings-link.router-link-active { color: var(--brand-glow); }
@media (max-width: 768px) {
  .topbar-wrap, .actions { gap: .3rem; }
  .secondary-actions { padding-inline-start: .2rem; }
}
</style>
