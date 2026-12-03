import { shallowRef } from 'vue'
import { getUser, login } from './oidc'

const PUBLIC_PATHS = new Set(['/oidc-callback', '/logout-callback', '/oidc-silent-renew', '/apple-icon-180.png'])

export const authNavigationError = shallowRef(null)

export function installAuthGuard(router) {
  let redirecting = false
  let navigation = 0
  router.beforeEach(async (to) => {
    const attempt = ++navigation
    authNavigationError.value = null
    // 1) Rotas públicas/directas
    if (to.meta?.public || PUBLIC_PATHS.has(to.path)) return true

    if(to.path.endsWith('.png') || 
       to.path.endsWith('.jpg') || 
       to.path.endsWith('.jpeg') || 
       to.path.endsWith('.ico') || 
       to.path.endsWith('.icon') || 
       to.path.endsWith('.svg') || 
       to.path.endsWith('.css'))
    {
      return true
    }

    // 2) Se vem com ?code=...&state=..., é o callback do OIDC (alguns IdP chamam a outras rotas)
    if (to.query && to.query.code && to.query.state) return true

    let user
    try {
      user = await getUser({ redirectOnExpiry: false })
    } catch {
      if (attempt === navigation) authNavigationError.value = to.fullPath
      return false
    }
    if (user && !user.expired) return true

    if (redirecting) return false
    redirecting = true
    try {
      await login(to.fullPath)
    } catch {
      if (attempt === navigation) authNavigationError.value = to.fullPath
    } finally {
      redirecting = false
    }
    return false
  })
}
