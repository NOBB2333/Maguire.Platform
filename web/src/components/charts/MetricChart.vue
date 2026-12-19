<script setup lang="ts">
import Highcharts from 'highcharts/esm/highcharts'
import type { Chart, Options, Point, Series, SeriesOptionsType } from 'highcharts'
import { computed, onBeforeUnmount, onMounted, ref, useAttrs, watch } from 'vue'
import { useRouter } from 'vue-router'
import { useMetricDrilldown, validateDrilldownPayload } from '../../composables/useMetricDrilldown'
import type {
  DrilldownPayload,
  MetricChartDrilldownRow,
  MetricChartState,
  MetricChartType,
  MetricPointCustom,
} from '../../types/platform'

const props = withDefaults(
  defineProps<{
    chartType: MetricChartType
    title?: string
    subtitle?: string
    ariaLabel?: string
    height?: number
    options: Options
    state?: MetricChartState
    stateMessage?: string
    drilldownRows?: MetricChartDrilldownRow[]
    showAccessibleTable?: boolean
    initialLegendState?: Record<string, boolean>
    samplingInfo?: string
    autoNavigate?: boolean
  }>(),
  {
    height: 280,
    showAccessibleTable: true,
    autoNavigate: true,
  },
)

const emit = defineEmits<{
  drilldown: [payload: DrilldownPayload]
  legendChange: [legendState: Record<string, boolean>]
  drilldownRejected: [reason: string]
}>()

const attrs = useAttrs()
const router = useRouter()
const { drilldown } = useMetricDrilldown(router)

const resolvedAriaLabel = computed<string>(() => {
  if (props.ariaLabel && props.ariaLabel.trim()) return props.ariaLabel
  const attrLabel = attrs['aria-label']
  if (typeof attrLabel === 'string' && attrLabel.trim()) return attrLabel
  return props.title?.trim() || '指标图表'
})

const containerRef = ref<HTMLElement | null>(null)
const localLegendState = ref<Record<string, boolean>>({ ...(props.initialLegendState ?? {}) })
const moduleError = ref<string | null>(null)

let chartInstance: Chart | null = null
let renderedChartType: MetricChartType | null = null
let resizeObserver: ResizeObserver | null = null
let pendingReflowRaf: number | null = null
let renderGeneration = 0
let isDisposed = false

// Module-level cached promises so Highcharts optional modules load lazily exactly once.
let heatmapLoader: Promise<unknown> | null = null
let networkgraphLoader: Promise<unknown> | null = null

async function ensureModuleLoaded(type: MetricChartType): Promise<void> {
  if (type === 'heatmap') {
    if (!heatmapLoader) {
      heatmapLoader = import('highcharts/esm/modules/heatmap')
    }
    await heatmapLoader
  } else if (type === 'networkgraph') {
    if (!networkgraphLoader) {
      networkgraphLoader = import('highcharts/esm/modules/networkgraph')
    }
    await networkgraphLoader
  }
}

function hasAnyData(options: Options): boolean {
  const seriesList = options.series
  if (!Array.isArray(seriesList) || seriesList.length === 0) return false
  for (const s of seriesList) {
    const rawData = (s as { data?: unknown[] }).data
    if (!Array.isArray(rawData) || rawData.length === 0) continue
    for (const datum of rawData) {
      if (datum === null || datum === undefined) continue
      if (typeof datum === 'number') {
        if (Number.isFinite(datum)) return true
        continue
      }
      if (Array.isArray(datum)) {
        if (datum.length > 0 && datum.some((v) => v !== null && v !== undefined)) return true
        continue
      }
      if (typeof datum === 'object') {
        return true
      }
    }
  }
  return false
}

const resolvedState = computed<MetricChartState>(() => {
  if (props.state) return props.state
  if (moduleError.value) return 'samplingGap'
  return hasAnyData(props.options) ? 'ready' : 'empty'
})

const stateBannerText = computed<string>(() => {
  if (props.stateMessage) return props.stateMessage
  if (moduleError.value) return moduleError.value
  switch (resolvedState.value) {
    case 'loading':
      return '正在加载指标数据…'
    case 'unauthorized':
      return '无权限查看该指标数据'
    case 'samplingGap':
      return '采样中断：存在未采集窗口，空值已留空且未按 0 填充'
    case 'empty':
      return '当前筛选与时间范围内无数据'
    default:
      return ''
  }
})

function extractDrilldownFromPoint(point: Point | Record<string, unknown>): DrilldownPayload | null {
  const opts = 'options' in point && point.options && typeof point.options === 'object'
    ? (point.options as Record<string, unknown>)
    : (point as Record<string, unknown>)
  const custom = opts.custom as MetricPointCustom | undefined
  if (!custom?.drilldown) return null
  return validateDrilldownPayload(custom.drilldown)
}

const extractedDrilldownRows = computed<MetricChartDrilldownRow[]>(() => {
  if (props.drilldownRows && props.drilldownRows.length > 0) {
    return props.drilldownRows
      .map((row) => {
        const validated = validateDrilldownPayload(row.drilldown)
        return validated ? { ...row, drilldown: validated } : null
      })
      .filter((r): r is MetricChartDrilldownRow => r !== null)
  }

  const rows: MetricChartDrilldownRow[] = []
  const seriesList = props.options.series
  if (!Array.isArray(seriesList)) return rows

  seriesList.forEach((s, seriesIndex) => {
    const seriesObj = s as { name?: string; data?: unknown[] }
    const seriesName = seriesObj.name ?? `Series ${seriesIndex + 1}`
    if (!Array.isArray(seriesObj.data)) return
    seriesObj.data.forEach((datum, pointIndex) => {
      if (!datum || typeof datum !== 'object' || Array.isArray(datum)) return
      const obj = datum as Record<string, unknown>
      const validated = extractDrilldownFromPoint(obj)
      if (!validated) return
      const label =
        validated.label ??
        (typeof obj.name === 'string' && obj.name ? obj.name : undefined) ??
        (typeof obj.id === 'string' && obj.id ? obj.id : undefined) ??
        `${seriesName} #${pointIndex + 1}`
      const rawValue = obj.y ?? obj.value ?? null
      const value = typeof rawValue === 'number' || typeof rawValue === 'string' ? rawValue : null
      const custom = obj.custom as MetricPointCustom | undefined
      rows.push({
        id: `${seriesIndex}-${pointIndex}-${validated.targetRouteName}`,
        label,
        seriesName,
        value,
        detail: custom?.detail,
        drilldown: validated,
      })
    })
  })
  return rows
})

async function handleDrilldown(rawPayload: unknown): Promise<void> {
  const validated = validateDrilldownPayload(rawPayload)
  if (!validated) {
    emit('drilldownRejected', '点位包含非法跳转目标，已阻止导航。')
    return
  }

  const enriched: DrilldownPayload = {
    ...validated,
    legendState: { ...localLegendState.value, ...(validated.legendState ?? {}) },
  }

  emit('drilldown', enriched)

  if (props.autoNavigate) {
    const result = await drilldown(enriched, {
      router,
      currentLegendState: localLegendState.value,
    })
    if (!result.ok && result.reason) {
      emit('drilldownRejected', result.reason)
    }
  }
}

function buildMergedOptions(): Options {
  const baseSeries = Array.isArray(props.options.series) ? props.options.series : []
  const mergedSeries: SeriesOptionsType[] = baseSeries.map((s) => {
    const name = (s as { name?: string }).name
    const savedVisibility = name ? localLegendState.value[name] : undefined
    return {
      ...s,
      visible: savedVisibility !== undefined ? savedVisibility : (s as { visible?: boolean }).visible,
    } as SeriesOptionsType
  })

  const userPlotSeries = props.options.plotOptions?.series ?? {}
  const userPointEvents = userPlotSeries.point?.events ?? {}
  const userSeriesEvents = userPlotSeries.events ?? {}

  const basePlotOptions: Options['plotOptions'] = {
    ...props.options.plotOptions,
    line: {
      connectNulls: false,
      ...(props.options.plotOptions?.line ?? {}),
    },
    series: {
      ...userPlotSeries,
      animation: false,
      cursor: extractedDrilldownRows.value.length > 0 ? 'pointer' : userPlotSeries.cursor,
      events: {
        ...userSeriesEvents,
        legendItemClick(this: Series, event) {
          const seriesName = this.name
          if (seriesName) {
            const nextState = {
              ...localLegendState.value,
              [seriesName]: !this.visible,
            }
            localLegendState.value = nextState
            emit('legendChange', nextState)
          }
          if (typeof userSeriesEvents.legendItemClick === 'function') {
            return userSeriesEvents.legendItemClick.call(this, event)
          }
          return true
        },
      },
      point: {
        ...userPlotSeries.point,
        events: {
          ...userPointEvents,
          click(this: Point, event) {
            const validated = extractDrilldownFromPoint(this)
            if (validated) {
              void handleDrilldown(validated)
            }
            if (typeof userPointEvents.click === 'function') {
              userPointEvents.click.call(this, event)
            }
          },
        },
      },
    },
  }

  return {
    ...props.options,
    accessibility: {
      enabled: false,
    },
    credits: {
      enabled: false,
    },
    chart: {
      ...(props.options.chart ?? {}),
      type: props.chartType,
      height: props.height,
      backgroundColor: 'transparent',
      style: {
        fontFamily: "'Inter', -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif",
      },
    },
    title: props.title !== undefined ? { text: props.title } : props.options.title ?? { text: undefined },
    subtitle: props.subtitle !== undefined ? { text: props.subtitle } : props.options.subtitle,
    tooltip: {
      ...(props.options.tooltip ?? {}),
      useHTML: false,
    },
    plotOptions: basePlotOptions,
    series: mergedSeries,
  }
}

function scheduleReflow(): void {
  if (isDisposed || !chartInstance) return
  if (pendingReflowRaf !== null) {
    window.cancelAnimationFrame(pendingReflowRaf)
  }
  pendingReflowRaf = window.requestAnimationFrame(() => {
    pendingReflowRaf = null
    if (!isDisposed && chartInstance) {
      chartInstance.reflow()
    }
  })
}

function destroyChart(): void {
  if (pendingReflowRaf !== null) {
    window.cancelAnimationFrame(pendingReflowRaf)
    pendingReflowRaf = null
  }
  if (chartInstance) {
    chartInstance.destroy()
    chartInstance = null
    renderedChartType = null
  }
}

async function syncChart(): Promise<void> {
  const token = ++renderGeneration
  moduleError.value = null

  if (isDisposed || resolvedState.value !== 'ready' || !containerRef.value) {
    destroyChart()
    return
  }

  try {
    await ensureModuleLoaded(props.chartType)
  } catch (err) {
    if (token !== renderGeneration || isDisposed) return
    moduleError.value = `图表模块加载失败：${(err as Error).message}`
    destroyChart()
    return
  }

  if (token !== renderGeneration || isDisposed || !containerRef.value || resolvedState.value !== 'ready') {
    return
  }

  const merged = buildMergedOptions()
  if (chartInstance && renderedChartType === props.chartType) {
    chartInstance.update(merged, true, true, false)
  } else {
    destroyChart()
    chartInstance = Highcharts.chart(containerRef.value, merged)
    renderedChartType = props.chartType
  }
  scheduleReflow()
}

function setupResizeObserver(): void {
  if (!containerRef.value || typeof ResizeObserver === 'undefined') return
  resizeObserver?.disconnect()
  resizeObserver = new ResizeObserver(() => {
    scheduleReflow()
  })
  resizeObserver.observe(containerRef.value)
}

watch(
  () => props.initialLegendState,
  (next) => {
    if (next) {
      localLegendState.value = { ...next }
    }
  },
  { deep: true },
)

watch(
  () => [props.chartType, props.options, props.state, props.height, props.title, props.subtitle],
  () => {
    void syncChart()
  },
  { deep: true },
)

onMounted(() => {
  isDisposed = false
  setupResizeObserver()
  void syncChart()
})

onBeforeUnmount(() => {
  isDisposed = true
  renderGeneration += 1
  resizeObserver?.disconnect()
  resizeObserver = null
  destroyChart()
})
</script>

<template>
  <figure class="metric-chart-card" role="region" :aria-label="resolvedAriaLabel" :aria-busy="resolvedState === 'loading'">
    <div v-if="title || samplingInfo" class="metric-chart-meta">
      <figcaption v-if="title" class="metric-chart-title">{{ title }}</figcaption>
      <span v-if="samplingInfo" class="metric-chart-sampling">{{ samplingInfo }}</span>
    </div>

    <div class="metric-chart-body" :style="{ minHeight: `${height}px` }">
      <div v-show="resolvedState === 'ready'" ref="containerRef" class="metric-chart-canvas" />

      <div
        v-if="resolvedState !== 'ready'"
        class="metric-chart-state"
        :class="`state-${resolvedState}`"
        role="status"
      >
        <span class="state-badge">
          {{
            resolvedState === 'loading'
              ? '加载中'
              : resolvedState === 'unauthorized'
                ? '无权限'
                : resolvedState === 'samplingGap'
                  ? '采样中断'
                  : '无数据'
          }}
        </span>
        <span class="state-text">{{ stateBannerText }}</span>
      </div>
    </div>

    <details
      v-if="showAccessibleTable && resolvedState === 'ready' && extractedDrilldownRows.length > 0"
      class="chart-drilldown-details"
    >
      <summary>可访问数据表与键盘下钻入口 ({{ extractedDrilldownRows.length }})</summary>
      <table class="data-table chart-drilldown-table" :aria-label="`${resolvedAriaLabel} 下钻数据表`">
        <thead>
          <tr>
            <th>维度 / 对象</th>
            <th>系列</th>
            <th>数值</th>
            <th>说明</th>
            <th>下钻</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="row in extractedDrilldownRows" :key="row.id">
            <td>{{ row.label }}</td>
            <td>{{ row.seriesName ?? '-' }}</td>
            <td>{{ row.value ?? '-' }}</td>
            <td>{{ row.detail ?? '-' }}</td>
            <td>
              <button type="button" class="btn btn-sm" @click="handleDrilldown(row.drilldown)">
                查看明细
              </button>
            </td>
          </tr>
        </tbody>
      </table>
    </details>
  </figure>
</template>
