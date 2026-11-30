import { afterEach, expect, it, vi } from 'vitest'
import { enableAutoUnmount, flushPromises, mount } from '@vue/test-utils'
import BarcodeScanModal from '@/components/BarcodeScanModal.vue'

const { decodeFromStream } = vi.hoisted(() => ({ decodeFromStream: vi.fn() }))
vi.mock('@zxing/browser', () => ({
  BrowserMultiFormatReader: class {
    decodeFromStream = decodeFromStream
  },
}))

enableAutoUnmount(afterEach)
afterEach(() => vi.unstubAllGlobals())

it('zooms the camera and closes once a valid book ISBN is detected', async () => {
  const track = {
    kind: 'video',
    stop: vi.fn(),
    getCapabilities: () => ({ zoom: { min: 1, max: 3, step: 0.1 } }),
    getSettings: () => ({ zoom: 1 }),
    applyConstraints: vi.fn().mockResolvedValue(),
  }
  const getUserMedia = vi.fn().mockResolvedValue({ getTracks: () => [track] })
  vi.stubGlobal('navigator', { mediaDevices: { getUserMedia, getSupportedConstraints: () => ({ zoom: true }) } })
  const controls = { stop: vi.fn() }
  decodeFromStream.mockResolvedValue(controls)

  const wrapper = mount(BarcodeScanModal, { props: { open: true } })
  await flushPromises()
  expect(getUserMedia).toHaveBeenCalledWith({
    audio: false,
    video: { facingMode: { ideal: 'environment' }, zoom: true },
  })
  expect(wrapper.get('video').attributes()).toHaveProperty('playsinline')
  expect(wrapper.find('.guide').exists()).toBe(true)
  await wrapper.get('input[type="range"]').setValue('2')
  expect(track.applyConstraints).toHaveBeenCalledWith({ advanced: [{ zoom: 2 }] })
  const viewfinder = wrapper.get('.viewfinder')
  await viewfinder.trigger('touchstart', { touches: [{ clientX: 0, clientY: 0 }, { clientX: 20, clientY: 0 }] })
  await viewfinder.trigger('touchmove', { touches: [{ clientX: 0, clientY: 0 }, { clientX: 30, clientY: 0 }] })
  expect(track.applyConstraints).toHaveBeenLastCalledWith({ advanced: [{ zoom: 3 }] })

  const decode = decodeFromStream.mock.lastCall[2]
  decode({ getText: () => '9780140328722' })
  expect(wrapper.emitted('decoded')).toBeUndefined()
  decode({ getText: () => '9780140328721' })
  decode({ getText: () => '9780140328721' })
  expect(wrapper.emitted('decoded')).toEqual([['9780140328721']])
  expect(wrapper.emitted('update:open')).toEqual([[false]])
  await wrapper.setProps({ open: false })
  expect(track.stop).toHaveBeenCalledOnce()
  expect(controls.stop).toHaveBeenCalledOnce()
})
