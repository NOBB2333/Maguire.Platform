/**
 * useSignalRIntegration 的用户设置推送与强制下线
 * 锁定：其它设备改了页面设置（scene=Page）推过来，按页面码与分区分发给已打开的页面；本端自己的回显忽略；
 * 被强制下线确认后按登录失效回登录页，不走注销（标签页留给本人）；提示还开着就已重新登录的，确认不清新会话
 */
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, nextTick, reactive, ref } from 'vue'
import { subscribeRemotePageSetting } from '~/components/schema'
import { dialog } from '~/composables'
import { USER_SETTING_CLIENT_ID } from '~/constants'
import { RealtimeMethods } from '~/contracts'
import { useAppStore, useAuthStore } from '~/stores'
import { registerAppContext } from '~/stores/app-context'

const handlers = new Map<string, (payload: unknown) => void>()

/** 访问态：下线时令牌被清掉，别的标签页重新登录后又有了 */
const access = reactive({
  accessToken: 'token' as null | string,
  $reset: () => {
    access.accessToken = null
  },
})

vi.mock('vue-i18n', async importOriginal => ({
  ...await importOriginal<typeof import('vue-i18n')>(),
  useI18n: () => ({
    t: (key: string) => key,
  }),
}))
vi.mock('~/composables', async importOriginal => ({
  ...await importOriginal<typeof import('~/composables')>(),
  useSignalR: () => ({
    connected: ref(true),
    on: (method: string, handler: (payload: unknown) => void) => handlers.set(method, handler),
    start: () => Promise.resolve(),
    stop: () => {},
    destroy: () => Promise.resolve(),
  }),
}))
vi.mock('~/stores', async importOriginal => ({
  ...await importOriginal<typeof import('~/stores')>(),
  useAccessStore: () => access,
}))

registerAppContext({
  apis: {
    userSettingApi: {
      get: () => Promise.resolve({ scene: 1, settingKey: '' }),
      save: () => Promise.resolve({ scene: 1, settingKey: '' }),
    },
  } as never,
})

async function mountIntegration() {
  vi.stubEnv('VITE_REALTIME_HUB', '/hubs/notification')
  const { useSignalRIntegration } = await import('~/layouts/basic/composables/use-signalr-integration')
  mount(defineComponent({
    setup() {
      useSignalRIntegration()
      return () => h('div')
    },
  }))
  await nextTick()
  const handler = handlers.get(RealtimeMethods.UserSettingChanged)
  expect(handler).toBeTypeOf('function')
  return handler!
}

beforeEach(() => {
  handlers.clear()
  access.accessToken = 'token'
  setActivePinia(createPinia())
  useAppStore().tableSyncEnabled = true
})

describe('强制下线', () => {
  it('弹窗说明原因，确认后按登录失效回登录页，不走注销', async () => {
    await mountIntegration()
    const info = vi.spyOn(dialog, 'info').mockResolvedValue(undefined as never)
    const expire = vi.spyOn(useAuthStore(), 'expire').mockResolvedValue()
    const logout = vi.spyOn(useAuthStore(), 'logout').mockResolvedValue()

    handlers.get(RealtimeMethods.ForceLogout)!({ reason: '管理员下线' })
    const options = info.mock.calls[0]![0] as { content: string, onOk: () => Promise<void> }
    expect(options.content).toBe('管理员下线')
    await options.onOk()

    expect(expire).toHaveBeenCalledOnce()
    expect(logout).not.toHaveBeenCalled()
  })

  it('提示开着时本人已在别的标签页重新登录：确认只收起提示，不清新的会话', async () => {
    await mountIntegration()
    const info = vi.spyOn(dialog, 'info').mockResolvedValue(undefined as never)
    const expire = vi.spyOn(useAuthStore(), 'expire').mockResolvedValue()

    handlers.get(RealtimeMethods.ForceLogout)!({})
    expect(access.accessToken).toBeNull()
    access.accessToken = 'next'
    const options = info.mock.lastCall![0] as { onOk: () => Promise<void> }
    await options.onOk()

    expect(expire).not.toHaveBeenCalled()
  })

  it('先收到强制下线的标签页在清会话前广播，另一标签页收到后原地弹窗而不重复广播', async () => {
    localStorage.removeItem('xihan.next.force-logout')
    localStorage.setItem('xihan.next.session', JSON.stringify({
      accessToken: 'token',
      refreshToken: 'refresh',
      sessionId: 's-1',
      user: { id: 'u-1' },
    }))
    const auth = useAuthStore()
    auth.session = JSON.parse(localStorage.getItem('xihan.next.session')!)
    const originalReset = access.$reset
    access.$reset = () => {
      access.accessToken = null
      auth.clear()
    }
    try {
      await mountIntegration()
      const info = vi.spyOn(dialog, 'info').mockResolvedValue(undefined as never)
      const expire = vi.spyOn(auth, 'expire').mockResolvedValue()

      // 模拟另一个标签页先收到 ForceLogout 并写入广播键，随后才删掉 session 键
      window.dispatchEvent(new StorageEvent('storage', {
        key: 'xihan.next.force-logout',
        newValue: JSON.stringify({ reason: '异地下线', nonce: '1' }),
        storageArea: localStorage,
      }))
      expect(access.accessToken).toBeNull()
      expect(info).toHaveBeenCalledOnce()
      expect((info.mock.calls[0]![0] as { content: string }).content).toBe('异地下线')
      // 紧随其后的 SESSION_KEY 移除不应再触发 expire() 直接跳转
      localStorage.removeItem('xihan.next.session')
      window.dispatchEvent(new StorageEvent('storage', {
        key: 'xihan.next.session',
        newValue: null,
        storageArea: localStorage,
      }))
      expect(expire).not.toHaveBeenCalled()
      // 随后本标签页自己的 SignalR ForceLogout 抵达，也不应重复弹窗或再写广播
      expect(localStorage.getItem('xihan.next.force-logout')).toBeNull()
      handlers.get(RealtimeMethods.ForceLogout)!({ reason: '异地下线' })
      expect(info).toHaveBeenCalledOnce()
    }
    finally {
      access.$reset = originalReset
      localStorage.removeItem('xihan.next.session')
      localStorage.removeItem('xihan.next.force-logout')
    }
  })
})

describe('页面设置推送', () => {
  it('其它设备保存的列设置分发给这一页的 table 分区', async () => {
    const push = await mountIntegration()
    const received: unknown[] = []
    const unsubscribe = subscribeRemotePageSetting('identity:users', 'table', value => received.push(value))

    push({
      scene: 'Page',
      settingKey: 'identity:users',
      settingValue: JSON.stringify({
        table: {
          hidden: ['email'],
        },
      }),
      sourceClientId: 'other-tab',
    })
    unsubscribe()

    expect(received).toStrictEqual([
      {
        hidden: ['email'],
      },
    ])
  })

  it('本端自己保存的回显不再应用', async () => {
    const push = await mountIntegration()
    const received: unknown[] = []
    const unsubscribe = subscribeRemotePageSetting('identity:roles', 'table', value => received.push(value))

    push({
      scene: 'Page',
      settingKey: 'identity:roles',
      settingValue: JSON.stringify({
        table: {
          hidden: ['code'],
        },
      }),
      sourceClientId: USER_SETTING_CLIENT_ID,
    })
    unsubscribe()

    expect(received).toStrictEqual([])
  })
})
