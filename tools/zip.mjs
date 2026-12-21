// Writes a ZIP file that is the same, byte for byte, whenever its contents are the same: entries are
// sorted by name and carry no time of their own. Used by the packing scripts next to this file.

import zlib from 'node:zlib';

const crcTable = Array.from({ length: 256 }, (_, n) => {
    let c = n;

    for (let k = 0; k < 8; k++)
        c = c & 1 ? 0xEDB88320 ^ (c >>> 1) : c >>> 1;

    return c >>> 0;
});

function crc32(bytes) {
    // Node.js has this built in from 20.15 on, and far faster.
    if (zlib.crc32)
        return zlib.crc32(bytes) >>> 0;

    let c = 0xFFFFFFFF;

    for (const byte of bytes)
        c = crcTable[(c ^ byte) & 0xFF] ^ (c >>> 8);

    return (c ^ 0xFFFFFFFF) >>> 0;
}

// 1 January 1980, the earliest date the format can hold, for every entry.
const dosTime = 0;
const dosDate = 0x21;

const deflated = 8;
const namesAreUtf8 = 0x0800;

/**
 * Packs files into a ZIP file.
 * @param {Map<string, Buffer>} entries What each file holds, by its name in the ZIP (folders separated by "/").
 * @param {(name: string, content: Buffer) => void} [onEntry] Called for each file as it is packed.
 * @returns {Buffer} The ZIP file.
 */
export function zip(entries, onEntry) {
    const localParts = [];
    const centralParts = [];
    let offset = 0;

    for (const name of [...entries.keys()].sort()) {
        const content = entries.get(name);
        const packed = zlib.deflateRawSync(content, { level: 9 });
        const nameBytes = Buffer.from(name, 'utf8');
        const crc = crc32(content);

        const local = Buffer.alloc(30);
        local.writeUInt32LE(0x04034B50, 0);
        local.writeUInt16LE(20, 4);
        local.writeUInt16LE(namesAreUtf8, 6);
        local.writeUInt16LE(deflated, 8);
        local.writeUInt16LE(dosTime, 10);
        local.writeUInt16LE(dosDate, 12);
        local.writeUInt32LE(crc, 14);
        local.writeUInt32LE(packed.length, 18);
        local.writeUInt32LE(content.length, 22);
        local.writeUInt16LE(nameBytes.length, 26);
        local.writeUInt16LE(0, 28);

        const central = Buffer.alloc(46);
        central.writeUInt32LE(0x02014B50, 0);
        central.writeUInt16LE(20, 4);
        central.writeUInt16LE(20, 6);
        central.writeUInt16LE(namesAreUtf8, 8);
        central.writeUInt16LE(deflated, 10);
        central.writeUInt16LE(dosTime, 12);
        central.writeUInt16LE(dosDate, 14);
        central.writeUInt32LE(crc, 16);
        central.writeUInt32LE(packed.length, 20);
        central.writeUInt32LE(content.length, 24);
        central.writeUInt16LE(nameBytes.length, 28);
        central.writeUInt32LE(offset, 42);

        localParts.push(local, nameBytes, packed);
        centralParts.push(central, nameBytes);
        offset += local.length + nameBytes.length + packed.length;

        onEntry?.(name, content);
    }

    const centralSize = centralParts.reduce((sum, part) => sum + part.length, 0);
    const end = Buffer.alloc(22);

    end.writeUInt32LE(0x06054B50, 0);
    end.writeUInt16LE(entries.size, 8);
    end.writeUInt16LE(entries.size, 10);
    end.writeUInt32LE(centralSize, 12);
    end.writeUInt32LE(offset, 16);

    return Buffer.concat([...localParts, ...centralParts, end]);
}
