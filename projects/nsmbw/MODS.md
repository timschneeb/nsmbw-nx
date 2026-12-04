# Adding a mod to the Switch port

This is the end-to-end recipe for turning an NSMBW mod into a Switch product in this repository.
It covers the Riivolution-pack mods (Newer, Holiday Special, Falling Leaf, Another, Summer Sun) and
the full translated builds (the base game and Newer), plus the launcher metadata and the shader
caches.

Read [`BUILDING.md`](BUILDING.md) first. You still need your own USA `SMNE01` revision 1 disc
extracted with Dolphin's **Extract Entire Disc**, devkitPro, CMake, Ninja, Python 3 and the .NET 8
SDK.

## 1. Which shape is the mod?

There are two supported shapes.

| Shape | What it looks like | Examples | Translation input |
| --- | --- | --- | --- |
| Pack mod | `riivolution/*.xml`, a pack folder with `Loader.bin` and `NewerRes/DLCode<region>_<n>.bin` | Holiday Special, Falling Leaf, Another, Summer Sun | the pack's loader and DLCode, applied to the clean USA `main.dol` |
| Full translation | a patched `main.dol` with its own code and usually a different disc ID | Newer Super Mario Bros. Wii | the mod's patched `main.dol` and prelinked REL |

Most standalone mods are pack mods. They run over the vanilla `SMNE01` data and only add their own
files and a small loader/DLCode blob. A full translation is only needed when the mod replaces the
game's executable wholesale.

The port is USA-only. The runtime hooks USA revision 1 addresses, so a European, Japanese or Korean
pack is not a drop-in. Use the USA entry from the pack's XML (`variant US_1`).

## 2. Read the pack

Extract the mod and find its Riivolution XML. The important parts are:

- `<patch root="/...">`: the folder that holds the pack's files. In Summer Sun it is `SumSun`.
- `<memory valuefile="...">`: the pack's loader. In a Newer-style pack it is `Loader.bin`, written
  to `0x80001800`.
- `<memory offset="..." value="..." original="...">`: memory patches. The prelink tool applies the
  entries whose `original` bytes match the clean USA `main.dol`, and skips the other regions.
- The save-name patch: eight ASCII bytes. Summer Sun's `4E6572536D536E` is `NerSmSn`.
- The file and folder patches: these are the pack's assets. The RomFS image must contain the paths
  the XML names.

### Case-sensitive paths

The Switch RomFS is case-sensitive. Old Windows-era packs often do not match their own XML. Summer
Sun is an example:

- the XML uses `EU/EngEu/Message` and `EU/EngEu/staffroll`, but the archive has `EU/EngEU/...`;
- the XML uses `Sound`, but the archive has `sound`.

If the paths do not match, the runtime logs a skipped mapping, the game still boots, and the custom
messages, staffroll or music are silently missing. Normalize the extracted copy before packing:

```bash
cp -a Newer_Summer_Sun_1.12 summersun-pack
mv summersun-pack/SumSun/EU/EngEU summersun-pack/SumSun/EU/EngEu
mv summersun-pack/SumSun/sound summersun-pack/SumSun/Sound
```

Then check every `<folder external="...">` against the extracted tree:

```python
import xml.etree.ElementTree as ET
from pathlib import Path

root = Path("summersun-pack")
tree = ET.parse(root / "riivolution/SumSun.xml")
for patch in tree.getroot().iter("patch"):
    base = root / (patch.get("root") or ".").lstrip("/")
    for folder in patch.findall("folder"):
        external = folder.get("external")
        if external and not (base / external).exists():
            print("missing:", external)
```

A missing folder is skipped by the runtime. Some packs reference folders they do not ship, such as
Summer Sun's `Effect`; that is harmless. A missing `Message` or `Sound` folder usually means a case
mismatch.

## 3. Pack-mod walkthrough

The commands below use Summer Sun. Replace the names for another mod.

### 3.1 Prelink the pack

```bash
python3 projects/nsmbw/tools/newer_pack_prelink.py /tmp/opencode/summersun-pack \
  /home/tim/Development/game /home/tim/Development/game-summersun \
  --pack-folder SumSun --xml riivolution/SumSun.xml --no-newer-fixes
```

The two positional paths are the clean `SMNE01` folder and the output folder. The tool:

- applies the XML's memory patches;
- adds `Loader.bin` as a third text section at `0x80001800`;
- prelinks the REL and appends the DLCode blob at `0x80DF8FC0`;
- writes `main.dol`, `nsmbw_linked.rel`, `MAP.txt` and `nsmbw_rel_layout.json`.

Useful flags:

- `--pack-folder` and `--xml`: the pack root and XML inside the extracted archive.
- `--variant US_1`: the `NewerRes` region suffix. The port is USA-only.
- `--no-newer-fixes`: skips Newer 1.30's replay-heap and `DVDDiskCheck` patches. Use it for packs
  over the vanilla game with their own small DLCode (Holiday, Another, Summer Sun). A full Newer
  1.30 build keeps the fixes.
- `--dlcode-addr`: the guest address the loader's allocation lands at. The default is proven for
  the packs shipped here. If the console log shows another `[OSReport] DLCode @ ...` address, pass
  the measured value and translate again.
- Padding: a pack whose DLCode is much smaller than Newer's can be padded to the 463,252-byte
  allocation size in the RomFS copy, which keeps the loader at `0x80DF8FC0`. The mod manifest's
  `pad_size` records the choice. Holiday, Another and Summer Sun use the original files without
  padding.

Check the tool's output: the number of applied memory patches, the loader size, the blob address
and the function count.

### 3.2 Add the translation project

Copy `recomp-holiday.yml` and change the identity, inputs and output:

```yaml
schema_version: 1
workspace_root: ../..

project:
  id: nsmbw-summersun-smne01
  display_name: "Newer: Summer Sun (on USA rev 1)"
  game_id: SMNE01
  region: E
  base_manifest_format: nsmbw-recomp-base-manifest
  base_manifest_stem: nsmbw_base

memory:
  base: 0x80000000
  size: 0x01800000
  sda_base: 0x8042F680
  sda2_base: 0x80433080

inputs:
  dol:
    path: ../game-summersun/main.dol
  rel:
    path: ../game-summersun/nsmbw_linked.rel
    load_address: 0x807684C0

translation:
  entry_points:
    - 0x80004050
    # Riivolution packs run Loader.bin from low memory.
    - 0x80001800
  function_map:
    path: ../game-summersun/MAP.txt
  allow_unsupported_instructions: false

runtime:
  native_registration_root: runtime/src
  native_abi_directories:
    - runtime/src/hle/gx

output:
  root: generated-summersun
  functions: functions
  runtime_config: RuntimeConfig.h
  data_initializer: data_sections_init.cpp
  base_manifest: ../build/base-summersun/nsmbw_base_manifest.json
```

`display_name` is what the generated `RuntimeConfig.h` starts with. Keep the mod's name in it; the
build's product guard checks it.

### 3.3 Translate

The four commands are the same ones [`tools/build-linux.sh`](tools/build-linux.sh) runs:

```bash
translator="dotnet translator/src/Translator.Cli/bin/Release/net8.0/Translator.Cli.dll"
project=projects/nsmbw/recomp-summersun.yml
generated=generated-summersun

$translator translate-recursive 0x80004050 --project "$project" \
  --outdir "$generated/functions" \
  --output-metadata "$generated/base_translation_output.json" \
  --production-source-bundle "$generated/base_translation_sources.bin" \
  --no-function-files --prune-stale --threads 8

$translator emit-base-manifest --project "$project" --out "$generated/base" \
  --functions-dir "$generated/functions" \
  --translation-output-metadata "$generated/base_translation_output.json" --region E

$translator generate-data-init --project "$project"

$translator emit-build-shards --project "$project" \
  --base-metadata "$generated/base_translation_output.json" \
  --base-functions-dir "$generated/functions" \
  --native-source-dir runtime/src --out "$generated/build_shards"
```

`allow_unsupported_instructions: false` is deliberate. A build with traps is not a shipping build.
If translation fails, the log names the address; add the function to the map or fix the input.

### 3.4 Add the runtime product

`runtime/src/product/base_product.cpp` selects one descriptor per build. Add a product constant and a
descriptor branch:

```cpp
constexpr bool kSummerSun = kProduct == "summersun";

constexpr std::string_view kSummerSunUserDataFolder = {};  // Switch
// constexpr std::string_view kSummerSunUserDataFolder = "SummerSunWiiSaveData";  // desktop

return Descriptor{
    Kind::BaseGame,
    "Newer: Summer Sun",
    kGameId,
    "Newer: Summer Sun for the USA (SMNE01 base)",
    "NewerRes/DLCodeUS_1.bin",   // version file inside the pack
    8228,                        // its size
    "SumSun",                    // pack folder
    "title/00010000/534d4e45/data/NerSmSn.sav",
    kSummerSunUserDataFolder,
    "game-summersun",
};
```

The fields:

- `versionFile` and `versionFileSize`: the file whose size identifies the mod version. The runtime
  checks it from `pak:/<packFolder>/<versionFile>` before boot.
- `packFolder`: the folder inside the RomFS image. It must match the XML's `root`.
- `saveFile`: the NAND path the game's save-name patch uses. On Switch the launcher gives each game
  its own data folder, so this is mainly the name netplay transfers.
- `userDataFolder`: on desktop, keeps settings, saves and caches out of the base game's folder.
  Empty on Switch.
- `programGameFolder`: on desktop, the extracted game folder the mod's program looks for.
- `newerStyle`: adds the Hammer Suit to the cheat menu and Newer's map handling. Set it only for a
  Newer 1.30-based build (or a mod that really has the Hammer Suit). Summer Sun is a pack over the
  vanilla base and keeps it off.

### 3.5 Wire the product into CMake

There are seven places. Missing one gives a wrong title, a fallback icon or a confusing mismatch.

1. `runtime/CMakeLists.txt`, boot logo:
   `newersmbw-summersun_logo.png`.
2. `runtime/CMakeLists.txt`, the generated-tree guard:
   a `summersun` branch, and add Summer Sun to the `newer` and `vanilla` exclusions.
3. `runtime/cmake/PublicProducts.cmake`, `NSMBW_BOOT_TITLE`:
   `"Newer: Summer Sun"`.
4. `runtime/cmake/PublicProducts.cmake`, the pipeline cache selection:
   only when the mod has its own seed; otherwise the vanilla seed is used.
5. `runtime/cmake/PublicProducts.cmake`, `MKW_SWITCH_NACP_NAME`:
   `"Newer: Summer Sun"`.
6. `runtime/cmake/PublicProducts.cmake`, `MKW_SWITCH_ICON`:
   `newersmbw-summersun_icon.png`.
7. `projects/nsmbw/recomp-summersun.yml` and `projects/nsmbw/mods/summersun.json`.

### 3.6 Build the Switch NRO

```bash
cmake -S runtime -B build-switch-summersun -G Ninja \
  -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_TOOLCHAIN_FILE="$PWD/runtime/cmake/SwitchToolchain.cmake" \
  -DNSMBW_GAME_ID=SMNE01 -DNSMBW_PRODUCT=summersun \
  -DMKW_GENERATED_DIR="$PWD/generated-summersun" \
  -DMKW_BUILD_PRODUCTS=ON \
  -DMKW_DAWN_SWITCH_BUILD=/home/tim/switch-prebuilts/dawn-switch-build \
  -DMKW_DAWN_SWITCH_SOURCE=/home/tim/switch-prebuilts/dawn-1155e0ed531126f33a1279afa029349651ca1c93 \
  -DMKW_MESA_SWITCH_BUILD=/home/tim/switch-prebuilts/mesa-switch/builddir-switch

cmake --build build-switch-summersun --target WiiCompiled --parallel 8
```

The Dawn and Mesa paths are the ones [`runtime/cmake/SwitchGraphics.cmake`](../../runtime/cmake/SwitchGraphics.cmake)
documents. The NRO is `build-switch-summersun/NSMBW.nro`. Its NACP name and `VERSION` come from the
same build, so check them before installing:

```bash
python3 - <<'PY'
import struct
from pathlib import Path
data = Path("build-switch-summersun/NSMBW.nro").read_bytes()
base = 0 if data[:4] == b"NRO0" else 16
header = struct.unpack_from("<I", data, base + 8)[0]
offset = header + struct.unpack_from("<Q", data, header + 24)[0]
print(data[offset:offset + 0x200].split(b"\0", 1)[0].decode())
print(data[offset + 0x3060:offset + 0x3070].split(b"\0", 1)[0].decode())
PY
```

### 3.7 Pack and install the resources

The NRO carries only the runtime files. The mod's own files travel as one RomFS image:

```bash
python3 launcher/tools/pack_romfs.py /tmp/opencode/summersun-pack \
  /tmp/opencode/newersmbw-summersun.romfs --keep
```

The image root is the extracted archive root, not the pack folder: it must contain `riivolution/`
and `SumSun/`. The runtime mounts the image as `pak:/`, finds `pak:/riivolution/SumSun.xml`, and
resolves the XML's `/SumSun` root inside the same image.

The launcher installs the compressed `.zst` and decompresses it to `assets.romfs`. For a manual
test, the layout on the SD card is:

```
/switch/nsmbw/games/newersmbw-summersun/game.nro
/switch/nsmbw/games/newersmbw-summersun/assets.romfs
```

An `installed.json` is optional. Without one the launcher treats the folder as a manual install and
reads the version from the NRO. With one, it can show the mod's version and update state:

```json
{
  "name": "Newer: Summer Sun",
  "author": "Newer Team",
  "components": {
    "nro": { "recomp_version": "1.3.0", "game_version": "1.12", "region": "U",
             "sha256": "<nro sha256>", "size": 123 },
    "romfs": { "recomp_version": "", "game_version": "1.12", "region": "U",
               "sha256": "<image sha256>", "size": 456 }
  }
}
```

The `sha256` values are the uncompressed NRO and `assets.romfs`. The launcher does not verify them
on launch, but the catalogue does. `author` is what the launcher shows under a manually installed
game; a catalogued game takes its author from the catalogue entry instead.

A manual install shows its own banner from `/switch/nsmbw/banners/<id>.png`, where `<id>` is the
game folder name. Upload the banner there as well as keeping the source copy in
`launcher/assets/banners/`; without it the launcher falls back to the generic NSMBW banner.

### 3.8 Check the first boot

The runtime logs to `games/newersmbw-summersun/data/Logs`. The lines that matter:

- `mounted .../assets.romfs as pak:/`
- `SumSun.xml: 1 active patch(es), N mapping(s)`
- `pack version file .../NewerRes/DLCodeUS_1.bin: 8228`
- `[OSReport] DLCode @ 0x80df8fc0`
- no `failed to mount`, no missing file errors

If the mapping count is low, the case normalization or the XML paths are wrong. If the DLCode
address differs, prelink again with `--dlcode-addr` and translate again. If the version file is
rejected, the pack image contains another `DLCodeUS_1.bin` size than the descriptor expects.

Then check the title screen, the world map, a course, the custom messages and music, the save file,
and the settings window. The base game's data folder must not change.

## 4. Full translation mods

A mod with its own patched `main.dol` uses the same runtime product plumbing but a different input:

1. Extract the mod's `main.dol` and RELs.
2. Run [`tools/newer_prelink.py`](tools/newer_prelink.py) for a Newer-style build, or
   [`unpack_game.py`](tools/unpack_game.py) plus [`prelink_rels.py`](tools/prelink_rels.py) for a
   plain disc.
3. Point `inputs.dol` and `inputs.rel` at the mod's files.
4. Set `project.game_id` to the mod's disc ID.
5. Build with that `NSMBW_GAME_ID` and `NSMBW_PRODUCT`; the runtime product guard selects the right
   generated tree.

A full build usually has a large DLCode and uses Newer's fixes. Keep `--no-newer-fixes` off there.

## 5. Launcher metadata and release

The launcher reads `launcher/assets.json`, which [`launcher/tools/package_release.py`](../../launcher/tools/package_release.py)
generates from `projects/nsmbw/mods/*.json`. Do not edit `assets.json` by hand.

A mod manifest carries:

- `id`: the SD folder name, for example `newersmbw-summersun`.
- `name`, `author`, `game_version`: shown by the launcher.
- `release_version`: the release this mod belongs to. `package_release.py` only includes mods whose
  value matches the release being packaged.
- `product`, `game_id`, `project`, `generated`, `build_dir`: the build identity.
- `pack`: the pack folder, XML, loader, version file/size, DLCode address, Newer-fixes flag and
  padding.
- `assets`: the file names the release will publish.
- `nro`, `symbols`, `romfs_zst`, `image`, `banner_file`, `icon_file`, `logo_file`: the paths the
  packaging script reads.

The artwork sizes used by the existing products:

- launcher banner: the mod's original banner artwork, transparent, with no added background;
- boot logo: 820 x 339, transparent;
- home-menu icon: 256 x 256.

Keep the artwork's own composition. Do not crop into a detail and do not add text of your own.

- The launcher banner is the original artwork, transparent, with no added background, border or
  text. Show the whole logo, not a zoomed part.
- The boot logo is transparent because the boot splash draws its own background.
- The icon must fit the entire artwork inside the 256x256 square, preserving the aspect ratio and
  centring it. Do not zoom or crop. For example, Summer Sun's 576x457 artwork becomes 256x203 on a
  256x256 sky gradient. The icon background is a fitting gradient or plain colour that matches the
  mod's theme.

The icon is selected by `MKW_SWITCH_ICON` in `runtime/cmake/PublicProducts.cmake` and embedded by
`elf2nro --icon`. Rebuild the NRO after changing it, otherwise the launcher keeps showing the old
icon.

For a release, bump `VERSION`, rebuild every product whose NACP version changes, run
`package_release.py`, and publish the main ZIP and the modules release with its generated scripts.
The `release_version` filter keeps a work-in-progress mod out of the current release while its
manifest and banner are already in the tree.

## 6. Shader caches

The first boot compiles shaders as the game meets them, which shows up as stutter. The port ships a
seed pipeline cache in the NRO's RomFS, and Aurora merges it into each user's cache at startup. A
mod without its own seed falls back to `runtime/assets/pipeline/initial_pipeline_cache.db`.

### Collect

Play the mod on the console, including the title screen, world map, a few courses, power-ups and
effects. Quit the game, then copy both files:

```
/switch/nsmbw/games/<id>/data/Cache/pipeline_cache.db
/switch/nsmbw/games/<id>/data/Cache/pipeline_cache.db-wal
```

The `-wal` file must sit next to the database when it is merged; SQLite applies it on open.

### Merge

```bash
python3 projects/nsmbw/tools/make_pipeline_seed.py \
  runtime/assets/pipeline/newer_summersun_pipeline_cache.db \
  runtime/assets/pipeline/initial_pipeline_cache.db <collected pipeline_cache.db>
```

The first input seeds the output, so starting from the vanilla seed keeps the base game's coverage.
Later inputs only add missing recipes. Pass several collected caches to merge several sessions.

### Select

Add a branch to the pipeline-cache selection in `runtime/cmake/PublicProducts.cmake`:

```cmake
elseif(NSMBW_PRODUCT STREQUAL "summersun")
    set(MKW_INITIAL_PIPELINE_CACHE
        "${MKW_RUNTIME_SOURCE_DIR}/assets/pipeline/newer_summersun_pipeline_cache.db")
```

Rebuild the NRO. On first boot the runtime also copies the vanilla `dawn_cache.db` for pack mods
(`games/vanilla/data/Cache/dawn_cache.db`), so most of the Dawn work is already done. A dedicated
Dawn cache is not shipped: it is keyed by shader hashes and by the graphics driver.

### Verify

Install the new NRO, clear the mod's `data/Cache` folder, and start the game. The first boot should
spend less time in the shader prewarm and the first courses should not hitch. Check the pipeline
count in the log or in `Cache/pipeline_cache.db`.

## 7. Troubleshooting

- **The mod boots as vanilla.** The XML did not activate a patch, or the pack paths are wrong.
  Check the `active patch(es)` and `mapping(s)` lines.
- **Messages, music or staffroll are missing.** Case-sensitive paths. Normalize the pack and check
  every `<folder external>` again.
- **The version file is rejected.** The descriptor's `versionFileSize` does not match the image, or
  `packFolder` is wrong. Check `pak:/<folder>/<versionFile>`.
- **Crash at boot or at the first hook.** The DLCode address is wrong. Read the `[OSReport] DLCode @`
  line, prelink with `--dlcode-addr`, translate and rebuild.
- **Title demo or replay crash.** Try the prelink without `--no-newer-fixes`.
- **Translation fails.** The log names the address and instruction. The mod uses code the runtime
  does not support; do not ship a build with traps.
- **Wrong name or icon.** One of the CMake product branches is missing, or the generated tree guard
  selected the wrong product.
- **Crash logs.** The NRO's debug symbols are in `build-switch-<name>/dist/debug-symbols.zip`;
  `symbolize_crash.py` maps the addresses.

## 8. Existing products

| Product | Pack folder | DLCode `US_1` | Save | Seed cache | Disc ID |
| --- | --- | --- | --- | --- | --- |
| vanilla | - | - | `wiimj2d.sav` | `initial_pipeline_cache.db` | SMNE01 |
| newer | `NewerSMBW` | 463,252 | `NerSMBW.sav` | `newer_pipeline_cache.db` | SMNE03 |
| holiday | `XmasNewer` | 1,860 | `XmasNer.sav` | `newer_holiday_pipeline_cache.db` | SMNE01 |
| fallingleaf | `NewerFL` | 496,356 | `OerSMBW.sav` | `newer_fallingleaf_pipeline_cache.db` | SMNE01 |
| another | `Another` | 8,116 | `another.sav` | vanilla seed | SMNE01 |
| summersun | `SumSun` | 8,228 | `NerSmSn.sav` | `newer_summersun_pipeline_cache.db` | SMNE01 |

## 9. Credits and ownership

Porting a mod does not grant rights to its assets or to the base game. Credit the mod's authors in
the launcher metadata and the README, and do not redistribute the base game.
