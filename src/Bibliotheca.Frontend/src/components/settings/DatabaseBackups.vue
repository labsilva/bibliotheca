<script setup>
import { onMounted, onScopeDispose, reactive, ref } from 'vue'
import api from '@/lib/http.js'
import SettingsSection from '@/components/settings/SettingsSection.vue'

const path = '/api/admin/backups'
const request = new AbortController()
const status = ref(null)
const busy = ref(false)
const error = ref('')
const notice = ref('')
const showRestore = ref(false)
const restoreDownload = 'curl -fSLo restore-database.sh https://raw.githubusercontent.com/labsilva/bibliotheca/development/tools/restore-database/restore-database.sh'
const settings = reactive({
  automatic: false,
  intervalMinutes: 1440,
  rotation: false,
  retainCount: 7,
})

onScopeDispose(() => request.abort())
onMounted(refresh)

async function refresh() {
  await run(async () => load(!status.value), 'Could not load database backups.')
}

async function load(resetForm) {
  const { data } = await api.get(path, { signal: request.signal })
  status.value = data
  if (resetForm) Object.assign(settings, data.settings)
}

async function run(action, fallback) {
  if (busy.value) return
  busy.value = true
  error.value = ''
  notice.value = ''
  try {
    await action()
  } catch (exception) {
    if (!request.signal.aborted) error.value = exception.response?.data?.title ?? fallback
  } finally {
    busy.value = false
  }
}

function saveSettings() {
  return run(async () => {
    await api.put(path + '/settings', settings, { signal: request.signal })
    await load(true)
    notice.value = 'Backup settings saved.'
  }, 'Could not save backup settings.')
}

function backUpNow() {
  return run(async () => {
    await api.post(path, null, { signal: request.signal })
    await load(false)
    notice.value = 'Database backup completed.'
  }, 'Could not complete the database backup.')
}

const dateFormat = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' })
const sizeFormat = new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 })
const size = bytes => bytes >= 1024 * 1024
  ? `${sizeFormat.format(bytes / (1024 * 1024))} MiB`
  : `${sizeFormat.format(bytes / 1024)} KiB`
</script>

<template>
  <SettingsSection title="Database backups" subtitle="Keep copies of the SQLite database on this server.">
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-if="notice" role="status">{{ notice }}</p>
    <p v-if="status?.lastError && !error" role="alert">{{ status.lastError }}</p>
    <p v-if="busy" role="status">Working…</p>

    <form v-if="status" @submit.prevent="saveSettings">
      <fieldset :disabled="busy">
        <label><input v-model="settings.automatic" type="checkbox" /> Automatic backups</label>
        <label>
          Interval (minutes)
          <input v-model.number="settings.intervalMinutes" type="number" min="1" max="525600" required />
        </label>
        <label><input v-model="settings.rotation" type="checkbox" /> Rotate completed backups</label>
        <label>
          Number of copies to keep when rotation is enabled
          <input v-model.number="settings.retainCount" type="number" min="1" max="1000" required />
        </label>
        <button type="submit">Save settings</button>
      </fieldset>
    </form>

    <p v-if="status?.nextBackupAtUtc">
      Next scheduled backup: {{ dateFormat.format(new Date(status.nextBackupAtUtc)) }}
    </p>
    <div class="actions">
      <button type="button" :disabled="busy" @click="backUpNow">Back up now</button>
      <button type="button" :disabled="busy" @click="refresh">Refresh list</button>
      <button type="button" :aria-expanded="showRestore" aria-controls="restore-instructions"
              @click="showRestore = !showRestore">Restore</button>
    </div>

    <div v-if="showRestore" id="restore-instructions">
      <h3>Restore a database backup</h3>
      <p>Run these commands on the Docker host, from the directory containing your Compose file.
        The API will stop during the restore. Docker runs Node for you.</p>
      <ol>
        <li>Download the restore script. <code>{{ restoreDownload }}</code></li>
        <li>List the available copies. <code>bash restore-database.sh --list</code></li>
        <li>Replace BACKUP_NAME with the filename, then follow the confirmation prompt.
          <code>bash restore-database.sh --backup BACKUP_NAME</code></li>
      </ol>
      <p>Use <code>--compose FILE</code> for a different Compose filename or
        <code>--backup-dir NAME</code> if your backups use a different subdirectory.</p>
    </div>

    <template v-if="status">
      <h3>Completed backups</h3>
      <p v-if="!status.backups.length">No backups yet.</p>
      <ul v-else>
        <li v-for="backup in status.backups" :key="backup.name">
          <time :datetime="backup.createdAtUtc">{{ dateFormat.format(new Date(backup.createdAtUtc)) }}</time>
          <span>{{ size(backup.sizeBytes) }}</span>
          <small>{{ backup.name }}</small>
        </li>
      </ul>
    </template>
  </SettingsSection>
</template>

<style scoped>
fieldset, ul {
  display: grid;
  gap: .75rem;
  padding: 0;
  border: 0;
}

label { display: flex; flex-wrap: wrap; align-items: center; gap: .5rem; }
input[type='number'] { width: 7rem; }
button { justify-self: start; }
.actions { display: flex; flex-wrap: wrap; gap: .5rem; margin-block: 1rem; }
li { display: flex; flex-wrap: wrap; gap: .25rem .75rem; }
small { flex-basis: 100%; overflow-wrap: anywhere; }
#restore-instructions li { display: list-item; margin-block: .5rem; }
#restore-instructions li code { display: block; overflow-wrap: anywhere; }
</style>
