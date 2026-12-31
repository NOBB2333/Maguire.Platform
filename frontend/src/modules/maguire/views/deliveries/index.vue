<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import DeliveriesPanel from '../../components/DeliveriesPanel.vue'
import MaguireContextBar from '../../components/MaguireContextBar.vue'

defineOptions({ name: 'MaguireDeliveriesView' })

const { t } = useI18n()
const loading = ref(false)
const coverage = ref<string | null>(null)
</script>

<template>
  <div class="mg-schema-shell">
    <MaguireContextBar
      class="shrink-0"
      :title="t('maguire.deliveries.title')"
      :coverage="coverage"
      :show-range="false"
      :loading="loading"
    />

    <div class="mg-schema-body">
      <DeliveriesPanel v-model:loading="loading" v-model:coverage="coverage" />
    </div>
  </div>
</template>
