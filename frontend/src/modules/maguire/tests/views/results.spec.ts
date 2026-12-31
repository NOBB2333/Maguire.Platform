import { flushPromises, mount } from '@vue/test-utils'
import { XhMenuRoot } from '@xihan-ui/vue'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { useMaguireContext } from '@/modules/maguire/composables/useMaguireContext'
import ResultsView from '@/modules/maguire/views/results/index.vue'
import { XSelect } from '~/components'
import { mgResults, mgRuntimes } from '~/contracts'
import { i18n } from '~/locales'
import { useAuthStore } from '~/stores'

vi.mock('~/contracts', async (importOriginal) => {
  const actual = await importOriginal<typeof import('~/contracts')>()
  return {
    ...actual,
    mgRuntimes: {
      ...actual.mgRuntimes,
      list: vi.fn(),
    },
    mgResults: {
      ...actual.mgResults,
      datasets: vi.fn(),
      datasetRecords: vi.fn(),
      datasetExport: vi.fn(),
      datasetDictionary: vi.fn(),
    },
  }
})

describe('maguire dataset-first results view', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    const auth = useAuthStore()
    vi.spyOn(auth, 'can').mockReturnValue(true)

    const ctx = useMaguireContext()
    ctx.setRuntimeCode('prod-1')

    vi.mocked(mgRuntimes.list).mockResolvedValue({
      items: [
        {
          id: 'rt-1',
          runtimeCode: 'prod-1',
          name: 'Prod One',
          baseUrl: 'https://mg.example.com',
          authKind: 'apikey',
          hasCredential: true,
          isEnabled: true,
          dbEngine: 'PostgreSQL',
          schemaVersion: '7',
          lastHealthState: 'healthy',
          capabilitiesJson: '{}',
          lastTestedAtUtc: '2026-12-30T00:00:00Z',
          concurrencyStamp: 's1',
          createdAt: '2026-12-30T00:00:00Z',
          modifiedAt: null,
        },
      ],
      total: 1,
      page: { index: 1, size: 100 },
    })
    vi.mocked(mgResults.datasets).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      sampledAtUtc: '2026-12-30T00:00:00Z',
      errorMessage: null,
      database: {
        engine: 'PostgreSQL',
        databaseName: 'maguire_runtime',
        schemaName: 'datasets',
        serverVersion: 'PostgreSQL 16.4',
        databaseSizeBytes: 12_582_912,
        datasetsTotalSizeBytes: 81_920,
        tableCount: 2,
        totalRowCount: 3,
      },
      items: [
        {
          schemaId: 'gaokao.school',
          tableName: 'datasets.tbl_gaokao_school_detail',
          spiderId: 'gaokao.spider',
          packageId: 'maguire.gaokao.schools',
          displayName: '院校详情',
          description: '全国普通高校基础档案与办学层次标签',
          columns: [
            'school_id',
            'name',
            'province_name',
            'f985',
          ],
          columnMetadata: [
            {
              name: 'f985',
              sourceName: 'f985',
              dataType: 'text',
              label: '是否985',
              description: '是否为 985 工程高校',
              valueMap: {
                1: '是',
                2: '否',
              },
            },
          ],
          rowCount: 2,
          totalSizeBytes: 49_152,
          tableSizeBytes: 16_384,
          indexSizeBytes: 32_768,
          columnCount: 12,
          latestRunId: 'run-42',
          latestCollectedAtUtc: '2026-12-30T00:00:00Z',
        },
        {
          schemaId: 'fx.batch',
          tableName: 'datasets.tbl_fx_batch',
          spiderId: 'fx.spider',
          packageId: 'maguire.samples.fx-rates',
          displayName: '汇率批次',
          columns: ['batch_id', 'pair'],
          rowCount: 1,
          totalSizeBytes: 32_768,
          tableSizeBytes: 16_384,
          indexSizeBytes: 16_384,
          columnCount: 11,
          latestRunId: 'run-43',
          latestCollectedAtUtc: '2026-12-30T00:00:00Z',
        },
      ],
    })
    vi.mocked(mgResults.datasetDictionary).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      format: 'markdown',
      contentType: 'text/markdown; charset=utf-8',
      fileName: 'maguire-dictionary-all.md',
      content: '# Maguire Physical Data Dictionary\n',
      errorMessage: null,
    })
    vi.mocked(mgResults.datasetRecords).mockResolvedValue({
      runtimeCode: 'prod-1',
      schemaId: 'gaokao.school',
      tableName: 'datasets.tbl_gaokao_school_detail',
      spiderId: 'gaokao.spider',
      coverage: 'complete',
      sampledAtUtc: '2026-12-30T00:00:00Z',
      columns: [
        'school_id',
        'name',
        'province_name',
        'f985',
      ],
      columnMetadata: [
        {
          name: 'f985',
          sourceName: 'f985',
          dataType: 'text',
          label: '是否985',
          description: '是否为 985 工程高校',
          valueMap: {
            1: '是',
            2: '否',
          },
        },
      ],
      totalCount: 2,
      items: [
        {
          resultId: 'res-1',
          runId: 'run-42',
          taskId: 'task-1',
          attemptEpoch: 1,
          exchangeId: 'ex-1',
          businessKey: '10001',
          collectedAtUtc: '2026-12-30T00:00:00Z',
          fields: {
            school_id: '10001',
            name: '清华大学',
            province_name: '北京',
            f985: '1',
          },
          rawPayloadJson: '{"school_id":"10001","name":"清华大学","f985":"1"}',
        },
      ],
      errorMessage: null,
    })
  })

  it('renders left table catalog and loads dynamic columns without requiring runId', async () => {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/maguire/results', component: ResultsView },
      ],
    })
    await router.push('/maguire/results')
    await router.isReady()

    const wrapper = mount(ResultsView, {
      global: {
        plugins: [i18n, router],
        stubs: {
          XJsonBlock: true,
          HttpTraceInspector: true,
        },
      },
    })
    await flushPromises()

    expect(mgResults.datasets).toHaveBeenCalledTimes(1)
    expect(mgResults.datasetRecords).toHaveBeenCalledTimes(1)

    // 验证紧凑数据库概览条与表存储占用
    expect(wrapper.find('.mg-db-bar').exists()).toBe(true)
    expect(wrapper.text()).toContain('PostgreSQL 16.4 (maguire_runtime · datasets)')
    expect(wrapper.text()).toContain('12 MB')
    expect(wrapper.text()).toContain('80 KB')
    expect(wrapper.text()).toContain('48 KB')
    expect(wrapper.text()).toContain('maguire.gaokao.schools')
    expect(wrapper.text()).toContain('16 KB')
    expect(wrapper.text()).toContain('32 KB')

    // 验证左侧目录渲染两张表且首张表默认高亮，不再使用下拉框与冗余 KPI
    const options = wrapper.findAll('[role="option"]')
    expect(options).toHaveLength(2)
    expect(options[0]!.attributes('aria-selected')).toBe('true')
    expect(wrapper.find('.mg-dataset-combobox').exists()).toBe(false)
    expect(wrapper.find('.mg-kpi-grid').exists()).toBe(false)

    // 验证右侧动态字段与表格数据（含数据集描述、中文列头与 valueMap 映射）
    expect(wrapper.text()).toContain('datasets.tbl_gaokao_school_detail')
    expect(wrapper.text()).toContain('全国普通高校基础档案与办学层次标签')
    expect(wrapper.text()).toContain('是否985')
    expect(wrapper.text()).toContain('1 · 是')
    expect(wrapper.text()).toContain('清华大学')
    expect(wrapper.text()).toContain('北京')

    // 验证列选择器在 <= 8 列时也可用，并支持搜索与「全选」
    const pickerToggle = wrapper.find('.mg-col-picker-toggle')
    expect(pickerToggle.exists()).toBe(true)
    expect(pickerToggle.text()).toContain('4/4')
    await pickerToggle.trigger('click')
    await flushPromises()
    expect(wrapper.find('.mg-col-picker').exists()).toBe(true)
    expect(wrapper.find('.mg-col-picker').text()).toContain('是否985')
    expect(wrapper.find('.mg-col-picker').text()).toContain('(f985)')

    const colSearch = wrapper.find('.mg-col-picker__search input')
    await colSearch.setValue('985')
    await flushPromises()
    expect(wrapper.findAll('.mg-col-picker__grid [data-scope="checkbox"][data-part="root"], .mg-col-picker__grid label').length).toBeGreaterThanOrEqual(1)

    // 验证切换中文语义映射开关后回显原始值
    const semanticCheckbox = wrapper.find('.mg-semantic-switch input[type="checkbox"]')
    if (semanticCheckbox.exists()) {
      await semanticCheckbox.setValue(false)
      await flushPromises()
      expect(wrapper.text()).not.toContain('1 · 是')
    }

    // 验证爬虫/包筛选同步过滤目录并限定数据字典导出范围
    const scopeSelect = wrapper.find('.mg-results-catalog__filter').findComponent(XSelect)
    scopeSelect.vm.$emit('update:value', 'pkg:maguire.samples.fx-rates')
    await flushPromises()
    expect(wrapper.findAll('[role="option"]')).toHaveLength(1)
    expect(wrapper.findAll('[role="option"]')[0]!.text()).toContain('tbl_fx_batch')
    expect(wrapper.findAll('[role="option"]')[0]!.text()).not.toContain('datasets.tbl_fx_batch')
    expect(wrapper.findAll('[role="option"]')[0]!.find('.mg-catalog-item__table').attributes('title')).toBe('datasets.tbl_fx_batch')

    const dictMenu = wrapper.findComponent(XhMenuRoot)
    const createObjectUrl = vi.fn(() => 'blob:dict')
    const revokeObjectUrl = vi.fn()
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: createObjectUrl, revokeObjectURL: revokeObjectUrl }))
    dictMenu.vm.$emit('item-select', { value: 'scope:markdown' })
    await flushPromises()
    expect(mgResults.datasetDictionary).toHaveBeenCalledWith(expect.objectContaining({
      runtimeCode: 'prod-1',
      packageId: 'maguire.samples.fx-rates',
      format: 'markdown',
    }))
    vi.unstubAllGlobals()

    // 清除爬虫/包筛选后验证左侧目录实时关键词筛选
    scopeSelect.vm.$emit('update:value', '')
    await flushPromises()
    const searchInput = wrapper.find('.mg-results-catalog__search input')
    await searchInput.setValue('fx_batch')
    await flushPromises()
    const filtered = wrapper.findAll('[role="option"]')
    expect(filtered).toHaveLength(1)
    expect(filtered[0]!.text()).toContain('tbl_fx_batch')
    expect(filtered[0]!.text()).not.toContain('datasets.tbl_fx_batch')
    expect(filtered[0]!.find('.mg-catalog-item__table').attributes('title')).toBe('datasets.tbl_fx_batch')
  })
})
