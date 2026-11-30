<template>
  <div v-if="open" class="backdrop" @click.self="close">
    <div class="dialog" role="dialog" aria-labelledby="barcode-title">
      <header class="header">
        <h3 id="barcode-title">Scan barcode</h3>
        <button ref="closeButton" type="button" class="icon-btn" @click="close" aria-label="Close scanner">✕</button>
      </header>

      <div class="body">
        <BarcodeCamera @decoded="acceptIsbn" />
      </div>

      <footer class="footer">
        <button type="button" class="btn" @click="close">
          <font-awesome-icon icon="fa-solid fa-arrow-left" aria-hidden="true" />
          Enter ISBN manually
        </button>
      </footer>
    </div>
  </div>
</template>

<script setup>
import { ref, watch } from 'vue'
import BarcodeCamera from './BarcodeCamera.vue'

const props = defineProps({ open: Boolean })
const emit = defineEmits(['update:open', 'decoded'])
const closeButton = ref(null)
let accepted = false

function acceptIsbn(isbn) {
  if (!props.open || accepted) return
  accepted = true
  emit('decoded', isbn)
  close()
}

function close() {
  emit('update:open', false)
}

watch(() => props.open, (open) => {
  accepted = false
  if (open) closeButton.value?.focus()
}, { flush: 'post' })
</script>

<style scoped>
.backdrop {
  position: fixed; inset: 0; background: rgba(0,0,0,.6);
  display: grid; place-items: center; z-index: 9999;
  padding: 16px;
  box-sizing: border-box;
}
.dialog {
  width: min(92vw, 520px);
  background:var(--panel);
  border-radius: 14px;
  max-height: 100%;
  overflow: auto; box-shadow: 0 20px 50px rgba(0,0,0,.3);
  display: grid; grid-template-rows: auto 1fr auto;
}

.header, .footer {
  padding: 12px 16px; background: var(--panel); border-bottom: 1px solid var(--line);
  display: flex; align-items: center; justify-content: space-between; gap: 8px;
}
.header h3 { margin: 0; font-size: 1.05rem; }
.body { padding: 14px; }
.icon-btn { min-width: 44px; min-height: 44px; border:1px solid var(--line); background: var(--panel); color: var(--text); font-size: 18px; cursor: pointer; }
.btn { display: inline-flex; align-items: center; justify-content: center; gap: 8px; min-height: 44px; padding: 10px 14px; border-radius: 10px; border:1px solid var(--line); background: var(--panel); color: var(--text); cursor: pointer; }
.btn:hover { outline-color: var(--brand) }
</style>
