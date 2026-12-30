<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import { Icon } from '@iconify/vue'
import {
  XhEmptyStateDescription,
  XhEmptyStateIndicator,
  XhEmptyStateRoot,
  XhEmptyStateTitle,
  XhSpinner,
} from '@xihan-ui/vue'
import { useI18n } from 'vue-i18n'

/**
 * Maguire 通用面板卡片：提供紧凑标题栏、辅助操作区、加载遮罩与空态占位
 */
defineOptions({ name: 'MaguirePageCard' })

const props = withDefaults(defineProps<{
  title: string
  subtitle?: string
  icon?: string
  loading?: boolean
  empty?: boolean
  emptyText?: string
}>(), {
  subtitle: undefined,
  icon: undefined,
  loading: false,
  empty: false,
  emptyText: undefined,
})

const { t } = useI18n()
</script>

<template>
  <section class="mg-card">
    <header class="mg-card__header">
      <div class="mg-card__title-group">
        <Icon v-if="props.icon" :icon="props.icon" width="16" height="16" class="mg-card__icon" />
        <div class="mg-card__titles">
          <h3 class="mg-card__title">
            {{ props.title }}
          </h3>
          <p v-if="props.subtitle" class="mg-card__subtitle">
            {{ props.subtitle }}
          </p>
        </div>
      </div>
      <div v-if="$slots.extra" class="mg-card__extra">
        <slot name="extra" />
      </div>
    </header>

    <div class="mg-card__body xh-loading-stage" :class="{ 'is-loading': props.loading }">
      <div class="xh-loading-stage__veil">
        <XhSpinner />
      </div>
      <XhEmptyStateRoot v-if="props.empty && !props.loading" size="sm">
        <XhEmptyStateIndicator>
          <Icon icon="lucide:inbox" width="22" height="22" />
        </XhEmptyStateIndicator>
        <XhEmptyStateTitle>{{ t('common.no_data') }}</XhEmptyStateTitle>
        <XhEmptyStateDescription>{{ props.emptyText ?? t('maguire.common.empty_hint') }}</XhEmptyStateDescription>
      </XhEmptyStateRoot>
      <slot v-else />
    </div>
  </section>
</template>

<style scoped>
.mg-card {
  display: flex;
  flex-direction: column;
  min-inline-size: 0;
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
}

.mg-card__header {
  display: flex;
  flex-wrap: nowrap;
  gap: var(--xh-space-3);
  align-items: center;
  justify-content: space-between;
  padding: var(--xh-space-2) var(--xh-space-3);
  border-block-end: 1px solid var(--xh-border-subtle);
}

.mg-card__title-group {
  display: flex;
  flex: 1;
  gap: var(--xh-space-2);
  align-items: center;
  min-inline-size: 0;
}

.mg-card__icon {
  flex-shrink: 0;
  color: var(--xh-fg-brand);
}

.mg-card__titles {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  min-inline-size: 0;
}

.mg-card__title {
  margin: 0;
  font-size: var(--xh-font-size-sm);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-card__subtitle {
  margin: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-card__extra {
  display: flex;
  flex-shrink: 0;
  flex-wrap: nowrap;
  gap: var(--xh-space-2);
  align-items: center;
  white-space: nowrap;
}

.mg-card__body {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-3);
  min-inline-size: 0;
}

.mg-card :deep([data-scope='table'][data-part='root']),
.mg-card :deep(.xh-scope-table[data-part='root']) {
  max-block-size: none;
}
</style>
