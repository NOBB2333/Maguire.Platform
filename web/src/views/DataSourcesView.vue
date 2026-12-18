<script setup lang="ts">
import { onMounted, reactive, ref } from 'vue'
import { platformApi } from '../api/client'
import type { AuthorizedDataSource } from '../types/platform'

const props = defineProps<{ tenantId: string }>()
const items = ref<AuthorizedDataSource[]>([])
const error = ref('')
const saving = ref(false)

const form = reactive({
  dataSourceId: '',
  name: '',
  allowedDomainsText: '',
  maxConcurrency: 6,
  maxRequestsPerSecond: 120,
  protocolAuthorizationNote: '',
  secretRef: '',
  signingSecret: '',
})

async function load() {
  error.value = ''
  try {
    const res = await platformApi.listDataSources()
    items.value = res.items
  } catch (e) {
    error.value = (e as Error).message
  }
}

async function submit() {
  error.value = ''
  const dataSourceId = form.dataSourceId.trim()
  const name = form.name.trim()
  const allowedDomains = form.allowedDomainsText
    .split(',')
    .map((s) => s.trim())
    .filter(Boolean)
  const protocolAuthorizationNote = form.protocolAuthorizationNote.trim()
  const maxConcurrency = Number(form.maxConcurrency)
  const maxRequestsPerSecond = Number(form.maxRequestsPerSecond)

  if (!dataSourceId) {
    error.value = '请填写数据源 ID（如 shop-primary）'
    return
  }
  if (!name) {
    error.value = '请填写数据源名称'
    return
  }
  if (!allowedDomains.length) {
    error.value = '请填写至少一个允许域名（逗号分隔，如 shop.example.com）'
    return
  }
  if (!Number.isFinite(maxConcurrency) || maxConcurrency <= 0 || !Number.isFinite(maxRequestsPerSecond) || maxRequestsPerSecond <= 0) {
    error.value = '并发上限与 RPS 上限必须为大于 0 的数字'
    return
  }
  if (!protocolAuthorizationNote) {
    error.value = '请填写协议授权说明，确认合法采集授权范围'
    return
  }

  saving.value = true
  try {
    await platformApi.upsertDataSource({
      dataSourceId,
      tenantId: props.tenantId,
      name,
      allowedDomains,
      maxConcurrency,
      maxRequestsPerSecond,
      protocolAuthorizationNote,
      secretRef: form.secretRef.trim() || undefined,
      signingSecret: form.signingSecret.trim() || undefined,
    })
    form.signingSecret = ''
    await load()
  } catch (e) {
    error.value = (e as Error).message
  } finally {
    saving.value = false
  }
}

onMounted(load)
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>

    <div class="card">
      <h3 class="card-title">注册授权数据源与 Runtime 配额同步</h3>
      <div class="form-row">
        <input v-model="form.dataSourceId" placeholder="数据源 ID (如 shop-primary)" />
        <input v-model="form.name" placeholder="数据源名称 (如 官方商城 API)" />
        <input v-model="form.allowedDomainsText" placeholder="允许域名 (逗号分隔，如 shop.example.com)" style="min-width: 240px" />
        <input v-model.number="form.maxConcurrency" type="number" placeholder="并发上限" style="width: 110px" />
        <input v-model.number="form.maxRequestsPerSecond" type="number" placeholder="RPS 上限" style="width: 110px" />
        <input v-model="form.protocolAuthorizationNote" placeholder="协议授权说明 (必填，如 已获授权采集接口)" style="min-width: 240px" />
        <input v-model="form.secretRef" placeholder="密钥引用 (如 dsref-ecom-storefront)" style="min-width: 220px" />
        <input v-model="form.signingSecret" type="password" placeholder="签名密钥 (可选，加密入 Vault)" style="min-width: 220px" />
        <button class="btn btn-primary" :disabled="saving" @click="submit">保存并同步配额</button>
      </div>
    </div>

    <div class="card">
      <h3 class="card-title">已登记授权数据源 (platform_datasource)</h3>
      <table class="data-table">
        <thead>
          <tr>
            <th>ID</th>
            <th>租户</th>
            <th>名称</th>
            <th>允许域名</th>
            <th>并发 / RPS</th>
            <th>SecretRef</th>
            <th>Policy Rev</th>
            <th>授权说明</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="ds in items" :key="ds.dataSourceId">
            <td>{{ ds.dataSourceId }}</td>
            <td>{{ ds.tenantId }}</td>
            <td>{{ ds.name }}</td>
            <td>{{ ds.allowedDomains.join(', ') }}</td>
            <td>{{ ds.maxConcurrency }} / {{ ds.maxRequestsPerSecond }}</td>
            <td>
              <code>{{ ds.secretRef || '-' }}</code>
              <span class="badge" :class="ds.hasSigningSecret ? 'badge-ok' : 'badge-warn'" style="margin-left: 6px">
                {{ ds.hasSigningSecret ? '已配置密钥' : '未配置密钥' }}
              </span>
            </td>
            <td>v{{ ds.policyRevision }}</td>
            <td>{{ ds.protocolAuthorizationNote }}</td>
          </tr>
          <tr v-if="!items.length">
            <td colspan="8">暂无数据源配置</td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>
