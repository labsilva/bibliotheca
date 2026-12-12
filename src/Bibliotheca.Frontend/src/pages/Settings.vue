<template>
  <div class="settings-page">
    <div class="settings-page__card">
      <header class="settings-page__header">
        <h1 class="settings-page__title">Settings</h1>
      </header>

      <div class="settings-page__layout" :class="{ 'has-category': selectedCategory }">
        <nav ref="categoryLinks" class="settings-page__navigation" aria-label="Settings categories">
          <RouterLink
            v-for="category in visibleCategories"
            :key="category.id"
            :to="{ path: route.path, query: { section: category.id } }"
            :aria-current="activeCategory === category.id ? 'page' : undefined"
            :data-category="category.id"
          >
            {{ category.label }}
          </RouterLink>
        </nav>

        <section class="settings-page__content" aria-labelledby="settings-category-heading">
          <RouterLink class="settings-page__back" :to="{ path: route.path }">
            <span aria-hidden="true">←</span> All settings
          </RouterLink>
          <h2 id="settings-category-heading" class="settings-page__category-title" ref="categoryHeading" tabindex="-1">
            {{ categories.find(category => category.id === activeCategory).label }}
          </h2>

          <template v-if="activeCategory === 'library'">
            <SettingsSection title="Library display">
              <template #icon>
                <AppIcon icon="shelf-books" />
              </template>

              <SettingsToggle
                v-model="libraryShowReadingBooks"
                label="Show Reading Books"
                description="Shows books in your library that are currently being read."
              />
              <SettingsNumber
                  v-model="libraryReadingBooksCount"
                  label="Reading books count"
                  description="How many books in this group should be displayed."
                  :min="4"
                  :max="32"
                  :step="1"
                  suffix=""
              />
              <SettingsToggle
                v-model="libraryShowUnreadBooks"
                label="Show Unread Books"
                description="Shows books in your library that are currently unread."
              />
              <SettingsNumber
                  v-model="libraryUnreadBooksCount"
                  label="Unread books count"
                  description="How many books in this group should be displayed."
                  :min="4"
                  :max="32"
                  :step="1"
                  suffix=""
              />
              <SettingsToggle
                v-model="libraryShowReadBooks"
                label="Show Read Books"
                description="Shows books in your library that are already read."
              />
              <SettingsNumber
                  v-model="libraryReadBooksCount"
                  label="Read books count"
                  description="How many books in this group should be displayed."
                  :min="4"
                  :max="32"
                  :step="1"
                  suffix=""
              />
              <SettingsToggle
                v-model="libraryShowShelves"
                label="Show Shelves"
                description="Shows all shelves in your library."
              />
            </SettingsSection>
          </template>

          <SettingsSection v-else-if="activeCategory === 'dashboard'" title="Dashboard panels">
            <SettingsToggle v-for="panel in dashboardPanels" :key="panel.key"
              v-model="store.library[panel.key]" :label="panel.title" :description="panel.description" />
          </SettingsSection>

          <template v-else-if="activeCategory === 'imports'">
            <SettingsSection
              id="isbn-upload"
              title="ISBN File Upload"
              subtitle="Upload a file with ISBNs in the first column.">
              <template #icon>
                <font-awesome-icon icon="fa-solid fa-upload" />
              </template>
              <FileUpload endpoint="/api/library/_upload" reading-status accept=".txt, .csv, .tsv" @queued="recordImport" />
            </SettingsSection>
            <SettingsSection id="isbn-imports" title="Import status" subtitle="Track your book imports and retry failures.">
              <ImportHistory consolidated />
            </SettingsSection>
          </template>

          <template v-else-if="activeCategory === 'metadata'">
            <SettingsSection title="Title search providers">
              <ExternalProviderSettings />
            </SettingsSection>
            <CatalogueRefreshSettings />
            <AuthorRefreshSettings />
          </template>

          <AuthorDuplicateSettings v-else-if="activeCategory === 'cleanup'" />

          <DatabaseBackups v-else-if="activeCategory === 'backup' && canInvite" />

          <BackendLogs v-else-if="activeCategory === 'logs' && canInvite" />

          <template v-else-if="activeCategory === 'users'">
            <UserDirectory />
            <SettingsSection v-if="canInvite" title="Invitations">
              <NeonButton @click="createNewInviteCode">
                <template #icon>
                  <font-awesome-icon icon="fa-solid fa-user-plus" />
                </template>
                New user
              </NeonButton>
              <p v-if="newInviteCode">Invite link <a :href="newInviteCode">{{ newInviteCode }}</a></p>
            </SettingsSection>
          </template>
        </section>
      </div>
    </div>
  </div>
</template>

<script setup>
import { computed, ref, onMounted, watch } from 'vue'
import { RouterLink, useRoute } from 'vue-router'
import { useSettingsStore } from '@/stores/settingsStore.js'
import SettingsSection from '@/components/settings/SettingsSection.vue'
import SettingsToggle from '@/components/settings/SettingsToggle.vue'
import SettingsNumber from '@/components/settings/SettingsNumber.vue'
import NeonButton from '@/components/settings/NeonButton.vue'
import AppIcon from '@/components/AppIcon.vue'
import { getApiBase } from '@/lib/getApiBase'
import { getInviteCode } from '@/composables/useInviteCodes'
import api from '@/lib/http.js'
import FileUpload from '@/components/FileUpload.vue'
import { recordImport } from '@/composables/useImportHistory'
import ImportHistory from '@/components/ImportHistory.vue'
import ExternalProviderSettings from '@/components/settings/ExternalProviderSettings.vue'
import CatalogueRefreshSettings from '@/components/settings/CatalogueRefreshSettings.vue'
import AuthorRefreshSettings from '@/components/settings/AuthorRefreshSettings.vue'
import AuthorDuplicateSettings from '@/components/settings/AuthorDuplicateSettings.vue'
import DatabaseBackups from '@/components/settings/DatabaseBackups.vue'
import BackendLogs from '@/components/settings/BackendLogs.vue'
import UserDirectory from '@/components/settings/UserDirectory.vue'

import { dashboardPanels } from '@/config/dashboardPanels.js'

const categories = [
  { id: 'library', label: 'Library' },
  { id: 'dashboard', label: 'Dashboard' },
  { id: 'imports', label: 'Imports' },
  { id: 'metadata', label: 'Metadata' },
  { id: 'cleanup', label: 'Data cleanup' },
  { id: 'backup', label: 'Backup & restore' },
  { id: 'users', label: 'Users' },
  { id: 'logs', label: 'Logs' },
]

const store = useSettingsStore()
const canInvite = ref(false)
const visibleCategories = computed(() => canInvite.value ? categories : categories.filter(category => !['backup', 'logs'].includes(category.id)))

onMounted(async () => {
  store.initialize()
  try {
    canInvite.value = (await api.get('/api/account/permissions')).data?.canInvite === true
  } catch {
    canInvite.value = false
  }
})

const { inviteCode, fetchInviteCode } = getInviteCode()
const newInviteCode = ref(null)
async function createNewInviteCode() {
  newInviteCode.value = await getNewInviteCode()
}

async function getNewInviteCode() {
  await fetchInviteCode()
  if (!inviteCode.value?.inviteCode) return null
  return getApiBase() + "/account/register#inviteCode=" + encodeURIComponent(inviteCode.value.inviteCode)
}

const route = useRoute()
const selectedCategory = computed(() => {
  if (route.hash === '#isbn-imports' || route.hash === '#isbn-upload') return 'imports'
  return visibleCategories.value.find(category => category.id === route.query.section)?.id
})
const activeCategory = computed(() => selectedCategory.value ?? 'library')
const categoryHeading = ref(null)
const categoryLinks = ref(null)
watch(selectedCategory, (category, previous) => {
  if (category) {
    categoryHeading.value?.focus()
  } else if (previous) {
    const link = categoryLinks.value?.querySelector(`[data-category="${previous}"]`)
    link?.focus()
  }
}, { flush: 'post' })

const libraryShowReadingBooks = computed({
  get: () => store.library.showReadingBooks,
  set: v => (store.library.showReadingBooks = v)
})

const libraryReadingBooksCount = computed({
  get: () => store.library.readingBooksCount,
  set: v => (store.library.readingBooksCount = v)
})

const libraryShowUnreadBooks = computed({
  get: () => store.library.showUnreadBooks,
  set: v => (store.library.showUnreadBooks = v)
})

const libraryUnreadBooksCount = computed({
  get: () => store.library.unreadBooksCount,
  set: v => (store.library.unreadBooksCount = v)
})

const libraryShowReadBooks = computed({
  get: () => store.library.showReadBooks,
  set: v => (store.library.showReadBooks = v)
})

const libraryReadBooksCount = computed({
  get: () => store.library.readBooksCount,
  set: v => (store.library.readBooksCount = v)
})

const libraryShowShelves = computed({
  get: () => store.library.showShelves,
  set: v => (store.library.showShelves = v)
})

</script>

<style scoped>
.settings-page {
  box-sizing: border-box;
  min-width: 0;
  min-height: 100%;
  padding: 24px;
  background: radial-gradient(circle at top, #020617 0, #02010a 45%, #000 100%);
}

.settings-page__card {
  box-sizing: border-box;
  min-width: 0;
  max-width: 1000px;
  margin: 0 auto;
  border-radius: 20px;
  border: 1px solid rgba(0, 229, 255, 0.25);
  background: radial-gradient(circle at top left, #020617 0, #020617 40%, #02010a 100%);
  box-shadow:
    0 0 40px rgba(0, 229, 255, 0.12),
    0 0 120px rgba(56, 189, 248, 0.08);
  padding: 16px 16px 20px;
  color: #e5f3ff;
}

.settings-page__header {
  padding: 8px 4px 8px 4px;
}

.settings-page__title {
  font-size: 22px;
  font-weight: 600;
}

.settings-page__layout {
  display: grid;
  grid-template-columns: minmax(160px, 205px) minmax(0, 1fr);
  gap: 20px;
  margin-top: 16px;
}

.settings-page__navigation {
  display: grid;
  align-content: start;
  gap: 6px;
}

.settings-page__navigation a,
.settings-page__back {
  border-radius: 10px;
  color: inherit;
  padding: 11px 14px;
  text-decoration: none;
}

.settings-page__navigation a:hover,
.settings-page__navigation a[aria-current="page"],
.settings-page__back:hover {
  background: rgba(56, 189, 248, 0.13);
}

.settings-page__navigation a[aria-current="page"] {
  box-shadow: inset 3px 0 var(--brand-glow, #38bdf8);
}

.settings-page__back {
  display: none;
}

.settings-page__content {
  min-width: 0;
  overflow-wrap: anywhere;
}

.settings-page__category-title {
  margin: 0 0 12px;
  font-size: 19px;
}

@media (max-width: 899px) {
  .settings-page { padding: 8px; }
  .settings-page__card { padding: 12px; }
  .settings-page__layout { display: block; }

  .settings-page__layout:not(.has-category) .settings-page__content,
  .settings-page__layout.has-category .settings-page__navigation {
    display: none;
  }

  .settings-page__layout:not(.has-category) .settings-page__navigation a[aria-current="page"] {
    box-shadow: none;
    background: transparent;
  }

  .settings-page__navigation a {
    display: flex;
    justify-content: space-between;
    align-items: center;
    min-height: 46px;
    border: 1px solid rgba(148, 163, 184, 0.2);
  }

  .settings-page__navigation a::after {
    content: '';
    width: 7px;
    height: 7px;
    border-top: 1px solid;
    border-right: 1px solid;
    transform: rotate(45deg);
  }

  .settings-page__back {
    display: inline-block;
    margin-bottom: 8px;
  }
}
</style>
