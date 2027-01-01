// Reduce the bundled engine to boxel placement and names. System contents never reach the library.
// Placement keeps one stellar helper: some high-mass records take a system number without adding a system.
import { readFileSync, readdirSync, writeFileSync } from "node:fs";

const enginePath = "dist/galaxy-system-engine.js";
let engine = readFileSync(enginePath, "utf8");
const members = new Map(
    [...engine.matchAll(/^ {4}(?:get )?(#?\w+)\(.*\) \{\n[^]*?^ {4}\}\n/gm)].map(match => [match[1], match[0]])
);
const kept = new Set([
    "constructor", "generateBoxelCompact", "previewSystemNameLocations", "displayNameForResolvedSystem"
]);
for (const name of kept)
    for (const [, reference] of members.get(name).matchAll(/this\.(#?\w+)/g))
        if (members.has(reference)) kept.add(reference);
for (const [name, source] of members)
    if (!kept.has(name)) engine = engine.replace(source, () => "");
engine = engine
    .replace(/^ {8}(?![ }]).*(?:\n(?: {9}.*| {8}\}))*\n/gm, statement => {
        return /dataset\.compiled\w*Stellar/.test(statement) ? "" : statement;
    })
    .replace(/^ {4}#\w*Stellar\w*(?: = .*)?;\n/gm, "");
writeFileSync(enginePath, engine);

// Failures reach the caller as a null result, so their descriptions serve no purpose here.
// Enumerations describe star properties and rendering, and esbuild cannot tell that they are unused.
for (const file of readdirSync("dist"))
    writeFileSync(`dist/${file}`, readFileSync(`dist/${file}`, "utf8")
        .replace(/(throw new \w+)\(.*\);$/gm, "$1();")
        .replace(/^export var (\w+);\n\(function \(\1\) \{\n[^]*?^\}\)\(.*\);$/gm, "export const $1 = {};"));

// Every property is renamed except the runtime's own and the names shared with predict.c and SrvSurvey.
const reserved = new Set(["next", "value", "done", "index", "createPredictor", "payloadCrc", "Complete", "Systems",
    "System", "Name", "SystemAddress", "Position", "X", "Y", "Z"]);
for (const name of Object.getOwnPropertyNames(globalThis)) {
    reserved.add(name);
    if (!/^[A-Z]/.test(name)) continue;
    for (const owner of [globalThis[name], globalThis[name].prototype])
        for (const property of Object.getOwnPropertyNames(owner ?? {})) reserved.add(property);
}
for (const property of Object.getOwnPropertyNames(Object.getPrototypeOf(Uint8Array.prototype))) reserved.add(property);
writeFileSync("reserved.txt", `^(${[...reserved].filter(name => /^\w+$/.test(name)).join("|")})$`);
