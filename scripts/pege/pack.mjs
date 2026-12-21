import { readFileSync, writeFileSync } from "node:fs";
import { boxelAddressOf, normalizedName } from "./dist/galaxy-runtime-model.js";
import { isExcludedSystemAddress } from "./dist/system-address-exclusions.js";
import {
    Writer, crc32, decodeGalaxyRuntimeData, writeResources, writeAuxiliaryDensity, writeCollection,
    writeInfluenceVolume, writeNamedRegion, writeCompiledSystem, writeAuthoredSystem,
    writePlacementPrefix, writeProceduralNameOverride
} from "./dist/galaxy-runtime-data.js";

const input = readFileSync(process.argv[2]);
if (input.readUInt32LE(8) !== 9) throw new Error("Expected format-9 PEGE data");
const data = decodeGalaxyRuntimeData(input);
const payload = new Writer();
writeResources(payload, data);
writeAuxiliaryDensity(payload, data.resources.auxiliaryDensity);
writeCollection(payload, data.influenceVolumes, writeInfluenceVolume);
writeCollection(payload, data.namingRegions, writeNamedRegion);

// Index only the catalog inputs used by compact generation and name resolution.
const boxels = new Map();
const names = new Map();
const collections = {
    compiledSystems: (writer, record) => writeCompiledSystem(writer, { ...record, stellarPrimary: undefined }),
    authoredSystems: writeAuthoredSystem,
    compiledPlacementPrefixes: writePlacementPrefix,
    proceduralNameOverrides: writeProceduralNameOverride
};
for (const field of Object.keys(collections)) {
    for (const record of data[field]) {
        const id = record.boxelAddress ?? boxelAddressOf(record.systemAddress);
        if (!boxels.has(id)) boxels.set(id, {});
        (boxels.get(id)[field] ??= []).push(record);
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
    for (const key of [...entries.keys()].sort((a, b) => a < b ? -1 : a > b ? 1 : 0)) {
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
