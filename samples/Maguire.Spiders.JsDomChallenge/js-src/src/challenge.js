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
