import { readFileSync, writeFileSync } from "node:fs";
import { boxelAddressOf, normalizedName } from "./dist/galaxy-runtime-model.js";
import { isExcludedSystemAddress } from "./dist/system-address-exclusions.js";
import {
    Writer, crc32, decodeGalaxyRuntimeData, writeResources, writeAuxiliaryDensity, writeCollection,
    writeInfluenceVolume, writeNamedRegion, writeAuthoredSystem,
    writePlacementPrefix, writeProceduralNameOverride
} from "./dist/galaxy-runtime-data.js";

const input = readFileSync("pege-runtime.bin");
if (input.readUInt32LE(8) !== 10) throw new Error("Expected format-10 PEGE data");
const data = decodeGalaxyRuntimeData(input);
const payload = new Writer();
writeResources(payload, data);
writeAuxiliaryDensity(payload, data.resources.auxiliaryDensity);
writeCollection(payload, data.influenceVolumes, writeInfluenceVolume);
writeCollection(payload, data.namingRegions, writeNamedRegion);

// Index only placement and names. Stellar trees, companions and primaries stay out of the library.
const boxels = new Map();
const names = new Map();
const collections = {
    compiledSystems: (writer, record) => {
        writer.u64(record.systemAddress);
        record.localFixedXyz.forEach(value => writer.i32(value));
        writer.u64(record.consumedBudget);
    },
    authoredSystems: writeAuthoredSystem,
    compiledPlacementPrefixes: writePlacementPrefix,
    proceduralNameOverrides: writeProceduralNameOverride
};
for (const field of Object.keys(collections)) {
    for (const record of data[field]) {
        const id = record.boxelAddress ?? boxelAddressOf(record.systemAddress);
        if (!boxels.has(id)) boxels.set(id, {});
        const group = boxels.get(id);
        group[field] ??= [];
        group[field].push(record);
        if (record.name !== undefined && !isExcludedSystemAddress(record.systemAddress)) {
            const key = normalizedName(record.name);
            if (!names.has(key)) names.set(key, []);
            names.get(key).push(record.systemAddress);
        }
    }
}

function writeIndex(entries, writeEntry) {
    const records = new Writer();
    payload.u32(entries.size);
    let offset = 0;
    for (const key of [...entries.keys()].sort((a, b) => a < b ? -1 : 1)) {
        const entry = new Writer();
        writeEntry(entry, key, entries.get(key));
        const bytes = entry.finish();
        payload.u32(offset);
        records.raw(bytes);
        offset += bytes.length;
    }
    payload.u32(offset);
    payload.raw(records.finish());
}

writeIndex(boxels, (entry, id, group) => {
    entry.u64(id);
    for (const [field, write] of Object.entries(collections))
        writeCollection(entry, group[field] ?? [], write);
});
writeIndex(names, (entry, name, addresses) => {
    entry.string(name);
    writeCollection(entry, addresses, (writer, id) => writer.u64(id));
});
const bytes = payload.finish();
const checksum = Buffer.alloc(4);
checksum.writeUInt32LE(crc32(bytes));
writeFileSync("galaxy.bin", Buffer.concat([checksum, bytes]));
