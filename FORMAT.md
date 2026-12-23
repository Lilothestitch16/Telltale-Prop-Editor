# The .prop format (MSV6)

All numbers are little-endian. Offsets are those of `sk54_kenny203.prop` (771 bytes).

## Header

| Offset | Type | Value | Meaning |
|---|---|---|---|
| 0x00 | char[4] | `6VSM` | "MSV6" reversed |
| 0x04 | u32 | 0x2B3 | Size of the default section (everything after the header) |
| 0x08 | u32 | 0 | Size of the debug section |
| 0x0C | u32 | 0 | Size of the async section |
| 0x10 | u32 | 5 | Number of class versions |
| 0x14 | {u64, u32}[5] | | CRC64 of the class name, CRC32 of its layout |

The five classes are PropertySet, Flags, Symbol, Color and AnimOrChore. Vector3 is used in the file but is not listed.

A section size with the top bit set means the section is compressed.

## Names

CRC64, polynomial `42F0E1EBA9EA3693`, most significant bit first, initial value 0, no final XOR, computed over the lower-cased name.
`bool` gives `9004C5587575D6C0`.

## PropertySet

    i32  version            2
    u32  flags              0x100 in this file; 0x400 = an embedded parent set follows the properties
    u32  block size         includes these four bytes
    u32  parent count
    u64  parents[]          hashes of .prop file names; missing properties are inherited from them
    u32  type count
    for each type:
        u64  type           CRC64 of the type name
        u32  property count
        for each property (sorted by key):
            u64  key        CRC64 of the property name
            ...  value      no size is stored

## Values

| Type | Encoding |
|---|---|
| bool | one byte, ASCII `'0'` or `'1'` |
| String | u32 length, then the characters, no terminator |
| Symbol, Handle<...> | u64 hash of the name |
| Vector3, Color | 3 or 4 floats |
| Enum classes | i32 |
| DCArray<T> | u32 count, then the elements |
| Map<K,V> | u32 count, then key and value pairs |
| Other classes | their members in order |

A class member whose type is "blocked" has a u32 size in front that includes itself. AnimOrChore is two blocked handles: `0C 00 00 00` + hash, twice.

## Class layout CRC32

Standard CRC32 over: i32 (-1 if the class is blocked, else 0), then for each serialized member: name, u64 type hash, u8 blocked.
Every class layout in `data/types.txt` reproduces the CRC32 used by at least one MSV6 game.

## What sk54_kenny203.prop contains

| Property | Type | Value |
|---|---|---|
| (parent) | | character.prop |
| Mesh sk54_kenny203_body - Visible | bool | true |
| Mesh sk54_kenny203_head - Visible | bool | true |
| Mesh sk54_kenny203_headBandaged - Visible | bool | false |
| Mesh sk54_kenny203_headNoHatBandaged - Visible | bool | false |
| Mesh sk54_kenny203_headOrbitDamageC - Visible | bool | false |
| Mesh sk54_kenny203_headNoHatOrbitDamageC - Visible | bool | false |
| Useable - Name | String | kenny |
| Extents Max | Vector3 | 0.25, 1.875, 0.2 |
| Speaker - Subtitle Color | Color | 0.655, 0.922, 0.451, 1 |
| Walk Animation - Idle Face | AnimOrChore | kenny200_face_default.chore |
| Walk Animation - Idle | AnimOrChore | sk54_idle_kenny200StandA.chore |
| Walk Animation - Forward | AnimOrChore | sk54_move_kennyWalk.chore |
| Phoneme Table | Handle | sk54_kenny202.ptable |
| D3D Mesh List | DCArray | the six meshes above |
| Skeleton File | Handle | sk54_kenny203.skl |
| States | Map | bloody, guts, headDamageA, headDamageB: one texture each, listed below |

The states:

| State | Texture property | Texture |
|---|---|---|
| bloody | sk54_kenny202_body - Diffuse Texture | sk54_kenny203_bodyCarverBlood.d3dtx |
| guts | sk54_kenny202_body - Diffuse Texture | sk54_kenny203_bodyGuts.d3dtx |
| headDamageA | sk54_kenny202_head - Diffuse Texture | sk54_kenny203_headOrbitDamageA.d3dtx |
| headDamageB | sk54_kenny202_head - Diffuse Texture | sk54_kenny203_headOrbitDamageB.d3dtx |

A texture property is named `<material> - Diffuse Texture`. This model still uses the materials of the episode 2 model (kenny202).
Every hash in the file now has a name.
