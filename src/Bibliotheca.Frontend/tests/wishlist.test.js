import { afterEach, expect, it, vi } from 'vitest'
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import { shallowRef } from 'vue'
import Wishlist from '@/pages/Wishlist.vue'
import WishlistToggle from '@/components/WishlistToggle.vue'
import { useWishlist } from '@/composables/useWishlist.js'
import api from '@/lib/http.js'

const { addBookToShelf } = vi.hoisted(() => ({ addBookToShelf: vi.fn() }))
vi.mock('@/lib/http.js', () => ({ default: { get: vi.fn(), post: vi.fn(), delete: vi.fn() } }))
vi.mock('@/composables/useLibraries.js', () => ({
  useShelves: () => ({
    shelves: shallowRef([{ shelveId: 7, shelve: 'Fiction' }]),
    loading: shallowRef(false), error: shallowRef(null), refetch: vi.fn(), addBookToShelf,
  }),
}))
enableAutoUnmount(afterEach)

it('toggles the exact external edition from search', async () => {
  const source = { providerId: 'fixture', externalId: 'edition-2' }
  api.get.mockResolvedValueOnce({ data: [] })
  api.post.mockResolvedValueOnce({ data: { id: 21, ...source } })
  api.delete.mockResolvedValueOnce({})
  const wrapper = mount({
    components: { WishlistToggle },
    setup: () => ({ wishlist: useWishlist(), source }),
    template: '<WishlistToggle :wishlist="wishlist" :source="source" />',
  })
  await flushPromises()
  await wrapper.get('button').trigger('click')
  await flushPromises()
  expect(api.post).toHaveBeenCalledWith('/api/wishlist', source, expect.anything())
  expect(wrapper.get('button').text()).toBe('Remove from wishlist')
  await wrapper.get('button').trigger('click')
  await flushPromises()
  expect(api.delete).toHaveBeenCalledWith('/api/wishlist/21', expect.anything())
  expect(wrapper.get('button').text()).toBe('Add to wishlist')
})

it('adds catalogue and external books to the selected shelf and keeps them on the wishlist', async () => {
  api.get.mockResolvedValueOnce({ data: [
    { id: 1, bookId: 42, title: 'Matilda' },
    { id: 2, providerId: 'fixture', externalId: 'edition-2', title: 'External book', sourceUrl: 'https://example.invalid/book' },
  ] })
  api.post.mockResolvedValueOnce({ status: 202 })
  const wrapper = mount(Wishlist, { global: { stubs: ['RouterLink', 'font-awesome-icon', 'WishlistSharing'] } })
  const dialog = wrapper.get('dialog')
  dialog.element.showModal = vi.fn()
  dialog.element.close = () => dialog.element.dispatchEvent(new Event('close'))
  await flushPromises()

  for (const row of wrapper.findAll('.items li')) {
    await row.get('.collection-button').trigger('click')
    await dialog.get('select').setValue('7')
    await dialog.get('form').trigger('submit')
    await flushPromises()
  }

  expect(addBookToShelf).toHaveBeenCalledWith('Fiction', 42)
  expect(api.post).toHaveBeenCalledWith('/api/external-editions/import', {
    providerId: 'fixture', externalId: 'edition-2', shelfId: 7,
  })
  expect(wrapper.text()).toContain('Queued for import into your collection.')
  expect(wrapper.findAll('.items li')).toHaveLength(2)
  expect(api.delete).not.toHaveBeenCalled()
})

it('lights the bookmark only while the catalogue book is on the wishlist', async () => {
  api.get.mockResolvedValueOnce({ data: [] })
  api.post.mockResolvedValueOnce({ data: { id: 22, bookId: 42 } })
  api.delete.mockResolvedValueOnce({})
  const wrapper = mount({
    components: { WishlistToggle },
    setup: () => ({ wishlist: useWishlist() }),
    template: '<WishlistToggle :wishlist="wishlist" :book-id="42" icon-only />',
  }, { global: { stubs: ['font-awesome-icon'] } })
  await flushPromises()
  const button = wrapper.get('button[aria-label="Wishlist"]')
  expect(button.attributes('aria-pressed')).toBe('false')
  expect(button.attributes('title')).toBe('Add to wishlist')
  await button.trigger('click')
  await flushPromises()
  expect(button.attributes('aria-pressed')).toBe('true')
  expect(button.attributes('title')).toBe('Remove from wishlist')
  await button.trigger('click')
  await flushPromises()
  expect(button.attributes('aria-pressed')).toBe('false')
})
