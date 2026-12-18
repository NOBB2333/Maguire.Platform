<script setup lang="ts">
import { onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { platformApi } from '../api/client'
import type { ManagedRunSummary } from '../types/platform'

const runs = ref<ManagedRunSummary[]>([])
const sseEvents = ref<string[]>([])
const activeSseRunId = ref('')
const error = ref('')
let sseController: AbortController | null = null

const launchForm = reactive({
  spiderId: 'ecommerce-catalog',
  dataSourceId: '',
  baseUri: '',
  category: 'electronics',
  sealInput: true,
})

const planForm = reactive({
  planId: 'plan-ecom-hourly',
  spiderId: 'ecommerce-catalog',
  dataSourceId: '',
  baseUri: '',
  category: 'electronics',
  cronExpression: '0 * * * *',
  targetOperation: 'catalog.crawl',
  enabled: true,
})

function validateHttpBaseUri(raw: string): string | null {
  const trimmed = raw.trim()
  if (!trimmed) {
    return '请填写目标站点 Base URI（如 https://shop.example.com）'
  }
  try {
    const parsed = new URL(trimmed)
    if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') {
      return '目标站点 Base URI 必须使用 http:// 或 https:// 协议'
    }
  } catch {
    return '目标站点 Base URI 格式无效，请输入完整 URL（如 https://shop.example.com）'
  }
  return null
}

async function load() {
  error.value = ''
  try {
    const res = await platformApi.listRuns()
    runs.value = res.items
  } catch (e) {
    error.value = (e as Error).message
  }
}

async function launch() {
  error.value = ''
  const spiderId = launchForm.spiderId.trim()
  const dataSourceId = launchForm.dataSourceId.trim()
  const baseUri = launchForm.baseUri.trim()

  if (!spiderId) {
    error.value = '请填写 Spider ID'
    return
  }
  if (!dataSourceId) {
    error.value = '请填写已授权的数据源 ID (DataSource ID)'
    return
  }
  const uriError = validateHttpBaseUri(baseUri)
  if (uriError) {
    error.value = uriError
    return
  }

  try {
    await platformApi.launchRun({
      spiderId,
      solutionId: 'ecommerce',
      dataSourceId,
      sealInput: launchForm.sealInput,
      tasks: [
        {
          kind: 'Operation',
          targetName: 'catalog.crawl',
          sourceId: dataSourceId,
          input: {
            baseUri,
            category: launchForm.category.trim(),
            pageSize: 3,
          },
        },
      ],
    })
    await load()
  } catch (e) {
    error.value = (e as Error).message
  }
}

async function control(runId: string, action: 'pause' | 'resume' | 'cancel') {
  error.value = ''
  try {
    await platformApi.controlRun(runId, action)
    await load()
  } catch (e) {
    error.value = (e as Error).message
  }
}

async function createPlan() {
  error.value = ''
  const planId = planForm.planId.trim()
  const spiderId = planForm.spiderId.trim()
  const dataSourceId = planForm.dataSourceId.trim()
  const baseUri = planForm.baseUri.trim()
  const cronExpression = planForm.cronExpression.trim()
  const targetOperation = planForm.targetOperation.trim()

  if (!planId || !spiderId || !cronExpression || !targetOperation) {
    error.value = '请填写 Plan ID、Spider ID、Cron 表达式与目标 Operation'
    return
  }
  if (!dataSourceId) {
    error.value = '请填写已授权的数据源 ID (DataSource ID)'
    return
  }
  const uriError = validateHttpBaseUri(baseUri)
  if (uriError) {
    error.value = uriError
    return
  }

  try {
    await platformApi.createPlan({
      planId,
      spiderId,
      dataSourceId,
      cronExpression,
      targetOperation,
      input: {
        baseUri,
        category: planForm.category.trim(),
        pageSize: 3,
      },
      enabled: planForm.enabled,
    })
    await load()
  } catch (e) {
    error.value = (e as Error).message
  }
}

async function startSse(runId: string) {
  sseController?.abort()
  sseController = new AbortController()
  activeSseRunId.value = runId
  sseEvents.value = []
  try {
    await platformApi.streamRunEvents(
      runId,
      (ev) => {
        sseEvents.value.unshift(`[${ev.id ?? '-'}] ${ev.event}: ${ev.data}`)
        if (sseEvents.value.length > 40) {
          sseEvents.value.pop()
        }
      },
      sseController.signal,
    )
  } catch (e) {
    if (!sseController.signal.aborted) {
      error.value = (e as Error).message
    }
  }
}

onMounted(load)
onBeforeUnmount(() => sseController?.abort())
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>

    <div class="card">
      <h3 class="card-title">发起电商采集 Run</h3>
      <div class="form-row">
        <input v-model="launchForm.spiderId" placeholder="Spider ID" />
        <input v-model="launchForm.dataSourceId" placeholder="数据源 ID (必填，如 shop-primary)" />
        <input v-model="launchForm.baseUri" placeholder="目标站点 Base URI (如 https://shop.example.com)" style="min-width: 280px" />
        <input v-model="launchForm.category" placeholder="分类" style="width: 110px" />
        <label><input type="checkbox" v-model="launchForm.sealInput" /> Seal Input</label>
        <button class="btn btn-primary" @click="launch">启动采集</button>
      </div>
    </div>

    <div class="card">
      <div class="form-row" style="justify-content: space-between; margin-bottom: 10px">
        <h3 class="card-title" style="margin: 0">采集运行列表 (platform_run_registry + 实时进度)</h3>
        <button class="btn" @click="load">刷新</button>
      </div>
      <table class="data-table">
        <thead>
          <tr>
            <th>Run ID</th>
            <th>Spider</th>
            <th>状态</th>
            <th>发现 / 成功 / 死信</th>
            <th>完成率</th>
            <th>操作</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="r in runs" :key="r.binding.runId">
            <td><code>{{ r.binding.runId }}</code></td>
            <td>{{ r.binding.spiderId }} ({{ r.binding.spiderVersion }})</td>
            <td><span class="badge" :class="r.binding.state === 'Succeeded' ? 'badge-ok' : 'badge-warn'">{{ r.liveProgress?.state ?? r.binding.state }}</span></td>
            <td>
              {{ r.liveProgress?.discovered ?? '-' }} /
              {{ r.liveProgress?.succeeded ?? '-' }} /
              {{ r.liveProgress?.dead ?? '-' }}
            </td>
            <td>{{ r.liveProgress?.completionPercentage != null ? `${r.liveProgress.completionPercentage}%` : '未封口/未知' }}</td>
            <td class="form-row">
              <button class="btn" @click="control(r.binding.runId, 'pause')">暂停</button>
              <button class="btn" @click="control(r.binding.runId, 'resume')">恢复</button>
              <button class="btn btn-danger" @click="control(r.binding.runId, 'cancel')">取消</button>
              <button class="btn" @click="startSse(r.binding.runId)">SSE 事件流</button>
            </td>
          </tr>
          <tr v-if="!runs.length">
            <td colspan="6">暂无采集 Run</td>
          </tr>
        </tbody>
      </table>
    </div>

    <div class="card" v-if="activeSseRunId">
      <h3 class="card-title">SSE 实时事件流: Run {{ activeSseRunId }}</h3>
      <pre class="mono-box">{{ sseEvents.join('\n') || '等待事件中...' }}</pre>
    </div>

    <div class="card">
      <h3 class="card-title">创建定时采集 Plan (/api/platform/v1/plans)</h3>
      <div class="form-row">
        <input v-model="planForm.planId" placeholder="Plan ID" />
        <input v-model="planForm.spiderId" placeholder="Spider ID" />
        <input v-model="planForm.dataSourceId" placeholder="数据源 ID (必填，如 shop-primary)" />
        <input v-model="planForm.baseUri" placeholder="目标站点 Base URI (如 https://shop.example.com)" style="min-width: 280px" />
        <input v-model="planForm.category" placeholder="分类" style="width: 110px" />
        <input v-model="planForm.cronExpression" placeholder="Cron 表达式" />
        <input v-model="planForm.targetOperation" placeholder="Operation" />
        <label><input type="checkbox" v-model="planForm.enabled" /> 启用</label>
        <button class="btn btn-primary" @click="createPlan">创建 Plan</button>
      </div>
    </div>
  </div>
</template>
