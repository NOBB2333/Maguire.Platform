<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import RuntimesPanel from '../../components/RuntimesPanel.vue'

defineOptions({ name: 'MaguireRuntimesView' })

const { t } = useI18n()
const loading = ref(false)
</script>

<template>
  <div class="mg-schema-shell">
    <MaguireContextBar
      class="shrink-0"
      :title="t('maguire.runtimes.title')"
      :show-range="false"
      :show-tenant="false"
      :loading="loading"
    />

    <div class="mg-schema-body">
      <RuntimesPanel v-model:loading="loading" />
    </div>
  </div>
</template>
