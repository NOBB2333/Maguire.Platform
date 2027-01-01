// 场景 A（零构建纯 JS 签名挑战）：直接依赖 Node 内置 crypto + 同目录 env.js
const crypto = require("node:crypto");
require("./env.js");

function canonicalizeParams(params) {
  const entries = Object.entries(params || {})
    .filter(([, v]) => v !== undefined && v !== null)
    .sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0));
  return entries.map(([k, v]) => `${k}=${String(v)}`).join("&");
}

module.exports.sign = async function sign(input) {
  const path = String(input.path || globalThis.window.location.pathname);
  const ts = Number(input.timestampMs || Date.now());
  const nonce = String(input.nonce || "000000");
  const delayMs = Math.max(0, Math.min(2500, Number(input.delayMs || 0)));
  const canonicalQuery = canonicalizeParams(input.params);

  // 可选演示延时：仅用于观察实时 Node 槽位与 02-quota 全景图，默认 0 ms 不影响单次测试速度
  if (delayMs > 0) {
    await new Promise((resolve) => setTimeout(resolve, delayMs));
  }

  const envFingerprint = [
    globalThis.navigator.platform,
    globalThis.navigator.language,
    globalThis.navigator.hardwareConcurrency,
    `${globalThis.screen.width}x${globalThis.screen.height}x${globalThis.screen.colorDepth}`,
  ].join("|");

  const envDigest = crypto.createHash("sha256").update(envFingerprint).digest("hex").slice(0, 16);
  const secretKey = `${globalThis.window.cryptoProfile.saltPrefix}:${envDigest}`;

  // 模拟多轮哈希链签名（类似常见前端参数签名挑战）
  let acc = `${path}|${canonicalQuery}|${ts}|${nonce}|${envDigest}`;
  for (let i = 0; i < globalThis.window.cryptoProfile.rounds; i++) {
    acc = crypto.createHmac("sha256", secretKey).update(`${i}:${acc}`).digest("hex");
  }

  return {
    path,
    timestampMs: ts,
    nonce,
    canonicalQuery,
    envDigest,
    signature: acc,
    token: `v1.${envDigest}.${ts}.${nonce}.${acc.slice(0, 24)}`,
  };
};
