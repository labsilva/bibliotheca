<script setup>
import { onMounted, shallowRef } from 'vue'
import { useRouter } from 'vue-router'
import { handleSigninCallback, login } from '@/auth/oidc'
import SessionStatus from '@/components/SessionStatus.vue'

const router = useRouter()
const failed = shallowRef(false)

onMounted(async () => {
  try {
    await router.replace(await handleSigninCallback())
  } catch {
    failed.value = true
  }
})

async function retry() {
  failed.value = false
  try {
    await login('/')
  } catch {
    failed.value = true
  }
}
</script>

<template>
  <SessionStatus v-if="failed"
                 title="Couldn't complete sign-in"
                 message="Try signing in again to continue to Bibliotheca."
                 error>
    <button type="button" @click="retry">Sign in again</button>
  </SessionStatus>
  <SessionStatus v-else title="Opening Bibliotheca" message="Finishing sign-in…" />
</template>
