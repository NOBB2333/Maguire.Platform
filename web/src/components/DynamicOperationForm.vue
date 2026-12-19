<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type {
  AuthorizedDataSource,
  RuntimeSpiderOperation,
  RuntimeSpiderOperationsResponse,
  RuntimeSpiderVersion,
  SpiderCatalogItem,
  SpiderOperationFieldConstraint,
} from '../types/platform'
import { parseBatchJsonRows, parseStrictJsonObject } from '../utils/format'

export interface OperationDraftOutput {
  spiderId: string
  spiderVersion: string
  operationId: string
  dataSourceId: string
  mode: 'single' | 'batch'
  inputs: Array<Record<string, unknown>>
  businessKeys: Array<string | undefined>
  valid: boolean
  errors: string[]
}

const props = withDefaults(
  defineProps<{
    initialSpiderId?: string
    initialVersion?: string
    initialOperationId?: string
    initialDataSourceId?: string
    initialInput?: Record<string, unknown> | null
    allowBatch?: boolean
    requireDataSource?: boolean
  }>(),
  {
    allowBatch: true,
    requireDataSource: true,
  },
)

const emit = defineEmits<{
  change: [draft: OperationDraftOutput]
}>()

const workspace = useWorkspaceContext()

const catalogItems = ref<SpiderCatalogItem[]>([])
const legacyPackages = ref<RuntimeSpiderVersion[]>([])
const dataSources = ref<AuthorizedDataSource[]>([])
const opsResponse = ref<RuntimeSpiderOperationsResponse | null>(null)

const loadingCatalog = ref(false)
const loadingOps = ref(false)
const loadError = ref('')

const spiderId = ref(props.initialSpiderId ?? '')
const spiderVersion = ref(props.initialVersion ?? '')
const operationId = ref(props.initialOperationId ?? '')
const dataSourceId = ref(props.initialDataSourceId ?? '')
const inputMode = ref<'form' | 'json' | 'batch'>('json')
const singleBusinessKey = ref('')
const jsonText = ref(props.initialInput ? JSON.stringify(props.initialInput, null, 2) : '{}')
const batchText = ref('')
const fieldValues = reactive<Record<string, unknown>>({})

function getStringField(name: string): string {
  const val = fieldValues[name]
  if (val === undefined || val === null) return ''
  return typeof val === 'string' ? val : String(val)
}

function setStringField(name: string, val: string) {
  fieldValues[name] = val
}

function getBoolField(name: string): boolean {
  return Boolean(fieldValues[name])
}

function setBoolField(name: string, val: boolean) {
  fieldValues[name] = val
}

interface SpiderOption {
  spiderId: string
  label: string
  versions: Array<{ version: string; isDefault: boolean; state: string }>
}

const spiderOptions = computed<SpiderOption[]>(() => {
  if (catalogItems.value.length > 0) {
    return catalogItems.value.map((item) => ({
      spiderId: item.spiderId,
      label: item.displayName && item.displayName !== item.spiderId ? `${item.displayName} (${item.spiderId})` : item.spiderId,
      versions: item.versions.map((v) => ({
        version: v.version,
        isDefault: v.isDefaultActive,
        state: v.state,
      })),
    }))
  }

  const map = new Map<string, SpiderOption>()
  for (const pkg of legacyPackages.value) {
    const ids = pkg.spiderIds.length > 0 ? pkg.spiderIds : [pkg.packageId]
    for (const sid of ids) {
      const existing = map.get(sid) ?? { spiderId: sid, label: sid, versions: [] }
      if (!existing.versions.some((v) => v.version === pkg.version)) {
        existing.versions.push({ version: pkg.version, isDefault: pkg.isDefaultActive, state: pkg.state })
      }
      map.set(sid, existing)
    }
  }
  return Array.from(map.values()).sort((a, b) => a.spiderId.localeCompare(b.spiderId))
})

const availableVersions = computed(() => {
  const opt = spiderOptions.value.find((s) => s.spiderId === spiderId.value)
  return opt?.versions ?? []
})

const operations = computed<RuntimeSpiderOperation[]>(() => opsResponse.value?.operations ?? [])

const selectedOperation = computed<RuntimeSpiderOperation | null>(() =>
  operations.value.find((op) => op.operationId === operationId.value) ?? null,
)

function extractFieldConstraints(op: RuntimeSpiderOperation | null): SpiderOperationFieldConstraint[] {
  if (!op) return []
  if (Array.isArray(op.fields) && op.fields.length > 0) {
    return op.fields
  }
  const schema = op.inputSchema
  if (!schema || typeof schema !== 'object') return []
  const properties = schema.properties
  if (!properties || typeof properties !== 'object' || Array.isArray(properties)) return []
  const requiredSet = new Set<string>(
    Array.isArray(schema.required) ? schema.required.filter((r): r is string => typeof r === 'string') : [],
  )
  return Object.entries(properties as Record<string, unknown>).map(([name, rawSpec]) => {
    const spec = rawSpec && typeof rawSpec === 'object' ? (rawSpec as Record<string, unknown>) : {}
    const enumVals = Array.isArray(spec.enum)
      ? spec.enum.filter((v): v is string => typeof v === 'string' || typeof v === 'number').map(String)
      : undefined
    return {
      name,
      label: typeof spec.title === 'string' ? spec.title : name,
      type: typeof spec.type === 'string' ? spec.type : 'string',
      required: requiredSet.has(name),
      defaultValue: spec.default,
      enumValues: enumVals,
      description: typeof spec.description === 'string' ? spec.description : null,
      secret: /(secret|password|token|key)/i.test(name),
    }
  })
}

const fieldConstraints = computed<SpiderOperationFieldConstraint[]>(() =>
  extractFieldConstraints(selectedOperation.value),
)

const precheck = computed<{
  valid: boolean
  errors: string[]
  inputs: Array<Record<string, unknown>>
  businessKeys: Array<string | undefined>
}>(() => {
  const errors: string[] = []
  if (!spiderId.value.trim()) errors.push('请选择或输入 Spider ID')
  if (!operationId.value.trim()) errors.push('请选择或输入 Operation ID')
  if (props.requireDataSource && !dataSourceId.value.trim()) {
    errors.push('请选择已授权数据源 (DataSource)')
  }

  if (inputMode.value === 'batch') {
    const parsed = parseBatchJsonRows(batchText.value)
    errors.push(...parsed.errors)
    if (parsed.rows.length === 0 && parsed.errors.length === 0) {
      errors.push('批量输入不能为空')
    }
    const keys = parsed.rows.map((r) => {
      const candidate = r.businessKey ?? r.id ?? r.key
      return typeof candidate === 'string' && candidate.trim() ? candidate.trim() : undefined
    })
    return { valid: errors.length === 0, errors, inputs: parsed.rows, businessKeys: keys }
  }

  if (inputMode.value === 'form' && fieldConstraints.value.length > 0) {
    const obj: Record<string, unknown> = {}
    for (const f of fieldConstraints.value) {
      const raw = fieldValues[f.name]
      if (f.required && (raw === undefined || raw === null || raw === '')) {
        errors.push(`字段 ${f.label || f.name} 为必填项`)
      }
      if (raw === undefined || raw === '') continue
      if (f.type === 'integer' || f.type === 'number') {
        const num = Number(raw)
        if (!Number.isFinite(num)) {
          errors.push(`字段 ${f.label || f.name} 必须为数字`)
        } else {
          obj[f.name] = f.type === 'integer' ? Math.trunc(num) : num
        }
      } else if (f.type === 'boolean') {
        obj[f.name] = Boolean(raw)
      } else if (f.type === 'array' || f.type === 'object') {
        if (typeof raw === 'string') {
          try {
            obj[f.name] = JSON.parse(raw)
          } catch {
            errors.push(`字段 ${f.label || f.name} 不是有效 JSON`)
          }
        } else {
          obj[f.name] = raw
        }
      } else {
        obj[f.name] = raw
      }
    }
    return {
      valid: errors.length === 0,
      errors,
      inputs: [obj],
      businessKeys: [singleBusinessKey.value.trim() || undefined],
    }
  }

  const singleParsed = parseStrictJsonObject(jsonText.value)
  if (!singleParsed.ok) {
    errors.push(singleParsed.error ?? 'JSON 无效')
    return { valid: false, errors, inputs: [], businessKeys: [] }
  }
  return {
    valid: errors.length === 0,
    errors,
    inputs: [singleParsed.value as Record<string, unknown>],
    businessKeys: [singleBusinessKey.value.trim() || undefined],
  }
})

function emitDraft() {
  emit('change', {
    spiderId: spiderId.value.trim(),
    spiderVersion: spiderVersion.value.trim(),
    operationId: operationId.value.trim(),
    dataSourceId: dataSourceId.value.trim(),
    mode: inputMode.value === 'batch' ? 'batch' : 'single',
    inputs: precheck.value.inputs,
    businessKeys: precheck.value.businessKeys,
    valid: precheck.value.valid,
    errors: precheck.value.errors,
  })
}

async function loadCatalogAndDataSources() {
  const epoch = workspace.contextEpoch.value
  loadingCatalog.value = true
  loadError.value = ''
  try {
    const [dsRes] = await Promise.all([
      platformApi.listDataSources().catch(() => ({ items: [] as AuthorizedDataSource[] })),
      platformApi
        .getSpiderCatalog()
        .then((res) => {
          if (workspace.isCurrentEpoch(epoch)) {
            catalogItems.value = res.items
          }
        })
        .catch(async (err) => {
          if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(err)) return
          if (isEndpointUnavailableError(err)) {
            const legacy = await platformApi.listSpiders()
            if (workspace.isCurrentEpoch(epoch)) legacyPackages.value = legacy.items
          } else {
            loadError.value = (err as Error).message
          }
        }),
    ])
    if (!workspace.isCurrentEpoch(epoch)) return
    dataSources.value = dsRes.items
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loadingCatalog.value = false
    }
  }
}

async function loadOperations() {
  const sid = spiderId.value.trim()
  if (!sid) {
    opsResponse.value = null
    return
  }
  const epoch = workspace.contextEpoch.value
  loadingOps.value = true
  loadError.value = ''
  try {
    const res = await platformApi.getSpiderOperations(sid, spiderVersion.value.trim() || undefined)
    if (!workspace.isCurrentEpoch(epoch)) return
    opsResponse.value = res
    if (!operationId.value && res.operations.length > 0) {
      operationId.value = res.operations[0].operationId
    }
  } catch (err) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(err)) return
    opsResponse.value = null
    loadError.value = `无法读取 ${sid} 的 Operations：${(err as Error).message}`
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loadingOps.value = false
    }
  }
}

function syncFormDefaultsFromConstraints() {
  const constraints = fieldConstraints.value
  for (const key of Object.keys(fieldValues)) {
    delete fieldValues[key]
  }
  for (const f of constraints) {
    if (props.initialInput && props.initialInput[f.name] !== undefined) {
      const val = props.initialInput[f.name]
      fieldValues[f.name] = typeof val === 'object' && val !== null ? JSON.stringify(val) : val
    } else if (f.defaultValue !== undefined) {
      fieldValues[f.name] = f.defaultValue
    } else if (f.type === 'boolean') {
      fieldValues[f.name] = false
    } else {
      fieldValues[f.name] = ''
    }
  }
  if (constraints.length > 0 && inputMode.value !== 'batch') {
    inputMode.value = 'form'
  } else if (constraints.length === 0 && inputMode.value === 'form') {
    inputMode.value = 'json'
  }
}

function applyJsonSnapshot(obj: Record<string, unknown>, targetSpider?: string, targetVersion?: string, targetOp?: string, targetDs?: string) {
  if (targetSpider !== undefined) spiderId.value = targetSpider
  if (targetVersion !== undefined) spiderVersion.value = targetVersion
  if (targetOp !== undefined) operationId.value = targetOp
  if (targetDs !== undefined) dataSourceId.value = targetDs
  jsonText.value = JSON.stringify(obj, null, 2)
  inputMode.value = 'json'
  emitDraft()
}

function formatSingleJson() {
  const parsed = parseStrictJsonObject(jsonText.value)
  if (parsed.ok) {
    jsonText.value = JSON.stringify(parsed.value, null, 2)
  }
}

defineExpose({ applyJsonSnapshot, reload: loadCatalogAndDataSources })

watch(
  () => [props.initialSpiderId, props.initialVersion, props.initialOperationId, props.initialDataSourceId],
  ([sid, ver, op, ds]) => {
    if (sid) spiderId.value = sid
    if (ver) spiderVersion.value = ver
    if (op) operationId.value = op
    if (ds) dataSourceId.value = ds
  },
)

watch(
  () => props.initialInput,
  (next) => {
    if (next) {
      jsonText.value = JSON.stringify(next, null, 2)
      syncFormDefaultsFromConstraints()
    }
  },
)

watch([spiderId, spiderVersion], () => {
  void loadOperations()
})

watch(selectedOperation, () => {
  syncFormDefaultsFromConstraints()
})

watch(
  [spiderId, spiderVersion, operationId, dataSourceId, inputMode, jsonText, batchText, singleBusinessKey, fieldValues],
  emitDraft,
  { deep: true, immediate: true },
)

watch(() => workspace.contextEpoch.value, () => {
  void loadCatalogAndDataSources()
  void loadOperations()
})

void loadCatalogAndDataSources().then(() => {
  if (spiderId.value) {
    void loadOperations()
  }
})
</script>

<template>
  <div class="card-subtle" style="display: flex; flex-direction: column; gap: 12px">
    <div v-if="loadError" class="error-banner">{{ loadError }}</div>

    <div class="form-grid">
      <div class="form-field">
        <label for="dof-spider">Spider ID *</label>
        <input
          id="dof-spider"
          v-model="spiderId"
          list="dof-spider-options"
          placeholder="选择或输入逻辑 Spider ID"
        />
        <datalist id="dof-spider-options">
          <option v-for="opt in spiderOptions" :key="opt.spiderId" :value="opt.spiderId">
            {{ opt.label }}
          </option>
        </datalist>
      </div>

      <div class="form-field">
        <label for="dof-version">版本 (留空取默认激活版本)</label>
        <select v-if="availableVersions.length > 0" id="dof-version" v-model="spiderVersion">
          <option value="">默认激活版本</option>
          <option v-for="v in availableVersions" :key="v.version" :value="v.version">
            {{ v.version }} ({{ v.isDefault ? '默认' : v.state }})
          </option>
        </select>
        <input v-else id="dof-version" v-model="spiderVersion" placeholder="例如 1.0.0（可选）" />
      </div>

      <div class="form-field">
        <label for="dof-op">Operation ID *</label>
        <select v-if="operations.length > 0" id="dof-op" v-model="operationId">
          <option value="">请选择 Operation</option>
          <option v-for="op in operations" :key="op.operationId" :value="op.operationId">
            {{ op.operationId }} ({{ op.inputType }})
          </option>
        </select>
        <input
          v-else
          id="dof-op"
          v-model="operationId"
          :placeholder="loadingOps ? '读取 Operations 中…' : '输入已声明的 Operation ID'"
        />
      </div>

      <div class="form-field">
        <label for="dof-ds">授权数据源 (DataSource){{ requireDataSource ? ' *' : '' }}</label>
        <select v-if="dataSources.length > 0" id="dof-ds" v-model="dataSourceId">
          <option value="">{{ requireDataSource ? '请选择授权数据源' : '不绑定（可选）' }}</option>
          <option v-for="ds in dataSources" :key="ds.dataSourceId" :value="ds.dataSourceId">
            {{ ds.name }} ({{ ds.dataSourceId }})
          </option>
        </select>
        <input
          v-else
          id="dof-ds"
          v-model="dataSourceId"
          :placeholder="loadingCatalog ? '加载数据源中…' : '输入授权数据源 ID'"
        />
      </div>
    </div>

    <div v-if="selectedOperation" class="stat-inline">
      <span class="badge badge-info">输入类型: {{ selectedOperation.inputType }}</span>
      <span class="badge badge-neutral">输出类型: {{ selectedOperation.outputType }}</span>
      <span class="badge" :class="selectedOperation.isRetryable ? 'badge-ok' : 'badge-warn'">
        {{ selectedOperation.isRetryable ? '可重试' : '不可自动重试' }}
      </span>
      <span v-if="selectedOperation.description" class="muted-inline">{{ selectedOperation.description }}</span>
    </div>

    <div class="split-row">
      <div class="tabs-bar" style="border-bottom: none; padding-bottom: 0; margin-bottom: 0">
        <button
          v-if="fieldConstraints.length > 0"
          type="button"
          class="tab-btn"
          :class="{ active: inputMode === 'form' }"
          @click="inputMode = 'form'"
        >
          结构化表单 ({{ fieldConstraints.length }} 字段)
        </button>
        <button
          type="button"
          class="tab-btn"
          :class="{ active: inputMode === 'json' }"
          @click="inputMode = 'json'"
        >
          单条 JSON
        </button>
        <button
          v-if="allowBatch"
          type="button"
          class="tab-btn"
          :class="{ active: inputMode === 'batch' }"
          @click="inputMode = 'batch'"
        >
          批量 JSONL / 数组
        </button>
      </div>
      <button v-if="inputMode === 'json'" type="button" class="btn btn-sm" @click="formatSingleJson">
        格式化 JSON
      </button>
    </div>

    <div v-if="inputMode === 'form' && fieldConstraints.length > 0" class="form-grid">
      <div v-for="f in fieldConstraints" :key="f.name" class="form-field">
        <label :for="`dof-f-${f.name}`">
          {{ f.label || f.name }}
          <span v-if="f.required" style="color: #dc2626">*</span>
          <span class="muted-inline">({{ f.type }})</span>
        </label>
        <select
          v-if="f.enumValues?.length"
          :id="`dof-f-${f.name}`"
          :value="getStringField(f.name)"
          @change="setStringField(f.name, ($event.target as HTMLSelectElement).value)"
        >
          <option value="">请选择</option>
          <option v-for="ev in f.enumValues" :key="ev" :value="ev">{{ ev }}</option>
        </select>
        <label v-else-if="f.type === 'boolean'" style="display: flex; align-items: center; gap: 6px; padding-top: 6px">
          <input
            :id="`dof-f-${f.name}`"
            :checked="getBoolField(f.name)"
            type="checkbox"
            style="width: auto"
            @change="setBoolField(f.name, ($event.target as HTMLInputElement).checked)"
          />
          <span>{{ f.description || '启用' }}</span>
        </label>
        <textarea
          v-else-if="f.type === 'array' || f.type === 'object'"
          :id="`dof-f-${f.name}`"
          :value="getStringField(f.name)"
          rows="2"
          style="font-family: monospace"
          :placeholder="f.description || 'JSON 格式'"
          @input="setStringField(f.name, ($event.target as HTMLTextAreaElement).value)"
        />
        <input
          v-else
          :id="`dof-f-${f.name}`"
          :value="getStringField(f.name)"
          :type="f.secret ? 'password' : f.type === 'integer' || f.type === 'number' ? 'number' : 'text'"
          :placeholder="f.placeholder || f.description || ''"
          @input="setStringField(f.name, ($event.target as HTMLInputElement).value)"
        />
      </div>
    </div>

    <div v-else-if="inputMode === 'json'" class="form-field">
      <label for="dof-json">Operation 输入参数 JSON（按所选包元数据结构提交，由服务端最终校验）</label>
      <textarea
        id="dof-json"
        v-model="jsonText"
        rows="5"
        style="font-family: ui-monospace, SFMono-Regular, Menlo, monospace"
        placeholder='{"target":"..."}'
      />
    </div>

    <div v-else-if="inputMode === 'batch'" class="form-field">
      <label for="dof-batch">批量输入（JSON 数组或每行一个 JSON 对象 JSONL，预检通过后分批提交）</label>
      <textarea
        id="dof-batch"
        v-model="batchText"
        rows="6"
        style="font-family: ui-monospace, SFMono-Regular, Menlo, monospace"
        placeholder='{"businessKey":"item-1","target":"..."}\n{"businessKey":"item-2","target":"..."}'
      />
    </div>

    <div v-if="inputMode !== 'batch'" class="form-field" style="max-width: 320px">
      <label for="dof-bkey">Business Key（可选，便于 P06/P10 按业务键追踪）</label>
      <input id="dof-bkey" v-model="singleBusinessKey" placeholder="例如 item-20261219-001" />
    </div>

    <div v-if="!precheck.valid" class="notice-banner notice-warn" role="status">
      <strong>预检未通过：</strong>{{ precheck.errors.join('；') }}
    </div>
    <div v-else class="notice-banner notice-ok" role="status">
      <strong>预检通过：</strong>准备提交 {{ precheck.inputs.length }} 条输入
      <span v-if="opsResponse">（来源契约：{{ opsResponse.activePackageId }} @ {{ opsResponse.activeVersion }}）</span>
    </div>
  </div>
</template>
