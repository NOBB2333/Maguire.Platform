// 演示开发机侧构建脚本：把 js-src/src/* 合并打包为无 node_modules 的单文件 js/challenge/bundle.cjs
// 生产有 npm 依赖时，可将本脚本替换为：esbuild src/challenge.js --bundle --platform=node --format=cjs --outfile=../js/challenge/bundle.cjs
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const domShim = fs.readFileSync(path.join(here, "src", "dom-shim.js"), "utf8");
const challenge = fs.readFileSync(path.join(here, "src", "challenge.js"), "utf8");

const outDir = path.resolve(here, "..", "js", "challenge");
fs.mkdirSync(outDir, { recursive: true });
const outFile = path.join(outDir, "bundle.cjs");

const banner = [
  "// 由 js-src/build.mjs 预构建的零 node_modules 制品（ADR-0018 场景 B）",
  "\"use strict\";",
  "const crypto = require(\"node:crypto\");",
  "",
].join("\n");

fs.writeFileSync(outFile, `${banner}${domShim}\n${challenge}\n`, "utf8");
fs.writeFileSync(path.join(outDir, "package.json"), "{ \"type\": \"commonjs\" }\n", "utf8");
console.log(`Built ${outFile} (${fs.statSync(outFile).size} bytes)`);
