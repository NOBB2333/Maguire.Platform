<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { platformApi } from '../api/client'
import type { RuntimeMonitoringOverview } from '../types/platform'

const overview = ref<RuntimeMonitoringOverview | null>(null)
const loading = ref(false)
const error = ref('')

async function refresh() {
  loading.value = true
  error.value = ''
  try {
    overview.value = await platformApi.getMonitoringOverview()
  } catch (e) {
    error.value = (e as Error).message
  } finally {
    loading.value = false
  }
}

async function handleDrain(workerId: string) {
  error.value = ''
  try {
    await platformApi.drainWorker(workerId)
    await refresh()
  } catch (e) {
    error.value = (e as Error).message
  }
}

onMounted(refresh)
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>

    <div class="kpi-grid" v-if="overview">
      <div class="kpi-card">
        <div class="kpi-label">Runtime 产品 / 框架</div>
        <div class="kpi-value">{{ overview.capabilities.product ?? 'Maguire' }}</div>
      </div>
      <div class="kpi-card">
        <div class="kpi-label">存储与 Schema 版本</div>
        <div class="kpi-value">{{ overview.capabilities.storageProvider }} / V{{ overview.capabilities.schemaVersion }}</div>
      </div>
      <div class="kpi-card">
        <div class="kpi-label">在线 Worker 节点</div>
        <div class="kpi-value">{{ overview.workers.length }}</div>
      </div>
      <div class="kpi-card">
        <div class="kpi-label">集群分区租约</div>
        <div class="kpi-value">{{ overview.partitions.length }}</div>
      </div>
    </div>

    <div class="card">
      <div class="form-row" style="justify-content: space-between; margin-bottom: 10px">
        <h3 class="card-title" style="margin: 0">Worker 节点列表</h3>
        <button class="btn" :disabled="loading" @click="refresh">刷新总览</button>
      </div>
      <table class="data-table">
        <thead>
          <tr>
            <th>Worker ID</th>
            <th>Incarnation</th>
            <th>Zone</th>
            <th>状态</th>
            <th>Telemetry Seq</th>
            <th>操作</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="w in overview?.workers ?? []" :key="w.workerId">
            <td>{{ w.workerId }}</td>
            <td>{{ w.incarnation }}</td>
            <td>{{ w.zone ?? '-' }}</td>
            <td><span class="badge" :class="w.state === 'Active' ? 'badge-ok' : 'badge-warn'">{{ w.state }}</span></td>
            <td>{{ w.telemetrySequence }}</td>
            <td>
              <button class="btn" :disabled="w.state !== 'Active'" @click="handleDrain(w.workerId)">优雅排空</button>
            </td>
          </tr>
          <tr v-if="!overview?.workers?.length">
            <td colspan="6">暂无 Worker 注册记录</td>
          </tr>
        </tbody>
      </table>
    </div>

    <div class="card">
      <h3 class="card-title">分区租约与所有权 (/v1/partitions)</h3>
      <table class="data-table">
        <thead>
          <tr>
            <th>Partition</th>
            <th>Owner Worker</th>
            <th>Owner Epoch</th>
            <th>Phase</th>
            <th>Lease Expires</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="p in overview?.partitions ?? []" :key="p.partitionId">
            <td>{{ p.partitionId }}</td>
            <td>{{ p.ownerWorkerId }}</td>
            <td>{{ p.ownerEpoch }}</td>
            <td><span class="badge">{{ p.phase }}</span></td>
            <td>{{ p.leaseExpiresAtUtc }}</td>
          </tr>
          <tr v-if="!overview?.partitions?.length">
            <td colspan="5">暂无分区租约记录</td>
          </tr>
        </tbody>
      </table>
    </div>

    <div class="card" v-if="overview?.metricsPrometheusText">
      <h3 class="card-title">Prometheus /metrics 摘要</h3>
      <pre class="mono-box">{{ overview.metricsPrometheusText.slice(0, 3000) }}</pre>
    </div>
  </div>
</template>
