<script setup lang="ts">
import { onMounted, reactive, ref } from 'vue'
import { platformApi } from '../api/client'
import type { AlertIncident, AlertRule, OperationAuditEntry } from '../types/platform'

const rules = ref<AlertRule[]>([])
const incidents = ref<AlertIncident[]>([])
const audits = ref<OperationAuditEntry[]>([])
const error = ref('')

const ruleForm = reactive({
  ruleId: 'rule-price-drop-10',
  name: '降价超过 10% 告警',
  metricKind: 'PriceDropPercent',
  thresholdValue: 10,
  spiderId: '',
  isEnabled: true,
})

const subForm = reactive({
  subscriptionId: 'sub-platform-webhook',
  destination: `${window.location.origin}/api/platform/v1/webhooks/maguire`,
  eventTypeFilter: 'ecommerce.product.collected',
})

async function load() {
  error.value = ''
  try {
    const [rRes, iRes, aRes] = await Promise.all([
      platformApi.listAlertRules(),
      platformApi.listAlertIncidents(),
      platformApi.listAuditLogs(100),
    ])
    rules.value = rRes.items
    incidents.value = iRes.items
    audits.value = aRes.items
  } catch (e) {
    error.value = (e as Error).message
  }
}

async function addRule() {
  error.value = ''
  try {
    await platformApi.createAlertRule(ruleForm)
    await load()
  } catch (e) {
    error.value = (e as Error).message
  }
}

async function addSubscription() {
  error.value = ''
  try {
    await platformApi.registerSubscription(subForm)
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
      <h3 class="card-title">注册 Runtime Webhook 订阅</h3>
      <div class="form-row">
        <input v-model="subForm.subscriptionId" placeholder="Subscription ID" />
        <input v-model="subForm.destination" placeholder="Webhook URL" style="min-width: 340px" />
        <input v-model="subForm.eventTypeFilter" placeholder="事件过滤" />
        <button class="btn btn-primary" @click="addSubscription">注册订阅</button>
      </div>
    </div>

    <div class="card">
      <h3 class="card-title">告警规则与事件 (platform_alert_rule / platform_alert_incident)</h3>
      <div class="form-row" style="margin-bottom: 12px">
        <input v-model="ruleForm.ruleId" placeholder="Rule ID" />
        <input v-model="ruleForm.name" placeholder="规则名称" />
        <select v-model="ruleForm.metricKind">
          <option value="PriceDropPercent">PriceDropPercent</option>
          <option value="DeadTaskCount">DeadTaskCount</option>
          <option value="FailureCount">FailureCount</option>
        </select>
        <input v-model.number="ruleForm.thresholdValue" type="number" style="width: 100px" />
        <input v-model="ruleForm.spiderId" placeholder="限定 Spider ID (可选)" />
        <label><input v-model="ruleForm.isEnabled" type="checkbox" /> 启用</label>
        <button class="btn btn-primary" @click="addRule">创建告警规则</button>
      </div>

      <table class="data-table" style="margin-bottom: 16px">
        <thead>
          <tr>
            <th>Rule ID</th>
            <th>规则名称</th>
            <th>指标类型</th>
            <th>阈值</th>
            <th>Spider ID</th>
            <th>状态</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="r in rules" :key="r.ruleId">
            <td><code>{{ r.ruleId }}</code></td>
            <td>{{ r.name }}</td>
            <td>{{ r.metricKind }}</td>
            <td>{{ r.thresholdValue }}</td>
            <td>{{ r.spiderId || '*' }}</td>
            <td>
              <span class="badge" :class="r.isEnabled ? 'badge-ok' : 'badge-warn'">
                {{ r.isEnabled ? '启用' : '停用' }}
              </span>
            </td>
          </tr>
          <tr v-if="!rules.length">
            <td colspan="6">暂无告警规则</td>
          </tr>
        </tbody>
      </table>

      <table class="data-table">
        <thead>
          <tr>
            <th>Incident ID</th>
            <th>Rule</th>
            <th>Severity</th>
            <th>Message</th>
            <th>时间</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="inc in incidents" :key="inc.incidentId">
            <td><code>{{ inc.incidentId }}</code></td>
            <td>{{ inc.ruleId }}</td>
            <td><span class="badge badge-warn">{{ inc.severity }}</span></td>
            <td>{{ inc.message }}</td>
            <td>{{ inc.createdAtUtc }}</td>
          </tr>
          <tr v-if="!incidents.length">
            <td colspan="5">暂无告警事件</td>
          </tr>
        </tbody>
      </table>
    </div>

    <div class="card">
      <h3 class="card-title">操作审计日志 (platform_audit_log)</h3>
      <table class="data-table">
        <thead>
          <tr>
            <th>时间</th>
            <th>操作者</th>
            <th>租户</th>
            <th>动作</th>
            <th>资源</th>
            <th>详情</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="a in audits" :key="a.auditId">
            <td>{{ a.occurredAtUtc }}</td>
            <td>{{ a.actorUsername }}</td>
            <td>{{ a.tenantId }}</td>
            <td><code>{{ a.action }}</code></td>
            <td>{{ a.resourceType }}/{{ a.resourceId }}</td>
            <td><code>{{ a.detailJson }}</code></td>
          </tr>
          <tr v-if="!audits.length">
            <td colspan="6">暂无审计日志</td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>
