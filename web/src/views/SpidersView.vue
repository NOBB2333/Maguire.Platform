<script setup lang="ts">
import { onMounted, reactive, ref } from 'vue'
import { platformApi } from '../api/client'
import type { RuntimeSpiderOperationsResponse, RuntimeSpiderVersion } from '../types/platform'

const spiders = ref<RuntimeSpiderVersion[]>([])
const selectedOps = ref<RuntimeSpiderOperationsResponse | null>(null)
const error = ref('')

const deployForm = reactive({
  sourcePath: '',
  activate: true,
})

async function load() {
  error.value = ''
  try {
    const res = await platformApi.listSpiders()
    spiders.value = res.items
  } catch (e) {
    error.value = (e as Error).message
  }
}

async function deploy() {
  error.value = ''
  try {
    await platformApi.deploySpider({
      sourcePath: deployForm.sourcePath,
      activate: deployForm.activate,
    })
    deployForm.sourcePath = ''
    await load()
  } catch (e) {
    error.value = (e as Error).message
  }
}

async function inspectOps(spiderId: string) {
  error.value = ''
  try {
    selectedOps.value = await platformApi.getSpiderOperations(spiderId)
  } catch (e) {
    error.value = (e as Error).message
  }
}

async function controlVersion(spiderId: string, version: string, action: 'activate' | 'drain' | 'unload') {
  error.value = ''
  try {
    await platformApi.controlSpiderVersion(spiderId, version, action)
    await load()
  } catch (e) {
    error.value = (e as Error).message
  }
}

onMounted(load)
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>

    <div class="card">
      <h3 class="card-title">部署 .spider 制品包 (/api/platform/v1/spiders)</h3>
      <div class="form-row">
        <input v-model="deployForm.sourcePath" placeholder=".spider 包绝对路径或目录" style="min-width: 360px" />
        <label><input type="checkbox" v-model="deployForm.activate" /> 立即激活</label>
        <button class="btn btn-primary" @click="deploy">部署至 Runtime</button>
      </div>
    </div>

    <div class="card">
      <h3 class="card-title">已注册 Spider 版本</h3>
      <table class="data-table">
        <thead>
          <tr>
            <th>Package</th>
            <th>Version</th>
            <th>Spiders</th>
            <th>State</th>
            <th>Default</th>
            <th>Hash</th>
            <th>操作</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="s in spiders" :key="`${s.packageId}@${s.version}`">
            <td>{{ s.packageId }}</td>
            <td>{{ s.version }}</td>
            <td>{{ s.spiderIds.join(', ') }}</td>
            <td><span class="badge" :class="s.state === 'Active' ? 'badge-ok' : 'badge-warn'">{{ s.state }}</span></td>
            <td>{{ s.isDefaultActive ? '是' : '否' }}</td>
            <td><code>{{ s.contentHash.slice(0, 12) }}</code></td>
            <td class="form-row">
              <button class="btn" @click="inspectOps(s.spiderIds[0] || s.packageId)">能力</button>
              <button class="btn" @click="controlVersion(s.packageId, s.version, 'activate')">激活</button>
              <button class="btn" @click="controlVersion(s.packageId, s.version, 'drain')">排空</button>
              <button class="btn btn-danger" @click="controlVersion(s.packageId, s.version, 'unload')">卸载</button>
            </td>
          </tr>
          <tr v-if="!spiders.length">
            <td colspan="7">暂无已部署 Spider 版本</td>
          </tr>
        </tbody>
      </table>
    </div>

    <div class="card" v-if="selectedOps">
      <h3 class="card-title">公开 Operation 清单: {{ selectedOps.spiderId }} ({{ selectedOps.activeVersion }})</h3>
      <table class="data-table">
        <thead>
          <tr>
            <th>Operation</th>
            <th>Input</th>
            <th>Output</th>
            <th>Retryable</th>
            <th>描述</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="op in selectedOps.operations" :key="op.operationId">
            <td><code>{{ op.operationId }}</code></td>
            <td><code>{{ op.inputType }}</code></td>
            <td><code>{{ op.outputType }}</code></td>
            <td>{{ op.isRetryable ? '是' : '否' }}</td>
            <td>{{ op.description ?? '-' }}</td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>
