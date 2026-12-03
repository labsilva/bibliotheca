import axios from 'axios'
import { getApiBase } from '@/lib/getApiBase'
import { getAccessToken, recoverRejectedToken } from '@/auth/oidc'

const api = axios.create({ baseURL: '/api' })
const antiforgeryRequests = new Map()
const protectedPosts = new Set(['/api/wishlist', '/api/admin/backups'])

function getAntiforgeryToken(authorization) {
  if (!antiforgeryRequests.has(authorization)) {
    const request = api.get('/api/account/antiforgery', {
      withCredentials: true,
      headers: { Authorization: authorization },
    }).then(({ data }) => data.requestToken)
      .finally(() => antiforgeryRequests.delete(authorization))
    antiforgeryRequests.set(authorization, request)
  }
  return antiforgeryRequests.get(authorization)
}

api.interceptors.request.use(async config => {
  config.baseURL = getApiBase()

  // exemplo: lê o token de onde o guardas (localStorage, pinia, etc.)
  if (!config.headers.has('Authorization')) {
    const token = await getAccessToken()
    if (token) config.headers.set('Authorization', `Bearer ${token}`)
  }

  if (config.method === 'post' && protectedPosts.has(config.url) && config.headers.has('Authorization')) {
    config.withCredentials = true
    config.headers.set('RequestVerificationToken', await getAntiforgeryToken(config.headers.get('Authorization')))
  }

  return config
})

api.interceptors.response.use(undefined, async error => {
  if (error.response?.status === 401)
    await recoverRejectedToken(error.config?.headers?.get('Authorization'))
  throw error
})

export default api
