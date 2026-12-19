<script setup lang="ts">
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type {
  OperationReceipt,
  PackagePreviewResult,
  PackageRegistryItem,
  PackageUploadResult,
  RuntimeSpiderOperationsResponse,
} from '../types/platform'
import { formatBytes, formatUtc, stateBadgeClass } from '../utils/format'

const route = useRoute()
const workspace = useWorkspaceContext()

const packages = ref<PackageRegistryItem[]>([])
const loading = ref(false)
const error = ref('')
const receipt = ref<OperationReceipt<unknown> | null>(null)
const selectedOps = ref<RuntimeSpiderOperationsResponse | null>(null)
const legacyNotice = ref('')
const spiderFilter = ref(typeof route.query.spiderId === 'string' ? route.query.spiderId : '')

// Local .spider upload state
const selectedFile = ref<File | null>(null)
const preview = ref<PackagePreviewResult | null>(null)
const previewing = ref(false)
const uploading = ref(false)
const uploadActivate = ref(false)
const uploadNotice = ref('')

// Server-path install state (preserved)
const deployForm = reactive({
  sourcePath: '',
  activate: false,
})
const deployingPath = ref(false)

// Action confirmation dialog
const pendingAction = ref<{
  packageId: string
  version: string
  action: 'activate' | 'drain' | 'unload'
} | null>(null)

const canDeploy = computed(() => workspace.hasPermission('spiders:deploy'))

const filteredPackages = computed(() => {
  const kw = spiderFilter.value.trim().toLowerCase()
  if (!kw) return packages.value
  return packages.value.filter(
    (p) =>
      p.packageId.toLowerCase().includes(kw) ||
      p.spiderIds.some((s) => s.toLowerCase().includes(kw)),
  )
})

async function load() {
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  legacyNotice.value = ''
  try {
    const res = await platformApi.listPackages()
    if (!workspace.isCurrentEpoch(epoch)) return
    packages.value = res.items
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    if (isEndpointUnavailableError(e)) {
      try {
        const legacy = await platformApi.listSpiders()
        if (!workspace.isCurrentEpoch(epoch)) return
        packages.value = legacy.items.map((item) => ({ ...item }))
        legacyNotice.value = '当前 Host 未提供 /packages 扩展接口，暂不展示各 Worker 实际加载状态矩阵。'
      } catch (inner) {
        if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(inner)) return
        error.value = (inner as Error).message
      }
    } else {
      error.value = (e as Error).message
    }
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

async function onFileSelected(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0] ?? null
  selectedFile.value = file
  preview.value = null
  uploadNotice.value = ''
  error.value = ''
  if (!file) return
  if (!file.name.toLowerCase().endsWith('.spider')) {
    error.value = '仅支持上传 .spider 制品包文件。'
    selectedFile.value = null
    return
  }

  previewing.value = true
  try {
    preview.value = await platformApi.previewPackageUpload(file)
  } catch (e) {
    if (!isAbortLikeError(e)) {
      error.value = isEndpointUnavailableError(e)
        ? '当前平台或 Host 未提供 F06 /packages/preview 接口；若与 Host 共享存储目录，可使用下方受控路径安装。'
        : `包预览失败：${(e as Error).message}`
    }
  } finally {
    previewing.value = false
  }
}

async function uploadSelectedFile() {
  if (!selectedFile.value) return
  error.value = ''
  uploadNotice.value = ''
  receipt.value = null
  uploading.value = true
  try {
    const res: OperationReceipt<PackageUploadResult> = await platformApi.uploadPackageWithReceipt(
      selectedFile.value,
      {
        activate: uploadActivate.value,
        tenantId: workspace.tenantId.value || undefined,
      },
    )
    receipt.value = res
    if (res.state === 'pending_confirmation') {
      uploadNotice.value = `上传请求超时，请勿盲目重发。请先刷新列表核对 packageId=${preview.value?.packageId ?? '?'}、contentHash=${preview.value?.contentHash?.slice(0, 12) ?? '?'} 是否已登记。`
      return
    }
    const installed = res.data
    uploadNotice.value = installed
      ? `已完成安装：${installed.packageId} @ ${installed.version}（Hash ${installed.contentHash.slice(0, 12)}）。如需设为默认版本请手动点击「激活」。`
      : '上传请求已返回。'
    selectedFile.value = null
    preview.value = null
    await load()
  } catch (e) {
    if (!isAbortLikeError(e)) {
      if (isEndpointUnavailableError(e)) {
        error.value = 'Host 未启用流式收包能力（F06 package-uploads），且未确认共享目录路径。安装未执行。'
      } else {
        error.value = `包上传失败：${(e as Error).message}`
      }
    }
  } finally {
    uploading.value = false
  }
}

async function deployByPath() {
  if (!deployForm.sourcePath.trim()) {
    error.value = '请输入受控服务端路径。'
    return
  }
  error.value = ''
  receipt.value = null
  deployingPath.value = true
  try {
    await platformApi.deploySpider({
      sourcePath: deployForm.sourcePath.trim(),
      activate: deployForm.activate,
      tenantId: workspace.tenantId.value || undefined,
    })
    deployForm.sourcePath = ''
    await load()
  } catch (e) {
    if (!isAbortLikeError(e)) {
      error.value = `受控路径安装失败：${(e as Error).message}`
    }
  } finally {
    deployingPath.value = false
  }
}

async function inspectOps(spiderId: string, version?: string) {
  error.value = ''
  try {
    selectedOps.value = await platformApi.getSpiderOperations(spiderId, version)
  } catch (e) {
    if (!isAbortLikeError(e)) {
      error.value = (e as Error).message
    }
  }
}

function requestControl(packageId: string, version: string, action: 'activate' | 'drain' | 'unload') {
  pendingAction.value = { packageId, version, action }
}

async function confirmControl() {
  const target = pendingAction.value
  if (!target) return
  pendingAction.value = null
  error.value = ''
  receipt.value = null
  try {
    const res = await platformApi.controlSpiderVersionWithReceipt(
      target.packageId,
      target.version,
      target.action,
    )
    receipt.value = res
    if (res.state !== 'pending_confirmation') {
      await load()
    }
  } catch (e) {
    if (!isAbortLikeError(e)) {
      error.value = (e as Error).message
    }
  }
}

function actionLabel(action: 'activate' | 'drain' | 'unload'): string {
  switch (action) {
    case 'activate':
      return '激活设为默认版本'
    case 'drain':
      return '排空'
    case 'unload':
      return '卸载'
  }
}

function summarizeWorkerLoad(pkg: PackageRegistryItem): string {
  if (pkg.loadedCount != null) {
    return `${pkg.loadedCount} / ${pkg.expectedWorkerCount ?? '?'}`
  }
  const list = pkg.workerStatuses
  if (!list || list.length === 0) return '未上报'
  const loaded = list.filter((w) => w.loadState === 'Loaded').length
  return `${loaded} / ${list.length}`
}

watch(() => [workspace.contextEpoch.value, workspace.refreshTick.value], load)
onMounted(load)
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>

    <div
      v-if="receipt"
      class="notice-banner"
      :class="receipt.state === 'pending_confirmation' ? 'notice-warn' : 'notice-info'"
    >
      <strong>{{ receipt.state === 'pending_confirmation' ? '待确认' : receipt.state === 'accepted' ? '已受理' : '已完成' }}：</strong>
      {{ receipt.message }}
      <span class="muted-inline">({{ formatUtc(receipt.observedAtUtc) }})</span>
    </div>

    <div v-if="uploadNotice" class="notice-banner notice-info">{{ uploadNotice }}</div>
    <div v-if="legacyNotice" class="notice-banner notice-warn">{{ legacyNotice }}</div>

    <div v-if="!workspace.capabilities.value.supportsPackageUpload" class="notice-banner notice-warn">
      当前 Host 能力探测未发现流式收包能力（<code>F06 package-uploads</code>）。若平台与 Host 未共享磁盘路径，请先升级 Host 或由运维同步安装目录；网页不会自动向多台独立磁盘节点复制包文件。
    </div>

    <!-- Local .spider upload & preview -->
    <div v-if="canDeploy" class="card" style="display: flex; flex-direction: column; gap: 12px">
      <div class="split-row">
        <div>
          <h3 class="card-title" style="margin: 0">P03 · 本地 .spider 包上传与预览</h3>
          <p class="muted-note">默认仅安装不自动激活；安装、默认激活与各 Worker 实际加载状态分列展示。</p>
        </div>
        <label class="stat-inline">
          <input v-model="uploadActivate" type="checkbox" />
          安装时立即激活（默认关闭，建议先核对再手动激活）
        </label>
      </div>

      <div class="drop-zone">
        <div class="form-row">
          <input type="file" accept=".spider" aria-label="选择 .spider 文件" @change="onFileSelected" />
          <span v-if="selectedFile" class="muted-inline">
            {{ selectedFile.name }} ({{ formatBytes(selectedFile.size) }})
          </span>
        </div>
        <button
          type="button"
          class="btn btn-primary"
          :disabled="!selectedFile || previewing || uploading"
          @click="uploadSelectedFile"
        >
          {{ uploading ? '上传安装中…' : '上传并安装' }}
        </button>
      </div>

      <div v-if="previewing" class="muted-note">正在解析包清单与摘要…</div>
      <div v-if="preview" class="card-subtle">
        <div class="kpi-grid">
          <div>
            <div class="kpi-label">Package ID</div>
            <div><code>{{ preview.packageId }}</code></div>
          </div>
          <div>
            <div class="kpi-label">Version</div>
            <div><code>{{ preview.version }}</code></div>
          </div>
          <div>
            <div class="kpi-label">Content Hash</div>
            <div><code>{{ preview.contentHash.slice(0, 18) }}…</code></div>
          </div>
          <div>
            <div class="kpi-label">包含 Spider</div>
            <div>{{ preview.spiderIds.join(', ') || '-' }}</div>
          </div>
        </div>
        <div v-if="preview.alreadyInstalled" class="notice-banner notice-warn" style="margin-top: 8px">
          提示：当前运行域已存在相同包版本或摘要，请核对后操作。
        </div>
        <ul v-if="preview.warnings?.length" class="muted-note" style="margin-top: 8px">
          <li v-for="(w, i) in preview.warnings" :key="i">{{ w }}</li>
        </ul>
      </div>
    </div>

    <!-- Controlled server-path install (preserved) -->
    <div v-if="canDeploy" class="card">
      <h3 class="card-title">受控服务端路径安装（共享存储目录模式）</h3>
      <div class="form-row">
        <input
          v-model="deployForm.sourcePath"
          placeholder="Host 可访问的 .spider 包绝对路径"
          style="min-width: 360px"
        />
        <label class="stat-inline"><input v-model="deployForm.activate" type="checkbox" /> 立即激活</label>
        <button type="button" class="btn" :disabled="deployingPath" @click="deployByPath">
          {{ deployingPath ? '安装中…' : '按路径安装' }}
        </button>
      </div>
    </div>

    <!-- Registered Packages & Per-Worker Load Status -->
    <div class="card">
      <div class="split-row" style="margin-bottom: 10px">
        <h3 class="card-title" style="margin: 0">已安装包与版本矩阵（安装 / 默认激活 / Worker 实载）</h3>
        <div class="form-row">
          <input v-model="spiderFilter" placeholder="按 Package / Spider 筛选" />
          <button type="button" class="btn btn-sm" :disabled="loading" @click="load">刷新</button>
        </div>
      </div>

      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>Package</th>
              <th>Version</th>
              <th>包含 Spider</th>
              <th>已安装状态</th>
              <th>默认激活</th>
              <th>Worker 实际加载</th>
              <th>引用 Run</th>
              <th>Hash</th>
              <th>操作</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="pkg in filteredPackages" :key="`${pkg.packageId}@${pkg.version}`">
              <td><code>{{ pkg.packageId }}</code></td>
              <td><code>{{ pkg.version }}</code></td>
              <td>
                <div class="cell-actions">
                  <RouterLink
                    v-for="sid in pkg.spiderIds"
                    :key="sid"
                    class="link-btn"
                    :to="{ name: 'spider-detail', params: { spiderId: sid }, query: { version: pkg.version } }"
                  >
                    <code>{{ sid }}</code>
                  </RouterLink>
                </div>
              </td>
              <td><span class="badge" :class="stateBadgeClass(pkg.state)">{{ pkg.state }}</span></td>
              <td>
                <span class="badge" :class="pkg.isDefaultActive ? 'badge-ok' : 'badge-neutral'">
                  {{ pkg.isDefaultActive ? '默认版本' : '否' }}
                </span>
              </td>
              <td>
                <span>{{ summarizeWorkerLoad(pkg) }}</span>
                <span
                  v-if="(pkg.failedWorkerCount ?? 0) > 0 || pkg.workerStatuses?.some((w) => w.loadState === 'LoadFailed' || w.loadState === 'UnloadFailed')"
                  class="badge badge-err"
                  style="margin-left: 6px"
                >
                  异常
                </span>
              </td>
              <td>
                <div v-if="pkg.referencingRunIds?.length" class="cell-actions">
                  <RouterLink
                    v-for="rid in pkg.referencingRunIds.slice(0, 3)"
                    :key="rid"
                    class="link-btn"
                    :to="{ name: 'run-detail', params: { runId: rid } }"
                  >
                    <code>{{ rid }}</code>
                  </RouterLink>
                  <span v-if="pkg.referencingRunIds.length > 3" class="muted-inline">
                    +{{ pkg.referencingRunIds.length - 3 }}
                  </span>
                </div>
                <span v-else class="muted-inline">-</span>
              </td>
              <td><code>{{ pkg.contentHash.slice(0, 12) }}</code></td>
              <td>
                <div class="cell-actions">
                  <button
                    type="button"
                    class="btn btn-sm"
                    @click="inspectOps(pkg.spiderIds[0] || pkg.packageId, pkg.version)"
                  >
                    Operations
                  </button>
                  <button
                    v-if="canDeploy"
                    type="button"
                    class="btn btn-sm btn-primary"
                    :disabled="pkg.isDefaultActive"
                    @click="requestControl(pkg.packageId, pkg.version, 'activate')"
                  >
                    激活
                  </button>
                  <button
                    v-if="canDeploy"
                    type="button"
                    class="btn btn-sm"
                    @click="requestControl(pkg.packageId, pkg.version, 'drain')"
                  >
                    排空
                  </button>
                  <button
                    v-if="canDeploy"
                    type="button"
                    class="btn btn-sm btn-danger"
                    @click="requestControl(pkg.packageId, pkg.version, 'unload')"
                  >
                    卸载
                  </button>
                </div>
              </td>
            </tr>
            <tr v-if="!loading && filteredPackages.length === 0">
              <td colspan="9" class="muted-inline">暂无已注册包版本</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- Per-Worker Actual Load Status Details -->
    <div
      v-for="pkg in filteredPackages.filter((p) => p.workerStatuses && p.workerStatuses.length > 0)"
      :key="`ws-${pkg.packageId}@${pkg.version}`"
      class="card"
    >
      <h4 class="sub-heading">
        Worker 实际加载明细：<code>{{ pkg.packageId }} @ {{ pkg.version }}</code>
      </h4>
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>Worker (Incarnation)</th>
              <th>加载状态</th>
              <th>脱敏诊断错误</th>
              <th>引用 Run</th>
              <th>观测时间 (UTC)</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="ws in pkg.workerStatuses" :key="`${ws.workerId}-${ws.incarnation ?? 0}`">
              <td>
                <RouterLink
                  class="link-btn"
                  :to="{ name: 'worker-detail', params: { workerId: ws.workerId } }"
                >
                  <code>{{ ws.workerId }}</code>
                  <span v-if="ws.incarnation != null" class="muted-inline"> (inc {{ ws.incarnation }})</span>
                </RouterLink>
              </td>
              <td>
                <span class="badge" :class="stateBadgeClass(ws.loadState)">{{ ws.loadState }}</span>
              </td>
              <td>
                <RouterLink
                  v-if="ws.sanitizedError"
                  class="link-btn"
                  style="color: #991b1b"
                  :to="{ name: 'worker-detail', params: { workerId: ws.workerId } }"
                >
                  {{ ws.sanitizedError }}
                </RouterLink>
                <span v-else class="muted-inline">-</span>
              </td>
              <td>
                <div v-if="ws.referencingRunIds?.length" class="cell-actions">
                  <RouterLink
                    v-for="rid in ws.referencingRunIds"
                    :key="rid"
                    class="link-btn"
                    :to="{ name: 'run-detail', params: { runId: rid } }"
                  >
                    <code>{{ rid }}</code>
                  </RouterLink>
                </div>
                <span v-else class="muted-inline">-</span>
              </td>
              <td>{{ formatUtc(ws.observedAtUtc) }}</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- Operations Inspector -->
    <div v-if="selectedOps" class="card">
      <div class="split-row" style="margin-bottom: 10px">
        <h3 class="card-title" style="margin: 0">
          公开 Operation 清单：{{ selectedOps.spiderId }} ({{ selectedOps.activeVersion }})
        </h3>
        <button type="button" class="btn btn-sm" @click="selectedOps = null">关闭</button>
      </div>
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

    <!-- Confirm Modal -->
    <div v-if="pendingAction" class="modal-backdrop" role="dialog" aria-modal="true" aria-label="确认包操作">
      <div class="modal-panel">
        <h3 class="card-title" style="margin: 0">确认{{ actionLabel(pendingAction.action) }}</h3>
        <p class="muted-note">
          即将对 <code>{{ pendingAction.packageId }} @ {{ pendingAction.version }}</code> 执行
          <strong>{{ actionLabel(pendingAction.action) }}</strong>。请确认无受影响的关键运行。
        </p>
        <div class="form-row" style="justify-content: flex-end">
          <button type="button" class="btn" @click="pendingAction = null">取消</button>
          <button
            type="button"
            class="btn"
            :class="pendingAction.action === 'unload' ? 'btn-danger' : 'btn-primary'"
            @click="confirmControl"
          >
            确认执行
          </button>
        </div>
      </div>
    </div>
  </div>
</template>
