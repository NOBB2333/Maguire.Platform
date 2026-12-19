<script setup lang="ts">
import type { Options } from 'highcharts'
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { isAbortLikeError, platformApi } from '../api/client'
import MetricChart from '../components/charts/MetricChart.vue'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type { EcommercePriceHistory, EcommerceProductSnapshot } from '../types/platform'
import { formatUtc } from '../utils/format'

const workspace = useWorkspaceContext()
const canViewRuns = computed(() => workspace.hasPermission('runs:read'))

const products = ref<EcommerceProductSnapshot[]>([])
const totalCount = ref(0)
const selectedSku = ref('')
const priceHistory = ref<EcommercePriceHistory[]>([])
const error = ref('')
const loading = ref(false)
const historyLoading = ref(false)

const filter = reactive({
  category: '',
  sku: '',
  minPrice: '' as string | number,
  maxPrice: '' as string | number,
  inStock: '' as '' | 'true' | 'false',
  page: 1,
  pageSize: 50,
})

const totalPages = computed(() => Math.max(1, Math.ceil(totalCount.value / filter.pageSize)))

const priceHistoryChartOptions = computed<Options>(() => {
  const ordered = [...priceHistory.value].sort(
    (a, b) => Date.parse(a.changedAtUtc) - Date.parse(b.changedAtUtc),
  )
  const currency = ordered[0]?.currency ?? ''
  return {
    xAxis: { type: 'datetime' },
    yAxis: { title: { text: currency ? `价格 (${currency})` : '价格' } },
    series: [
      {
        type: 'line',
        name: selectedSku.value ? `${selectedSku.value} 价格趋势` : '价格趋势',
        color: '#2563eb',
        data: ordered.map((h) => ({
          x: Date.parse(h.changedAtUtc),
          y: h.newPrice,
          custom: {
            detail: `Run ${h.runId} · ${formatUtc(h.changedAtUtc)}`,
            drilldown:
              canViewRuns.value && h.runId
                ? {
                    targetRouteName: 'run-detail',
                    params: { runId: h.runId },
                    sourceCard: 'ecommerce-price-history',
                    label: `${selectedSku.value} ${h.newPrice} ${h.currency}`,
                  }
                : undefined,
          },
        })),
      },
    ],
  }
})

async function load() {
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  try {
    const minPriceNum = filter.minPrice === '' ? undefined : Number(filter.minPrice)
    const maxPriceNum = filter.maxPrice === '' ? undefined : Number(filter.maxPrice)
    const inStockVal = filter.inStock === '' ? undefined : filter.inStock === 'true'
    const res = await platformApi.queryProducts({
      category: filter.category || undefined,
      sku: filter.sku || undefined,
      minPrice: minPriceNum !== undefined && !Number.isNaN(minPriceNum) ? minPriceNum : undefined,
      maxPrice: maxPriceNum !== undefined && !Number.isNaN(maxPriceNum) ? maxPriceNum : undefined,
      inStock: inStockVal,
      page: filter.page,
      pageSize: filter.pageSize,
    })
    if (!workspace.isCurrentEpoch(epoch)) return
    products.value = res.items
    totalCount.value = res.totalCount
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

async function search() {
  filter.page = 1
  await load()
}

async function goToPage(nextPage: number) {
  const clamped = Math.min(totalPages.value, Math.max(1, nextPage))
  if (clamped === filter.page) return
  filter.page = clamped
  await load()
}

async function onPageSizeChange() {
  filter.page = 1
  await load()
}

async function openHistory(sku: string) {
  error.value = ''
  selectedSku.value = sku
  historyLoading.value = true
  try {
    const res = await platformApi.getPriceHistory(sku)
    priceHistory.value = res.items
  } catch (e) {
    error.value = (e as Error).message
  } finally {
    historyLoading.value = false
  }
}

function formatPreviousPrice(entry: EcommercePriceHistory, index: number): string {
  if (entry.previousPrice !== null && entry.previousPrice !== undefined) {
    return String(entry.previousPrice)
  }
  return index === priceHistory.value.length - 1 ? '首次采集' : '历史补报 (乱序)'
}

async function exportFile(format: 'csv' | 'ndjson') {
  error.value = ''
  try {
    await platformApi.exportProducts(format, filter.category || undefined)
  } catch (e) {
    error.value = (e as Error).message
  }
}

watch(
  () => [workspace.contextEpoch.value, workspace.refreshTick.value],
  ([nextEpoch], [prevEpoch]) => {
    if (nextEpoch !== prevEpoch) {
      selectedSku.value = ''
      priceHistory.value = []
      filter.page = 1
    }
    void load()
  },
)

onMounted(load)
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>

    <div class="card">
      <div class="form-row" style="justify-content: space-between">
        <div class="form-row">
          <input v-model="filter.category" placeholder="按分类筛选" />
          <input v-model="filter.sku" placeholder="按 SKU 搜索" />
          <input v-model="filter.minPrice" type="number" step="0.01" placeholder="最低价" style="width: 100px" />
          <input v-model="filter.maxPrice" type="number" step="0.01" placeholder="最高价" style="width: 100px" />
          <select v-model="filter.inStock">
            <option value="">全部库存</option>
            <option value="true">有货</option>
            <option value="false">缺货</option>
          </select>
          <button class="btn btn-primary" :disabled="loading" @click="search">查询商品 ({{ totalCount }})</button>
        </div>
        <div class="form-row">
          <button class="btn" @click="exportFile('csv')">导出 CSV</button>
          <button class="btn" @click="exportFile('ndjson')">导出 NDJSON</button>
        </div>
      </div>
    </div>

    <div class="card">
      <h3 class="card-title">P14 · 电商商品快照示例 (Solutions:Ecommerce:Enabled = true)</h3>
      <vxe-table :data="products" border stripe size="small" :loading="loading">
        <vxe-column field="sku" title="SKU" width="130" sortable />
        <vxe-column field="title" title="商品标题" min-width="180" />
        <vxe-column field="category" title="分类" width="120" />
        <vxe-column field="price" title="价格" width="110" sortable />
        <vxe-column field="currency" title="币种" width="80" />
        <vxe-column field="inStock" title="库存" width="90">
          <template #default="{ row }">
            <span class="badge" :class="row.inStock ? 'badge-ok' : 'badge-err'">
              {{ row.inStock ? '有货' : '缺货' }}
            </span>
          </template>
        </vxe-column>
        <vxe-column field="revision" title="Rev" width="70" />
        <vxe-column field="specAssetSha256" title="规格资产 SHA-256" min-width="180">
          <template #default="{ row }">
            <code>{{ row.specAssetSha256 ? row.specAssetSha256.slice(0, 16) : '-' }}</code>
          </template>
        </vxe-column>
        <vxe-column field="collectedAtUtc" title="采集时间 (UTC)" width="190" />
        <vxe-column title="操作" width="120" fixed="right">
          <template #default="{ row }">
            <button class="btn btn-sm" @click="openHistory(row.sku)">价格历史</button>
          </template>
        </vxe-column>
      </vxe-table>

      <div class="form-row" style="justify-content: space-between; margin-top: 12px">
        <div class="form-row">
          <span>每页条数</span>
          <select v-model.number="filter.pageSize" @change="onPageSizeChange">
            <option :value="20">20</option>
            <option :value="50">50</option>
            <option :value="100">100</option>
            <option :value="200">200</option>
          </select>
        </div>
        <div class="form-row">
          <button class="btn" :disabled="loading || filter.page <= 1" @click="goToPage(filter.page - 1)">上一页</button>
          <span>第 {{ filter.page }} / {{ totalPages }} 页 · 共 {{ totalCount }} 条</span>
          <button class="btn" :disabled="loading || filter.page >= totalPages" @click="goToPage(filter.page + 1)">下一页</button>
        </div>
      </div>
    </div>

    <div v-if="selectedSku" class="card" style="display: flex; flex-direction: column; gap: 14px">
      <div class="split-row">
        <h3 class="card-title" style="margin: 0">SKU {{ selectedSku }} 价格变更历史 (ecommerce_price_history)</h3>
        <button type="button" class="btn btn-sm" @click="selectedSku = ''">关闭</button>
      </div>

      <MetricChart
        chart-type="line"
        :title="`SKU ${selectedSku} 历史价格趋势`"
        aria-label="电商商品价格历史折线图"
        :height="240"
        :state="historyLoading ? 'loading' : priceHistory.length > 0 ? undefined : 'empty'"
        :options="priceHistoryChartOptions"
        sampling-info="仅在电商示例启用时按需懒加载 · 点击数据点可跳转关联 Run (P04)"
      />

      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>变更前</th>
              <th>变更后</th>
              <th>币种</th>
              <th>Run ID</th>
              <th>Event ID</th>
              <th>变更时间</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="(h, idx) in priceHistory" :key="h.historyId">
              <td>{{ formatPreviousPrice(h, idx) }}</td>
              <td>{{ h.newPrice }}</td>
              <td>{{ h.currency }}</td>
              <td>
                <RouterLink
                  v-if="canViewRuns && h.runId"
                  class="link-btn"
                  :to="{ name: 'run-detail', params: { runId: h.runId } }"
                >
                  <code>{{ h.runId }}</code>
                </RouterLink>
                <code v-else>{{ h.runId }}</code>
              </td>
              <td><code>{{ h.eventId }}</code></td>
              <td>{{ formatUtc(h.changedAtUtc) }}</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>
  </div>
</template>
