<script setup lang="ts">
import { computed } from 'vue'

defineOptions({ name: 'JsonTreeNode' })

const props = withDefaults(
  defineProps<{
    label?: string
    value: unknown
    depth?: number
  }>(),
  {
    depth: 0,
  },
)

const isArray = computed(() => Array.isArray(props.value))
const isObject = computed(
  () => props.value !== null && typeof props.value === 'object' && !Array.isArray(props.value),
)
const isExpandable = computed(() => isArray.value || isObject.value)

const entries = computed<Array<{ key: string; value: unknown }>>(() => {
  if (isArray.value) {
    return (props.value as unknown[]).map((v, idx) => ({ key: String(idx), value: v }))
  }
  if (isObject.value) {
    return Object.entries(props.value as Record<string, unknown>).map(([k, v]) => ({ key: k, value: v }))
  }
  return []
})

const summaryLabel = computed(() => {
  if (isArray.value) return `[${entries.value.length}]`
  if (isObject.value) return `{${entries.value.length}}`
  return ''
})

const valueClass = computed(() => {
  if (props.value === null || props.value === undefined) return 'json-null'
  if (typeof props.value === 'string') return 'json-string'
  if (typeof props.value === 'number') return 'json-number'
  if (typeof props.value === 'boolean') return 'json-bool'
  return ''
})

const formattedLeaf = computed(() => {
  if (props.value === null) return 'null'
  if (props.value === undefined) return 'undefined'
  if (typeof props.value === 'string') return `"${props.value}"`
  return String(props.value)
})
</script>

<template>
  <div class="json-tree">
    <details v-if="isExpandable" :open="depth < 2">
      <summary>
        <span v-if="label !== undefined" class="json-key">{{ label }}: </span>
        <span class="muted-inline">{{ summaryLabel }}</span>
      </summary>
      <div v-if="entries.length === 0" class="json-leaf muted-inline">(空)</div>
      <JsonTreeNode
        v-for="item in entries"
        :key="item.key"
        :label="item.key"
        :value="item.value"
        :depth="depth + 1"
      />
    </details>
    <div v-else class="json-leaf">
      <span v-if="label !== undefined" class="json-key">{{ label }}: </span>
      <span :class="valueClass">{{ formattedLeaf }}</span>
    </div>
  </div>
</template>
