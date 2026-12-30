<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import { onMounted } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { XPageShell } from '~/components'

const { t } = useI18n()
const route = useRoute()
const router = useRouter()

onMounted(() => {
  void router.replace({
    path: '/maguire/resources',
    query: { ...route.query, tab: 'policies' },
  })
})
</script>

<template>
  <XPageShell>
    <div class="mg-page">
      <div class="mg-empty-hint">
        {{ t('maguire.datasources.title') }}
      </div>
    </div>
  </XPageShell>
</template>
