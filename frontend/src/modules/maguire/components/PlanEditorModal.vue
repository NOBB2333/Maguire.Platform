<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { JsonRecord } from '../composables/maguire-helpers'
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhFieldControl,
  XhFieldErrorText,
  XhFieldRoot,
  XhFormRoot,
  XhSwitch,
} from '@xihan-ui/vue'
import { computed, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { XEditModal, XFieldLabel, XInput, XJsonInput, XNumberInput, XSegmented, XSelect } from '~/components'
import { runWithToast, toast, useFieldErrors } from '~/composables'
import { mgPlans, mgSpiders } from '~/contracts'
import { jsonTextProblem } from '~/utils'
import {
  createRequestGuard,
  extractRecordList,
  pickString,
  pickStringArray,
} from '../composables/maguire-helpers'
import { useMaguireContext } from '../composables/useMaguireContext'
import { useSpiderDisplayNames } from '../composables/useSpiderDisplayNames'

export interface EditablePlanRecord {
  planId: string
  spiderId: string
  spiderVersion: string | null
  cronExpression: string | null
  intervalMs: number | null
  timeZoneId: string
  overlapPolicy: 'Forbid' | 'Allow' | 'Queue' | 'ReplaceCancelActive'
  misfirePolicy: 'Skip' | 'FireOnceCoalesced' | 'CatchUpBounded'
  enabled: boolean
  raw: JsonRecord
}

interface SpiderCatalogOption {
  spiderId: string
  versions: string[]
}

interface OperationOption {
  operationId: string
  description: string
}

/**
 * 共享调度计划编辑器：支持独立计划页与 Spider 详情页内嵌复用，动态加载真实 Operation 与版本策略
 */
defineOptions({ name: 'PlanEditorModal' })

const props = withDefaults(defineProps<{
  show: boolean
  plan?: EditablePlanRecord | null
  defaultSpiderId?: string
  defaultOperationId?: string
  defaultVersion?: string
}>(), {
  plan: null,
  defaultSpiderId: '',
  defaultOperationId: '',
  defaultVersion: '',
})

const emit = defineEmits<{
  'update:show': [value: boolean]
  'saved': []
}>()

const { t } = useI18n()
const ctx = useMaguireContext()
const spiderNames = useSpiderDisplayNames()
const spiderGuard = createRequestGuard()
const opGuard = createRequestGuard()

const FORM_ID = 'mg-shared-plan-editor-form'
const OVERLAP_VALUES = [
  'Forbid',
  'Allow',
  'Queue',
  'ReplaceCancelActive',
] as const
const MISFIRE_VALUES = [
  'Skip',
  'FireOnceCoalesced',
  'CatchUpBounded',
] as const

const submitting = ref(false)
const spidersLoading = ref(false)
const opsLoading = ref(false)
const spiderCatalog = ref<SpiderCatalogOption[]>([])
const operationList = ref<OperationOption[]>([])

const scheduleMode = ref<'cron' | 'interval'>('cron')
const versionStrategy = ref<'default' | 'pin'>('default')

const form = reactive({
  planId: '',
  spiderId: '',
  spiderVersion: '' as string,
  targetOperation: '',
  cronExpression: '0 */15 * * * *',
  intervalMs: 900_000 as number | null,
  timeZoneId: 'UTC',
  overlapPolicy: 'Forbid' as EditablePlanRecord['overlapPolicy'],
  misfirePolicy: 'Skip' as EditablePlanRecord['misfirePolicy'],
  maxCatchUpCount: 5 as number | null,
  sealInput: true,
  enabled: true,
  inputJson: '{}',
})

const isEditing = computed(() => Boolean(props.plan))
const canSave = computed(() => ctx.hasExplicitRuntime)

const scheduleModeOptions = computed(() => [
  {
    label: t('maguire.plans.schedule_cron'),
    value: 'cron' as const,
  },
  {
    label: t('maguire.plans.schedule_interval'),
    value: 'interval' as const,
  },
])

const versionStrategyOptions = computed(() => [
  {
    label: t('maguire.common.follow_default_version'),
    value: 'default' as const,
  },
  {
    label: t('maguire.common.pin_version'),
    value: 'pin' as const,
  },
])

const overlapOptions = OVERLAP_VALUES.map(value => ({ label: value, value }))
const misfireOptions = MISFIRE_VALUES.map(value => ({ label: value, value }))

const spiderOptions = computed(() => {
  const list = spiderCatalog.value.map(item => ({
    label: spiderNames.formatSpiderLabel(item.spiderId),
    value: item.spiderId,
  }))
  if (form.spiderId && !list.some(item => item.value === form.spiderId)) {
    list.unshift({
      label: spiderNames.formatSpiderLabel(form.spiderId),
      value: form.spiderId,
    })
  }
  return list
})

const versionOptions = computed(() => {
  const matched = spiderCatalog.value.find(item => item.spiderId === form.spiderId)
  const versions = matched?.versions ?? []
  const options = versions.map(ver => ({ label: ver, value: ver }))
  if (form.spiderVersion && !options.some(item => item.value === form.spiderVersion))
    options.unshift({ label: form.spiderVersion, value: form.spiderVersion })
  return options
})

const operationOptions = computed(() => operationList.value.map(op => ({
  label: op.description
    ? `${op.operationId} · ${op.description}`
    : op.operationId,
  value: op.operationId,
})))

const fieldErrors = useFieldErrors({
  validate: () => ({
    spiderId: form.spiderId.trim()
      ? ''
      : t('maguire.validation.required'),
    targetOperation: isEditing.value || form.targetOperation.trim()
      ? ''
      : t('maguire.plans.operation_required'),
    cronExpression: scheduleMode.value === 'cron' && !form.cronExpression.trim()
      ? t('maguire.validation.required')
      : '',
    intervalMs: scheduleMode.value === 'interval' && (!form.intervalMs || form.intervalMs <= 0)
      ? t('maguire.validation.required')
      : '',
    inputJson: isEditing.value
      ? ''
      : jsonTextProblem(t, form.inputJson),
  }),
})

/** 聚合宿主 `/v1/spiders` 返回的多版本包条目为逻辑 Spider 与版本列表 */
async function loadSpiders(): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    spiderCatalog.value = []
    return
  }
  const seq = spiderGuard.next()
  const targetCacheKey = spiderNames.currentCacheKey.value
  spidersLoading.value = true
  try {
    const resp = await mgSpiders.list({
      ...ctx.queryContext(),
    })
    if (!spiderGuard.isLatest(seq))
      return
    spiderNames.registerFromResponse(resp, targetCacheKey, resp.coverage === 'complete')
    const bySpider = new Map<string, Set<string>>()
    for (const entry of extractRecordList(resp.data, ['items', 'spiders', 'data'])) {
      const state = pickString(entry, ['state', 'status'], 'Active')
      if (state.toLowerCase() !== 'active')
        continue
      const version = pickString(entry, ['version', 'defaultVersion'], '')
      const ids = pickStringArray(entry, ['spiderIds'])
      if (ids.length > 0) {
        for (const spiderId of ids) {
          const set = bySpider.get(spiderId) ?? new Set<string>()
          if (version)
            set.add(version)
          bySpider.set(spiderId, set)
        }
      }
      else {
        const spiderId = pickString(entry, ['spiderId', 'id'], '')
        if (!spiderId)
          continue
        const set = bySpider.get(spiderId) ?? new Set<string>()
        if (version)
          set.add(version)
        for (const v of pickStringArray(entry, ['versions', 'availableVersions']))
          set.add(v)
        bySpider.set(spiderId, set)
      }
    }
    spiderCatalog.value = [
      ...bySpider.entries(),
    ]
      .sort(([a], [b]) => a.localeCompare(b))
      .map(([spiderId, versions]) => ({
        spiderId,
        versions: [...versions],
      }))
  }
  catch {
    if (!spiderGuard.isLatest(seq))
      return
    spiderCatalog.value = []
  }
  finally {
    if (spiderGuard.isLatest(seq))
      spidersLoading.value = false
  }
}

/** 按当前 Spider 与版本战略拉取真实 Operation 下拉项 */
async function loadOperations(spiderId: string, version: string | null): Promise<void> {
  const trimmed = spiderId.trim()
  if (!trimmed || !ctx.hasExplicitRuntime) {
    opGuard.invalidate()
    operationList.value = []
    return
  }
  const seq = opGuard.next()
  opsLoading.value = true
  try {
    const resp = await mgSpiders.operations({
      ...ctx.queryContext(),
      spiderId: trimmed,
      version,
    })
    if (!opGuard.isLatest(seq))
      return
    const nextOps = extractRecordList(resp.data, ['operations', 'items', 'data'])
      .map(op => ({
        operationId: pickString(op, ['operationId', 'name', 'id'], ''),
        description: pickString(op, ['description', 'summary'], ''),
      }))
      .filter(op => op.operationId !== '')
    operationList.value = nextOps
    // 若未手选或预设值不在新列表中，则自动回退到首个真实 Operation（绝不填充 'crawl' 或保留旧 Spider 的操作）
    if (props.defaultOperationId && nextOps.some(item => item.operationId === props.defaultOperationId) && !nextOps.some(item => item.operationId === form.targetOperation))
      form.targetOperation = props.defaultOperationId
    else if (nextOps.length > 0 && !nextOps.some(item => item.operationId === form.targetOperation))
      form.targetOperation = nextOps[0]!.operationId
    else if (nextOps.length === 0)
      form.targetOperation = ''
  }
  catch {
    if (!opGuard.isLatest(seq))
      return
    operationList.value = []
    form.targetOperation = ''
  }
  finally {
    if (opGuard.isLatest(seq))
      opsLoading.value = false
  }
}

/** 根据传入编辑记录或默认值初始化弹窗表单 */
function hydrateForm(): void {
  const editing = props.plan
  if (editing) {
    form.planId = editing.planId
    form.spiderId = editing.spiderId
    form.spiderVersion = editing.spiderVersion ?? ''
    versionStrategy.value = editing.spiderVersion
      ? 'pin'
      : 'default'
    form.targetOperation = pickString(editing.raw, ['targetOperation', 'operationName'], '')
    scheduleMode.value = editing.intervalMs && !editing.cronExpression
      ? 'interval'
      : 'cron'
    form.cronExpression = editing.cronExpression ?? ''
    form.intervalMs = editing.intervalMs ?? 900_000
    form.timeZoneId = editing.timeZoneId || 'UTC'
    form.overlapPolicy = editing.overlapPolicy
    form.misfirePolicy = editing.misfirePolicy
    form.maxCatchUpCount = 5
    form.sealInput = true
    form.enabled = editing.enabled
    form.inputJson = '{}'
  }
  else {
    form.planId = ''
    form.spiderId = props.defaultSpiderId
    const presetVer = props.defaultVersion.trim()
    form.spiderVersion = presetVer
    versionStrategy.value = presetVer
      ? 'pin'
      : 'default'
    form.targetOperation = props.defaultOperationId
    scheduleMode.value = 'cron'
    form.cronExpression = '0 */15 * * * *'
    form.intervalMs = 900_000
    form.timeZoneId = 'UTC'
    form.overlapPolicy = 'Forbid'
    form.misfirePolicy = 'Skip'
    form.maxCatchUpCount = 5
    form.sealInput = true
    form.enabled = true
    form.inputJson = '{}'
  }
  operationList.value = []
  fieldErrors.clear()
}

/** 切换 Spider 时清空旧操作选择并拉取真实操作列表 */
function onSpiderChange(val: string | number | Array<string | number> | null): void {
  form.spiderId = typeof val === 'string'
    ? val
    : ''
  form.spiderVersion = ''
  versionStrategy.value = 'default'
  form.targetOperation = ''
  void loadOperations(form.spiderId, null)
}

/** 切换版本锁定策略时同步刷新 Operation 列表 */
function onVersionStrategyChange(val: 'default' | 'pin'): void {
  versionStrategy.value = val
  if (val === 'default') {
    form.spiderVersion = ''
    void loadOperations(form.spiderId, null)
  }
  else {
    const firstVer = versionOptions.value[0]?.value ?? ''
    form.spiderVersion = firstVer
    void loadOperations(form.spiderId, firstVer || null)
  }
}

/** 切换具体锁定版本 */
function onPinnedVersionChange(val: string | number | Array<string | number> | null): void {
  form.spiderVersion = typeof val === 'string'
    ? val
    : ''
  void loadOperations(form.spiderId, form.spiderVersion || null)
}

/** 提交新建或更新计划 */
async function onSubmit(): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  if (opsLoading.value)
    return
  if (!fieldErrors.check())
    return

  submitting.value = true
  try {
    const editing = props.plan
    if (editing) {
      const patchPayload: Record<string, unknown> = {
        enabled: form.enabled,
        timeZoneId: form.timeZoneId.trim() || 'UTC',
        overlapPolicy: form.overlapPolicy,
        misfirePolicy: form.misfirePolicy,
      }
      if (scheduleMode.value === 'cron')
        patchPayload.cronExpression = form.cronExpression.trim()
      else
        patchPayload.intervalMs = Math.max(1000, Math.round(form.intervalMs ?? 900_000))

      await runWithToast('save', () => mgPlans.update({
        ...ctx.queryContext(),
        planId: editing.planId,
        payloadJson: JSON.stringify(patchPayload),
      }), () => {
        emit('update:show', false)
        emit('saved')
      })
      return
    }

    const createPayload: Record<string, unknown> = {
      spiderId: form.spiderId.trim(),
      spiderVersion: versionStrategy.value === 'pin' && form.spiderVersion.trim()
        ? form.spiderVersion.trim()
        : null,
      timeZoneId: form.timeZoneId.trim() || 'UTC',
      overlapPolicy: form.overlapPolicy,
      misfirePolicy: form.misfirePolicy,
      maxCatchUpCount: Math.max(0, Math.round(form.maxCatchUpCount ?? 5)),
      sealInput: form.sealInput,
      enabled: form.enabled,
      targetOperation: form.targetOperation.trim(),
      input: JSON.parse(form.inputJson) as unknown,
    }
    if (form.planId.trim())
      createPayload.planId = form.planId.trim()
    if (scheduleMode.value === 'cron')
      createPayload.cronExpression = form.cronExpression.trim()
    else
      createPayload.intervalMs = Math.max(1000, Math.round(form.intervalMs ?? 900_000))

    await runWithToast('save', () => mgPlans.create({
      ...ctx.queryContext(),
      payloadJson: JSON.stringify(createPayload),
    }), () => {
      emit('update:show', false)
      emit('saved')
    })
  }
  finally {
    submitting.value = false
  }
}

watch(() => props.show, (open) => {
  if (!open) {
    spiderGuard.invalidate()
    opGuard.invalidate()
    return
  }
  hydrateForm()
  void loadSpiders()
  if (form.spiderId) {
    void loadOperations(form.spiderId, versionStrategy.value === 'pin'
      ? (form.spiderVersion || null)
      : null)
  }
})
</script>

<template>
  <XEditModal
    :show="props.show"
    :title="isEditing ? t('maguire.plans.edit_title') : t('maguire.plans.create_title')"
    :loading="submitting"
    :save-disabled="!canSave || opsLoading"
    :form-id="FORM_ID"
    :width="700"
    @update:show="value => emit('update:show', value)"
  >
    <XhAlertRoot v-if="!canSave" tone="warning" variant="subtle" class="mg-plan-alert">
      <XhAlertIndicator>
        <Icon icon="lucide:triangle-alert" width="16" height="16" />
      </XhAlertIndicator>
      <XhAlertContent>
        <XhAlertDescription>{{ t('maguire.context.explicit_runtime_required') }}</XhAlertDescription>
      </XhAlertContent>
    </XhAlertRoot>

    <XhFormRoot :id="FORM_ID" class="xh-edit-form-grid" novalidate @submit="onSubmit">
      <XhFieldRoot v-if="!isEditing">
        <XFieldLabel :help="t('maguire.plans.plan_id_help')">
          {{ t('maguire.plans.plan_id') }}
        </XFieldLabel>
        <XhFieldControl>
          <XInput v-model:value="form.planId" clearable :maxlength="64" />
        </XhFieldControl>
      </XhFieldRoot>

      <XhFieldRoot :invalid="fieldErrors.invalid('spiderId')" required @focusout="fieldErrors.reveal('spiderId')">
        <XFieldLabel>{{ t('maguire.spiders.spider_id') }}</XFieldLabel>
        <XhFieldControl>
          <XSelect
            v-if="!isEditing && spiderOptions.length > 0"
            :value="form.spiderId"
            :options="spiderOptions"
            :loading="spidersLoading"
            :disabled="Boolean(props.defaultSpiderId)"
            @update:value="onSpiderChange"
          />
          <XInput
            v-else
            v-model:value="form.spiderId"
            :disabled="isEditing || Boolean(props.defaultSpiderId)"
            clearable
            @blur="() => loadOperations(form.spiderId, versionStrategy === 'pin' ? (form.spiderVersion || null) : null)"
          />
        </XhFieldControl>
        <XhFieldErrorText>{{ fieldErrors.error('spiderId') }}</XhFieldErrorText>
      </XhFieldRoot>

      <template v-if="!isEditing">
        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.plans.version_strategy') }}</XFieldLabel>
          <XhFieldControl>
            <XSegmented
              :value="versionStrategy"
              :options="versionStrategyOptions"
              @update:value="onVersionStrategyChange"
            />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot v-if="versionStrategy === 'pin'">
          <XFieldLabel>{{ t('maguire.spiders.version_label') }}</XFieldLabel>
          <XhFieldControl>
            <XSelect
              v-if="versionOptions.length > 0"
              :value="form.spiderVersion"
              :options="versionOptions"
              @update:value="onPinnedVersionChange"
            />
            <XInput
              v-else
              v-model:value="form.spiderVersion"
              clearable
              @blur="() => loadOperations(form.spiderId, form.spiderVersion || null)"
            />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot
          :class="{ 'xh-span-2': versionStrategy === 'default' }"
          :invalid="fieldErrors.invalid('targetOperation')"
          required
          @focusout="fieldErrors.reveal('targetOperation')"
        >
          <XFieldLabel>{{ t('maguire.plans.target_operation') }}</XFieldLabel>
          <XhFieldControl>
            <XSelect
              v-if="operationOptions.length > 0"
              v-model:value="form.targetOperation"
              :options="operationOptions"
              :loading="opsLoading"
              :placeholder="t('maguire.runs.operation_placeholder')"
            />
            <XInput
              v-else
              v-model:value="form.targetOperation"
              clearable
              :placeholder="t('maguire.runs.operations_empty')"
            />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('targetOperation') }}</XhFieldErrorText>
        </XhFieldRoot>
      </template>

      <XhFieldRoot>
        <XFieldLabel>{{ t('maguire.plans.schedule_mode') }}</XFieldLabel>
        <XhFieldControl>
          <XSegmented v-model:value="scheduleMode" :options="scheduleModeOptions" />
        </XhFieldControl>
      </XhFieldRoot>

      <XhFieldRoot
        v-if="scheduleMode === 'cron'"
        :invalid="fieldErrors.invalid('cronExpression')"
        required
        @focusout="fieldErrors.reveal('cronExpression')"
      >
        <XFieldLabel :help="t('maguire.plans.cron_help')">
          {{ t('maguire.plans.cron_expr') }}
        </XFieldLabel>
        <XhFieldControl>
          <XInput v-model:value="form.cronExpression" clearable />
        </XhFieldControl>
        <XhFieldErrorText>{{ fieldErrors.error('cronExpression') }}</XhFieldErrorText>
      </XhFieldRoot>

      <XhFieldRoot
        v-else
        :invalid="fieldErrors.invalid('intervalMs')"
        required
        @focusout="fieldErrors.reveal('intervalMs')"
      >
        <XFieldLabel>{{ t('maguire.plans.interval_ms') }}</XFieldLabel>
        <XhFieldControl>
          <XNumberInput v-model:value="form.intervalMs" :min="1000" :precision="0" />
        </XhFieldControl>
        <XhFieldErrorText>{{ fieldErrors.error('intervalMs') }}</XhFieldErrorText>
      </XhFieldRoot>

      <XhFieldRoot>
        <XFieldLabel>{{ t('maguire.plans.timezone') }}</XFieldLabel>
        <XhFieldControl>
          <XInput v-model:value="form.timeZoneId" clearable />
        </XhFieldControl>
      </XhFieldRoot>

      <XhFieldRoot>
        <XFieldLabel>{{ t('maguire.plans.overlap_policy') }}</XFieldLabel>
        <XhFieldControl>
          <XSelect v-model:value="form.overlapPolicy" :options="overlapOptions" />
        </XhFieldControl>
      </XhFieldRoot>

      <XhFieldRoot>
        <XFieldLabel>{{ t('maguire.plans.misfire_policy') }}</XFieldLabel>
        <XhFieldControl>
          <XSelect v-model:value="form.misfirePolicy" :options="misfireOptions" />
        </XhFieldControl>
      </XhFieldRoot>

      <XhFieldRoot v-if="!isEditing && form.misfirePolicy === 'CatchUpBounded'">
        <XFieldLabel>{{ t('maguire.plans.max_catch_up') }}</XFieldLabel>
        <XhFieldControl>
          <XNumberInput v-model:value="form.maxCatchUpCount" :min="0" :max="100" :precision="0" />
        </XhFieldControl>
      </XhFieldRoot>

      <XhFieldRoot v-if="!isEditing" class="xh-span-2" :invalid="fieldErrors.invalid('inputJson')" required @focusout="fieldErrors.reveal('inputJson')">
        <XFieldLabel>{{ t('maguire.plans.input_json') }}</XFieldLabel>
        <XhFieldControl>
          <XJsonInput v-model:value="form.inputJson" />
        </XhFieldControl>
        <XhFieldErrorText>{{ fieldErrors.error('inputJson') }}</XhFieldErrorText>
      </XhFieldRoot>

      <XhFieldRoot v-if="!isEditing">
        <XFieldLabel>{{ t('maguire.plans.seal_input') }}</XFieldLabel>
        <XhFieldControl>
          <XhSwitch v-model:checked="form.sealInput" />
        </XhFieldControl>
      </XhFieldRoot>

      <XhFieldRoot>
        <XFieldLabel>{{ t('maguire.common.enabled') }}</XFieldLabel>
        <XhFieldControl>
          <XhSwitch v-model:checked="form.enabled" />
        </XhFieldControl>
      </XhFieldRoot>
    </XhFormRoot>
  </XEditModal>
</template>

<style scoped>
.mg-plan-alert {
  margin-block-end: var(--xh-space-3);
}
</style>
