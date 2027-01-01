// 由 js-src/build.mjs 预构建的零 node_modules 制品（ADR-0018 场景 B）
"use strict";
const crypto = require("node:crypto");
// 教学用浏览器原型链补环境桩（零第三方站点代码）：
// 演示常见 JS 补环境练习题考察点：
// 1. EventTarget -> Node -> Element -> HTMLElement -> HTMLCanvasElement 原型链
// 2. Object.prototype.toString.call(document) === "[object HTMLDocument]"
// 3. Function.prototype.toString.call(nativeFn) 返回 "[native code]"（使用 WeakMap 注册表，防止只改 fn.toString 被识别）
// 4. navigator.webdriver === false、screen、document.cookie（仅内存中测试用隔离值）
const _nativeFnStrings = new WeakMap();
const _origFnToString = Function.prototype.toString;
function _patchedFnToString() {
  if (_nativeFnStrings.has(this)) {
    return _nativeFnStrings.get(this);
  }
  return _origFnToString.call(this);
}
_nativeFnStrings.set(_patchedFnToString, "function toString() { [native code] }");
Object.defineProperty(Function.prototype, "toString", {
  value: _patchedFnToString,
  configurable: true,
  writable: true,
});

function makeNative(fn, name) {
  const nativeStr = `function ${name}() { [native code] }`;
  Object.defineProperty(fn, "name", { value: name, configurable: true });
  _nativeFnStrings.set(fn, nativeStr);
  return fn;
}

class EventTarget {}
class Node extends EventTarget {}
class Element extends Node {}
class HTMLElement extends Element {}
class HTMLCanvasElement extends HTMLElement {
  constructor() {
    super();
    this.width = 300;
    this.height = 150;
  }
  getContext(type) {
    if (type !== "2d") return null;
    return {
      fillStyle: "#000000",
      font: "14px Arial",
      fillRect: makeNative(() => {}, "fillRect"),
      fillText: makeNative(() => {}, "fillText"),
    };
  }
  toDataURL(mimeType = "image/png") {
    const sig = crypto
      .createHash("sha256")
      .update(`${mimeType}|${this.width}x${this.height}|maguire-canvas-shim`)
      .digest("base64");
    return `data:${mimeType};base64,${sig}`;
  }
}

Object.defineProperty(HTMLCanvasElement.prototype, Symbol.toStringTag, {
  value: "HTMLCanvasElement",
});

class HTMLDocument extends Node {
  constructor() {
    super();
    this._cookie = "";
    this.title = "Maguire JS DOM Challenge";
    this.referrer = "";
    this.readyState = "complete";
  }
  get cookie() { return this._cookie; }
  set cookie(val) {
    const pair = String(val).split(";")[0].trim();
    if (!pair) return;
    const eq = pair.indexOf("=");
    if (eq <= 0) return;
    const name = pair.slice(0, eq).trim();
    const map = new Map();
    for (const part of this._cookie.split(";")) {
      const p = part.trim();
      if (!p) continue;
      const i = p.indexOf("=");
      if (i > 0) map.set(p.slice(0, i).trim(), p);
    }
    map.set(name, pair);
    this._cookie = Array.from(map.values()).join("; ");
  }
}
Object.defineProperty(HTMLDocument.prototype, Symbol.toStringTag, {
  value: "HTMLDocument",
});
HTMLDocument.prototype.createElement = makeNative(function createElement(tag) {
  const name = String(tag || "").toLowerCase();
  if (name === "canvas") return new HTMLCanvasElement();
  return new HTMLElement();
}, "createElement");

function createBrowserEnv() {
  const document = new HTMLDocument();
  const navigator = {
    userAgent: "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36",
    platform: "MacIntel",
    language: "zh-CN",
    languages: ["zh-CN", "zh", "en-US"],
    webdriver: false,
    hardwareConcurrency: 8,
    deviceMemory: 8,
  };
  const screen = { width: 1440, height: 900, availWidth: 1440, availHeight: 875, colorDepth: 24, pixelDepth: 24 };
  const window = {
    document,
    navigator,
    screen,
    innerWidth: 1440,
    innerHeight: 820,
    devicePixelRatio: 2,
    location: { origin: "https://dom-challenge.local", pathname: "/verify", href: "https://dom-challenge.local/verify" },
    btoa: makeNative((s) => Buffer.from(String(s), "binary").toString("base64"), "btoa"),
    atob: makeNative((s) => Buffer.from(String(s), "base64").toString("binary"), "atob"),
  };
  return { window, document, navigator, screen, EventTarget, Node, Element, HTMLElement, HTMLCanvasElement, HTMLDocument };
}

// 教学用补环境自检挑战：校验原型链、toStringTag、[native code]、navigator/screen 及 Canvas 指纹并签发令牌
async function solveChallenge(input) {
  const delayMs = Math.max(0, Math.min(2500, Number(input.delayMs || 0)));
  if (delayMs > 0) {
    await new Promise((resolve) => setTimeout(resolve, delayMs));
  }

  const env = createBrowserEnv();
  const { window, document, navigator, screen, EventTarget, Node, Element, HTMLElement, HTMLCanvasElement } = env;

  const canvas = document.createElement("canvas");
  const ctx = canvas.getContext("2d");
  ctx.fillStyle = "#123456";
  ctx.fillRect(0, 0, 120, 40);
  ctx.fillText(String(input.nonce || "challenge"), 8, 24);
  const canvasUrl = canvas.toDataURL("image/png");

  document.cookie = `challenge_nonce=${String(input.nonce || "0000")}; path=/`;

  const checks = {
    proto_event_target: canvas instanceof EventTarget,
    proto_node: canvas instanceof Node,
    proto_element: canvas instanceof Element,
    proto_html_element: canvas instanceof HTMLElement,
    proto_canvas: canvas instanceof HTMLCanvasElement,
    doc_tostring_tag: Object.prototype.toString.call(document) === "[object HTMLDocument]",
    canvas_tostring_tag: Object.prototype.toString.call(canvas) === "[object HTMLCanvasElement]",
    native_create_element: Function.prototype.toString.call(document.createElement).includes("[native code]"),
    native_btoa: Function.prototype.toString.call(window.btoa).includes("[native code]"),
    webdriver_false: navigator.webdriver === false,
    screen_consistent: screen.width >= window.innerWidth && screen.height >= window.innerHeight,
    cookie_jar_rw: document.cookie.includes("challenge_nonce="),
  };

  const entries = Object.entries(checks);
  const passedCount = entries.filter(([, ok]) => ok).length;
  const fingerprintRaw = [
    navigator.platform,
    navigator.hardwareConcurrency,
    `${screen.width}x${screen.height}`,
    canvasUrl.slice(-24),
    String(input.nonce || "0000"),
    String(input.timestampMs || 0),
  ].join("|");
  const fingerprintHash = crypto.createHash("sha256").update(fingerprintRaw).digest("hex");
  const encodedPayload = window.btoa(`${input.nonce || "0000"}:${passedCount}/${entries.length}:${fingerprintHash.slice(0, 16)}`);

  return {
    allPassed: passedCount === entries.length,
    passedCount,
    totalChecks: entries.length,
    failedChecks: entries.filter(([, ok]) => !ok).map(([k]) => k),
    fingerprintHash,
    challengeToken: `dom-v1.${encodedPayload}`,
    checks,
  };
}

module.exports.solveChallenge = solveChallenge;

