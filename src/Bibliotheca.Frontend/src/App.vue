<script setup>
import { onScopeDispose, shallowRef } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { authNavigationError } from './auth/guard'
import SessionStatus from './components/SessionStatus.vue'

const route = useRoute()
const router = useRouter()
const showInitialStatus = shallowRef(false)
const initialDelay = setTimeout(() => { showInitialStatus.value = true }, 200)
onScopeDispose(() => clearTimeout(initialDelay))

function retryNavigation() {
  const target = authNavigationError.value
  if (route.matched.length) return router.push(target)
  return router.replace(target)
}
</script>

<template>
  <SessionStatus v-if="authNavigationError"
                 title="Couldn't check your session"
                 message="Check your connection and try again."
                 :compact="route.matched.length > 0"
                 error>
    <button type="button" @click="retryNavigation">Try again</button>
  </SessionStatus>
  <SessionStatus v-else-if="!route.matched.length && showInitialStatus" title="Opening Bibliotheca" />
  <RouterView />
</template>
