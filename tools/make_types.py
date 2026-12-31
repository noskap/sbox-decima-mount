"""Makes Code/Generated/TypeTables.cs: how the objects in each game's files are laid out.

Sources are the type dumps shipped with Decima Workshop (Death Stranding Director's Cut) and Odradek (Death Stranding 2),
both GPL-3.0. Each type becomes one line with its fields in the order they are stored, which is that of their offsets in
memory after the engine's own unstable quicksort:

    name|hash of the type in hex, or empty|b when the type reads extra data itself|field:kind field:kind ...

Kinds: a number type, "str", "wstr", "hash" (a stored string hash), "ref" (Ref, cptr, WeakPtr), "sref" (StreamingRef),
"uref" (UUIDRef), "@Type" (that type's fields in place), "[kind" (a count, then so many) and "{kind" (the same with a
checksum before each).
"""
import base64, gzip, json, os, re, struct, sys, zlib

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MASK = (1 << 64) - 1


def murmur3(data, seed=42):
    c1, c2 = 0x87C37B91114253D5, 0x4CF5AD432745937F
    rot = lambda x, r: ((x << r) | (x >> (64 - r))) & MASK
    h1 = h2 = seed
    whole = len(data) // 16 * 16
    for k1, k2 in struct.iter_unpack("<QQ", data[:whole]):
        h1 ^= rot(k1 * c1 & MASK, 31) * c2 & MASK
        h1 = (rot(h1, 27) + h2) * 5 + 0x52DCE729 & MASK
        h2 ^= rot(k2 * c2 & MASK, 33) * c1 & MASK
        h2 = (rot(h2, 31) + h1) * 5 + 0x38495AB5 & MASK
    tail = data[whole:]
    if len(tail) > 8:
        h2 ^= rot(int.from_bytes(tail[8:], "little") * c2 & MASK, 33) * c1 & MASK
    if tail:
        h1 ^= rot(int.from_bytes(tail[:8], "little") * c1 & MASK, 31) * c2 & MASK

    def mix(x):
        x ^= x >> 33
        x = x * 0xFF51AFD7ED558CCD & MASK
        x ^= x >> 33
        x = x * 0xC4CEB9FE1A85EC53 & MASK
        return x ^ x >> 33

    h1 ^= len(data)
    h2 ^= len(data)
    h1 = h1 + h2 & MASK
    h2 = h2 + h1 & MASK
    h1, h2 = mix(h1), mix(h2)
    h1 = h1 + h2 & MASK
    return h1, h2 + h1 & MASK


def quicksort(items, less):
    """The engine's quicksort: which of two fields at the same offset comes first depends on it."""

    def run(left, right, state):
        if left < right:
            state = (0x19660D * state + 0x3C6EF35F) & 0xFFFFFFFF
            pivot = (state >> 8) % (right - left)
            items[left + pivot], items[right] = items[right], items[left + pivot]
            start, end = left - 1, right
            while True:
                start += 1
                while start < end and less(items[start], items[right]):
                    start += 1
                end -= 1
                while end > start and less(items[right], items[end]):
                    end -= 1
                if start >= end:
                    break
                items[start], items[end] = items[end], items[start]
            items[start], items[right] = items[right], items[start]
            state = run(left, start - 1, state)
            state = run(start + 1, right, state)
        return state

    run(0, len(items) - 1, 0)
    return items


NUMBERS = {
    "bool": "u8", "int8": "i8", "uint8": "u8", "int16": "i16", "uint16": "u16", "wchar": "u16", "tchar": "u16", "int": "i32", "int32": "i32",
    "uint": "u32", "uint32": "u32", "ucs4": "u32", "int64": "i64", "uint64": "u64", "intptr": "i64", "uintptr": "u64", "uint128": "u128",
    "HalfFloat": "f16", "float": "f32", "double": "f64", "String": "str", "WString": "wstr", "StringHash": "hash", "MotionMatchingVecN": "vecn",
}
POINTERS = {"Ref": "ref", "cptr": "ref", "WeakPtr": "ref", "StreamingRef": "sref", "UUIDRef": "uref"}
ENUMS = {1: "i8", 2: "i16", 4: "i32"}


class Game1:
    """Death Stranding Director's Cut, from Decima Workshop's dump."""

    def __init__(self):
        path = "ref/decima-workshop/decima-model/src/main/resources/metadata/dsdc_types.json.gz"
        self.types = json.load(gzip.open(os.path.join(ROOT, path)))
        del self.types["$spec"]
        self.order = {}

    def classes(self):
        return [n for n, t in self.types.items() if t["type"] == "class"]

    def is_object(self, name):
        return name == "RTTIRefObject" or any(self.is_object(b["name"]) for b in self.types[name].get("bases", []))

    def binary(self, name):
        t = self.types[name]
        return "MsgReadBinary" in t.get("messages", []) or any(self.binary(b["name"]) for b in t.get("bases", []))

    def fields(self, name):
        if name not in self.order:
            found = []

            def collect(n, offset):
                for b in self.types[n].get("bases", []):
                    collect(b["name"], b["offset"] + offset)
                found.extend((m["offset"] + offset, m) for m in self.types[n].get("members", []))

            collect(name, 0)
            found = [f for f in found if not f[1]["flags"] & 2]
            self.order[name] = [m for _, m in quicksort(found, lambda a, b: a[0] < b[0])]
        return self.order[name]

    def kind(self, name):
        if name in NUMBERS:
            return NUMBERS[name]
        m = re.match(r"(\w+)<(.*)>$", name)
        if m:
            if m[1] in POINTERS:
                return POINTERS[m[1]]
            return ("{" if m[1] in ("HashMap", "HashSet") else "[") + self.kind(m[2])
        t = self.types[name]
        if t["type"] == "primitive":
            return NUMBERS[t["base"]]
        return ENUMS[t["size"]] if t["type"].startswith("enum") else "@" + name

    # The hash of a type is that of a description of it, which names its fields' types by their own hashes

    def full(self, name):
        m = re.match(r"(\w+)<(.*)>$", name)
        return m[1] + "_" + self.full(m[2]) if m else name

    def hash(self, name):
        done, pending = {}, set()

        def flags_of(n):
            if self.types[n]["flags"] & 0xFFF:
                return self.types[n]["flags"]
            return next((f for f in (flags_of(b["name"]) for b in self.types[n].get("bases", [])) if f > 0), 0)

        def bases(n, indent):
            t = self.types.get(n)
            if t is None or t["type"] != "class":
                return "  " * indent + self.full(n) + " 0 0\n"
            line = "  " * indent + "%s %X %X\n" % (n, t["version"], flags_of(n))
            return line + "".join(bases(b["name"], indent + 1) for b in t.get("bases", []))

        def text(low, high):
            return (low.to_bytes(8, "little") + high.to_bytes(8, "little")).hex()

        def nested(n):
            if n in pending:
                return text(*murmur3(("RTTIBinaryVersion: 2, Type: " + self.full(n)).encode()))
            return text(*of(n))

        def of(n):
            if n in done:
                return done[n]
            pending.add(n)
            s = "RTTIBinaryVersion: 2, Type: " + self.full(n) + "\n"
            t = self.types.get(n)
            if t and t["type"] == "class":
                for m in self.fields(n):
                    s += "Attr: %s %s %s %d\n" % (nested(m["type"]), m.get("category") or "(none)", m["name"], m["flags"] & 0xDEB)
            s += bases(n, 0)
            if t and t["type"].startswith("enum"):
                if t["type"] == "enum":
                    s += "Enum-Size: %d\n" % t["size"]
                for v in t["members"]:
                    s += "Enumeration-Value: %s %s\n" % (v["value"], v["name"])
            m = re.match(r"(\w+)<(.*)>$", n)
            if m and m[1] not in POINTERS:
                s += "Contained-Type: %s\n" % nested(m[2])
            pending.discard(n)
            done[n] = murmur3(s.encode())
            return done[n]

        return of(name)[0]


class Game2:
    """Death Stranding 2, from Odradek's dump."""

    def __init__(self):
        path = "ref/odradek/odradek-game-ds2/src/main/resources/types.json"
        self.types = json.load(open(os.path.join(ROOT, path), encoding="utf8"))
        self.order = {}

    def classes(self):
        return [n for n, t in self.types.items() if t["kind"] == "compound"]

    def is_object(self, name):
        return name == "RTTIRefObject" or any(self.is_object(b["type"]) for b in self.types[name].get("bases", []))

    def binary(self, name):
        t = self.types[name]
        return "MsgReadBinary" in t.get("messages", []) or any(self.binary(b["type"]) for b in t.get("bases", []))

    def fields(self, name):
        if name not in self.order:
            found = []

            def collect(n, offset):
                for b in self.types[n].get("bases", []):
                    collect(b["type"], b["offset"] + offset)
                found.extend((m["offset"] + offset, m) for m in self.types[n].get("attrs", []) if "name" in m)

            def less(a, b):
                if a[1].get("property"):
                    return bool(b[1].get("property")) and a[1]["name"] < b[1]["name"]
                return True if b[1].get("property") else a[0] < b[0]

            collect(name, 0)
            found = [f for f in found if not f[1]["flags"] & 2]
            self.order[name] = [m for _, m in quicksort(found, less)]
        return self.order[name]

    def kind(self, name):
        t = self.types[name]
        k = t["kind"]
        if k == "atom":
            return NUMBERS[t["base_type"]]
        if k.startswith("enum"):
            return ENUMS[t["size"]]
        if k == "pointer":
            return POINTERS[t["type"]]
        if k == "container":
            return ("{" if t["type"] in ("HashMap", "HashSet") else "[") + self.kind(t["item_type"])
        return "@" + name

    def hash(self, name):
        return murmur3(("00000001_" + name).encode())[0]


def table(game, wanted):
    lines, queue, seen = [], list(wanted), set(wanted)
    while queue:
        name = queue.pop()
        fields = []
        for m in game.fields(name):
            kind = game.kind(m["type"])
            fields.append(m["name"].replace(" ", "_") + ":" + kind)
            inner = kind.lstrip("[{")
            if inner.startswith("@") and inner[1:] not in seen:
                seen.add(inner[1:])
                queue.append(inner[1:])
        code = "%016x" % game.hash(name) if game.is_object(name) else ""
        lines.append("|".join((name, code, "b" if game.binary(name) else "", " ".join(fields))))
    lines.sort()
    return "\n".join(lines)


# The first game's objects carry their sizes, so any other type can be stepped over
DS1_WANTED = re.compile(
    r"^(StaticMeshResource|StaticMeshInstance|RegularSkinnedMeshResource|RegularSkinnedMeshResourceSkinInfo|LodMeshResource|MultiMeshResource"
    r"|PrimitiveResource|VertexArrayResource|IndexArrayResource|ShadingGroup|RenderEffectResource|TextureSet|Texture|TextureList"
    r"|SkinnedMeshIndexedJointBindings|SkinnedMeshJointBindings|SkinnedMeshBoneBindings|Skeleton|SkeletonHelpers|ModelPartResource"
    r"|ArtPartsSubModelResource|ArtPartsSubModelWithChildrenResource|ArtPartsDataResource|ArtPartsCoverModelResource|ArtPartsCoverAndAnimResource"
    r"|ArtPartsExtraResource|ArtPartsSubModelExtraResource|ArtPartsVariationResource|SkinnedModelResource|BodyVariant|DSPlayerBodyVariant"
    r"|PrefabResource|DSPrefabResource|PrefabInstance|ObjectCollection|PrefetchList|DestructibilityPart|DestructibilityPartStateResource|DataBufferResource"
    r"|DSRenderEffectSwapper|DSRenderEffectSwapperElement|DSUIUniformCustomizeResource|DSUIUniformCustomizeColorListResource"
    r"|Terrain|TerrainTileData|Level|LevelData|LevelDataGame|PlacementTile|PlacementLayer|PlacementLayerGroup|PlacementBakePrefabCollection"
    r"|PlacementBakeData|PlacementProceduralData|PlacementResourceRegister|StreamingTileResource|StreamingTileLODResource|StreamingTileStateResource"
    r"|TileBasedStreamingStrategyResource|DSTileBasedStreamingStrategyStreamingResource|WorldDataTextureMap|WorldDataGeneratedMap|WorldDataTextureMapEntry"
    r"|WorldDataPlacementMap|PhysicsCollisionResource|PhysicsCollisionInstance|PhysicsHeightMapOffsetCollisionResource|Scene|SceneResource"
    r"|WorldDataArea|MeshExportRegion|StaticMeshInstance)$"
)


def main():
    tables = {}
    one = Game1()
    tables["DeathStranding"] = table(one, [n for n in one.classes() if DS1_WANTED.match(n)])
    # Every other object's hash too, for the tools, which report what a file holds
    names = "\n".join("%016x %s" % (one.hash(n), n) for n in one.classes() if one.is_object(n)) if "--names" in sys.argv else None
    two = Game2()
    tables["DeathStranding2"] = table(two, [n for n in two.classes() if two.is_object(n)] + ["StreamingDataSource"])

    out = os.path.join(ROOT, "Code", "Generated")
    os.makedirs(out, exist_ok=True)
    with open(os.path.join(out, "TypeTables.cs"), "w", newline="\n") as f:
        f.write("// Made by tools/make_types.py. Don't edit.\nnamespace DecimaEngine.Formats\n{\n\tpublic static class TypeTables\n\t{\n")
        for name, text in tables.items():
            packer = zlib.compressobj(9, zlib.DEFLATED, -15)
            packed = base64.b64encode(packer.compress(text.encode()) + packer.flush()).decode()
            f.write('\t\tpublic const string %s = "%s";\n' % (name, packed))
            print("%s: %d types, %d KB, %d KB embedded" % (name, text.count("\n") + 1, len(text) >> 10, len(packed) >> 10))
        f.write("\t}\n}\n")
    if names:
        os.makedirs(os.path.join(ROOT, "build"), exist_ok=True)
        open(os.path.join(ROOT, "build", "ds1_names.txt"), "w").write(names)
        print("names:", names.count("\n") + 1)


main()
