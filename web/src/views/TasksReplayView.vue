<script setup lang="ts">
import { ref } from 'vue'
import { platformApi } from '../api/client'
import type { RuntimeTaskAttempt, RuntimeTaskItem } from '../types/platform'

const runId = ref('')
const stateFilter = ref('Dead')
const tasks = ref<RuntimeTaskItem[]>([])
const attempts = ref<RuntimeTaskAttempt[]>([])
const selectedTaskId = ref('')
const replayReason = ref('Manual operator replay after upstream recovery')
const error = ref('')

async function queryTasks() {
  if (!runId.value.trim()) return
  error.value = ''
  try {
    const res = await platformApi.getRunTasks(runId.value.trim(), stateFilter.value || undefined)
    tasks.value = res.items
  } catch (e) {
    error.value = (e as Error).message
  }
}

async function loadAttempts(taskId: string) {
  error.value = ''
  selectedTaskId.value = taskId
  try {
    const res = await platformApi.getTaskAttempts(taskId)
    attempts.value = res.items
  } catch (e) {
    error.value = (e as Error).message
  }
}

async function replay(taskId: string) {
  error.value = ''
  try {
    await platformApi.replayTask(taskId, replayReason.value)
    await queryTasks()
    await loadAttempts(taskId)
  } catch (e) {
    error.value = (e as Error).message
  }
}
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>

    <div class="card">
      <h3 class="card-title">任务失败排查与重放 (/tasks/{id}/attempts & /replay)</h3>
      <div class="form-row">
        <input v-model="runId" placeholder="输入 Run ID" />
        <select v-model="stateFilter">
          <option value="">全部状态</option>
          <option value="Dead">Dead</option>
          <option value="Succeeded">Succeeded</option>
          <option value="Ready">Ready</option>
          <option value="Cancelled">Cancelled</option>
        </select>
        <input v-model="replayReason" placeholder="重放审计原因" style="min-width: 260px" />
        <button class="btn btn-primary" @click="queryTasks">查询任务</button>
      </div>
    </div>

    <div class="card">
      <h3 class="card-title">任务明细</h3>
      <table class="data-table">
        <thead>
          <tr>
            <th>Task ID</th>
            <th>Operation</th>
            <th>Business Key</th>
            <th>State</th>
            <th>Epoch</th>
            <th>操作</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="t in tasks" :key="t.taskId">
            <td><code>{{ t.taskId }}</code></td>
            <td>{{ t.targetName }}</td>
            <td>{{ t.businessKey ?? '-' }}</td>
            <td><span class="badge" :class="t.state === 'Dead' ? 'badge-err' : 'badge-ok'">{{ t.state }}</span></td>
            <td>{{ t.attemptEpoch }}</td>
            <td class="form-row">
              <button class="btn" @click="loadAttempts(t.taskId)">查看 Attempt</button>
              <button class="btn btn-primary" :disabled="t.state !== 'Dead' && t.state !== 'Cancelled'" @click="replay(t.taskId)">重放任务</button>
            </td>
          </tr>
          <tr v-if="!tasks.length">
            <td colspan="6">请输入 Run ID 查询任务</td>
          </tr>
        </tbody>
      </table>
    </div>

    <div class="card" v-if="selectedTaskId">
      <h3 class="card-title">Task {{ selectedTaskId }} 尝试历史</h3>
      <table class="data-table">
        <thead>
          <tr>
            <th>Epoch</th>
            <th>Worker</th>
            <th>Outcome</th>
            <th>Error Category</th>
            <th>Error Message</th>
            <th>Claimed At</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="a in attempts" :key="a.attemptEpoch">
            <td>{{ a.attemptEpoch }}</td>
            <td>{{ a.workerId }}</td>
            <td>{{ a.outcome ?? '-' }}</td>
            <td>{{ a.errorCategory ?? '-' }}</td>
            <td>{{ a.errorMessage ?? '-' }}</td>
            <td>{{ a.claimedAtUtc }}</td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>
