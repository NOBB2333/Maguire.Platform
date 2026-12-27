<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhButton,
  XhButtonLabel,
  XhButtonPrefix,
} from '@xihan-ui/vue'
import { computed, nextTick, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import { XPageShell } from '~/components'
import { useAuthStore } from '~/stores'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import PlanListPanel from '../../components/PlanListPanel.vue'
import { useMaguireContext } from '../../composables/useMaguireContext'

const { t } = useI18n()
const route = useRoute()
const ctx = useMaguireContext()
const auth = useAuthStore()

const canManage = computed(() => auth.can('maguire.mg-plans.manage'))
const loading = ref(false)
const coverage = ref<string | null>(null)
const panelRef = ref<InstanceType<typeof PlanListPanel> | null>(null)

const deepLinkSpiderId = computed(() => typeof route.query.spiderId === 'string'
  ? route.query.spiderId
  : null)

/** 触发共享面板内的新建计划弹窗 */
function openCreatePlan(): void {
  panelRef.value?.openCreate()
}

onMounted(async () => {
  // 支持跨页深链 ?spiderId=...&operationId=...&action=create
  const qRuntime = typeof route.query.runtimeCode === 'string'
    ? route.query.runtimeCode
    : null
  if (qRuntime && qRuntime !== ctx.runtimeCode)
    ctx.setRuntimeCode(qRuntime)
  const qTenant = typeof route.query.targetTenantId === 'string'
    ? route.query.targetTenantId
    : null
  if (qTenant)
    ctx.setTargetTenantId(qTenant)

  if (route.query.action === 'create' && canManage.value) {
    const qSpiderId = typeof route.query.spiderId === 'string'
      ? route.query.spiderId
      : undefined
    const qOperationId = typeof route.query.operationId === 'string'
      ? route.query.operationId
      : undefined
    await nextTick()
    if (ctx.hasExplicitRuntime)
      panelRef.value?.openCreate(qSpiderId, qOperationId)
  }
})
</script>

<template>
  <XPageShell>
    <template #header>
      <MaguireContextBar
        :title="t('maguire.plans.title')"
        :coverage="coverage"
        :show-range="false"
        :loading="loading"
      >
        <template #actions>
          <XhButton
            v-if="canManage"
            size="sm"
            variant="solid"
            :disabled="!ctx.hasExplicitRuntime"
            @click="openCreatePlan"
          >
            <XhButtonPrefix>
              <Icon icon="lucide:plus" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonLabel>{{ t('maguire.plans.create_btn') }}</XhButtonLabel>
          </XhButton>
        </template>
      </MaguireContextBar>
    </template>

    <div class="mg-page">
      <XhAlertRoot v-if="canManage && !ctx.hasExplicitRuntime" tone="warning" variant="subtle">
        <XhAlertIndicator>
          <Icon icon="lucide:triangle-alert" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>{{ t('maguire.context.explicit_runtime_required') }}</XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <MaguirePageCard
        icon="lucide:calendar-clock"
        :title="t('maguire.plans.list_title')"
        :subtitle="t('maguire.plans.list_desc')"
        :loading="loading"
      >
        <PlanListPanel
          ref="panelRef"
          :spider-id="deepLinkSpiderId"
          @update:coverage="value => coverage = value"
          @update:loading="value => loading = value"
        />
      </MaguirePageCard>
    </div>
  </XPageShell>
</template>

<style scoped>
.mg-page {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-4);
  padding: var(--xh-space-4);
}
</style>
