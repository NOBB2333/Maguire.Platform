// 场景 A（零构建纯 JS）：轻量全局环境桩（无需 npm、无需 esbuild 编译步骤）
// 注意：Node 21+ 的 globalThis.navigator 是只读 getter，必须用 Object.defineProperty 覆写！
globalThis.window = {
  location: {
    origin: "https://sandbox-challenge.local",
    pathname: "/api/v1/items",
    href: "https://sandbox-challenge.local/api/v1/items",
  },
  cryptoProfile: {
    saltPrefix: "maguire-js-v1",
    rounds: 3,
  },
};

Object.defineProperty(globalThis, "navigator", {
  value: {
    userAgent: "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36",
    platform: "MacIntel",
    language: "zh-CN",
    hardwareConcurrency: 8,
  },
  configurable: true,
  writable: true,
});

globalThis.screen = {
  width: 1440,
  height: 900,
  colorDepth: 24,
};
