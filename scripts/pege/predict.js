import { Pege, parentBoxelAddress } from "./dist/runtime-index.js";
import { boxelAddressOf, normalizedName } from "./dist/galaxy-runtime-model.js";
import {
    Reader, readResources, readAuxiliaryDensity, readCollection, readInfluenceVolume, readNamedRegion,
    readAuthoredSystem, readPlacementPrefix, readProceduralNameOverride
} from "./dist/galaxy-runtime-data.js";

// QuickJS sign-extends values whose unsigned width matches its 64-bit limb.
const asUintN = BigInt.asUintN;
BigInt.asUintN = (bits, value) => bits === 64 ? value & 0xffffffffffffffffn : asUintN(bits, value);
globalThis.TextDecoder = class {
    decode(bytes) {
        return decodeURIComponent(Array.from(bytes, byte => "%" + byte.toString(16).padStart(2, "0")).join(""));
    }
};

function readIndex(reader, readKey) {
    const count = reader.u32();
    const offsets = reader.raw(count * 4);
    const index = new DataView(offsets.buffer, offsets.byteOffset, offsets.length);
    const records = reader.raw(reader.u32());
    return target => {
        let low = 0, high = count;
        while (low < high) {
            const mid = (low + high) >>> 1;
            const entry = new Reader(records.subarray(index.getUint32(mid * 4, true)));
            const key = readKey(entry);
            if (key === target) return entry;
            if (key < target) low = mid + 1;
            else high = mid;
        }
    };
}

function readCompiledSystem(reader) {
    return {
        systemAddress: reader.u64(),
        localFixedXyz: [reader.i32(), reader.i32(), reader.i32()],
        consumedBudget: reader.u64()
    };
}

globalThis.createPredictor = data => {
    const reader = new Reader(new Uint8Array(data));
    if (reader.u32() !== globalThis.payloadCrc) throw new Error("PEGE checksum mismatch");
    const resources = readResources(reader);
    resources.auxiliaryDensity = readAuxiliaryDensity(reader);
    const shared = {
        resources,
        influenceVolumes: readCollection(reader, "volumes", readInfluenceVolume),
        namingRegions: readCollection(reader, "regions", readNamedRegion)
    };
    const boxels = readIndex(reader, entry => entry.u64());
    const names = readIndex(reader, entry => entry.string());
    const base = new Pege({ ...shared, compiledSystems: [], authoredSystems: [] });
    let lastBoxel, lastEngine;

    function engineFor(address) {
        const groups = [];
        let nearest;
        for (let id = boxelAddressOf(address); id !== undefined; id = parentBoxelAddress(id)) {
            const group = boxels(id);
            if (!group) continue;
            // The nearest indexed boxel determines the entire catalog lineage.
            nearest ??= id;
            if (nearest === lastBoxel) return lastEngine;
            groups.push(group);
        }
        if (!groups.length) return base;
        lastEngine = new Pege({
            ...shared,
            compiledSystems: groups.flatMap(g => readCollection(g, "systems", readCompiledSystem)),
            authoredSystems: groups.flatMap(g => readCollection(g, "authored", readAuthoredSystem)),
            compiledPlacementPrefixes: groups.flatMap(g => readCollection(g, "prefixes", readPlacementPrefix)),
            proceduralNameOverrides: groups.flatMap(g => readCollection(g, "names", readProceduralNameOverride))
        });
        lastBoxel = nearest;
        return lastEngine;
    }

    return (address, name, search) => {
        const locate = !address;
        if (!address) {
            const matches = new Set(base.previewSystemNameLocations(name).map(c => c.systemAddress));
            const entry = names(normalizedName(name));
            if (entry) for (const id of readCollection(entry, "addresses", r => r.u64())) matches.add(id);
            if (matches.size !== 1) return search ? "{}" : null;
            address = matches.values().next().value;
        }
        const galaxy = engineFor(address);
        const box = galaxy.generateBoxelCompact(address);
        const Complete = box.populationComplete && !box.unresolved.length;
        if (search) {
            // A name preview only locates a candidate. Verify it against actual placements.
            // Within one ID64 boxel the lowest address has the lowest system number.
            let first;
            for (const system of box.systems) {
                const id = system.systemAddress ?? system.system.systemAddress;
                if (locate ? id !== address : first && id >= first.id) continue;
                first = { id, pos: system.position?.starPosXyz ?? system.system.starPosXyz };
            }
            if (!first) return JSON.stringify({ Complete });
            const { id, pos } = first;
            const display = galaxy.displayNameForResolvedSystem(id, pos);
            if (locate && normalizedName(display.name) !== normalizedName(name)) return "{}";
            const [X, Y, Z] = pos;
            return JSON.stringify({ Complete, System: {
                Name: display.name, SystemAddress: id.toString(), Position: { X, Y, Z }
            } });
        }
        const Systems = {};
        for (const system of box.systems) {
            const id = system.systemAddress ?? system.system.systemAddress;
            const pos = system.position?.starPosXyz ?? system.system.starPosXyz;
            const display = galaxy.displayNameForResolvedSystem(id, pos);
            Systems[id] = display.source === "procedural-sector" ? null : display.name;
        }
        return JSON.stringify({ Complete, Systems });
    };
};
