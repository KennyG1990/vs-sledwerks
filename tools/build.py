"""Compile Atlas Core, RopeWerks, and SledWerks from main, and package clean standalone ZIPs into run/dist.
Zero .cs source files and zero vs-live references enter the release archives, and no folder of the computer they were built on.
ATLAS_CORE and ROPEWERKS name their sources. ATLAS_CORE_ZIP and ROPEWERKS_ZIP name a finished ZIP instead: it is taken as it is, as a player has it, and only SledWerks is compiled."""
import atexit, hashlib, json, os, re, shutil, subprocess, sys, tempfile, zipfile
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
MOD = REPO / "SledWerks"
G = Path(os.environ["APPDATA"]) / "Vintagestory"
ATLAS_WT = Path(os.environ.get("ATLAS_CORE", REPO.parent / "vs-atlas-core")) / "AtlasCore"
ROPEWERKS = Path(os.environ.get("ROPEWERKS", REPO.parent / "vs-ropewerks")) / "RopeWerks"

WORK = REPO / "run/build"
OBJ = WORK / "obj"
OUT = WORK / "out"
DIST = REPO / "run/dist"

GAME = [
    G / "VintagestoryAPI.dll",
    G / "Lib/protobuf-net.dll",
    G / "Lib/cairo-sharp.dll",
    G / "Mods/VSSurvivalMod.dll",
]
HARMONY = G / "Lib/0Harmony.dll"


def ensure_icon():
    icon = MOD / "modicon.png"
    if not icon.exists():
        raise FileNotFoundError(f"Missing brand icon: {icon}")


def ver(root):
    raw = json.loads((root / "modinfo.json").read_text("utf-8"))["version"]
    parts = (raw.partition("-")[0].split(".") + ["0", "0", "0", "0"])[:4]
    return ".".join(parts), raw


def compile_mod(name, src, refs, root, strict=False):
    d = OBJ / name
    d.mkdir(parents=True, exist_ok=True)
    asm_v, info_v = ver(root)
    (d / f"{name}.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>disable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <AssemblyName>{name}</AssemblyName>
    <AssemblyVersion>{asm_v}</AssemblyVersion>
    <FileVersion>{asm_v}</FileVersion>
    <InformationalVersion>{info_v}</InformationalVersion>
    <IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
    <GenerateDependencyFile>false</GenerateDependencyFile>
    <DebugType>none</DebugType>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="{src}\\**\\*.cs" />
    {"".join(f'<Reference Include="{r}" Private="false" />' for r in refs)}
  </ItemGroup>
</Project>""", "utf-8")
    cmd = ["dotnet", "build", str(d), "-c", "Release", "-o", str(OUT / name), "--nologo", "-v", "q", "-p:UseSharedCompilation=false", "-nodeReuse:false"]
    if strict:
        cmd.append("-warnaserror")
    # What went in last time and what comes out are the same as long as nothing in here changed.
    dll, stamp = OUT / name / f"{name}.dll", d / "built.sha256"
    h = hashlib.sha256((d / f"{name}.csproj").read_bytes() + " ".join(cmd).encode())
    for f in sorted(Path(src).rglob("*.cs")) + [Path(r) for r in refs]:
        h.update(str(f).encode() + hashlib.sha256(f.read_bytes()).digest())
    if dll.exists() and stamp.exists() and stamp.read_text() == h.hexdigest() + hashlib.sha256(dll.read_bytes()).hexdigest():
        return dll
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode != 0 or (strict and ": warning " in (r.stdout + r.stderr)):
        print(f"BUILD FAILED OR WARNED: {name}\n{r.stdout}\n{r.stderr}", file=sys.stderr)
        sys.exit(1)
    stamp.write_text(h.hexdigest() + hashlib.sha256(dll.read_bytes()).hexdigest())
    return dll


def finished(name, to):
    """The finished ZIP of another mod, if one is named: it goes to the others as it is, and its DLL is what the rest is compiled against."""
    zip_path = os.environ.get({"AtlasCore": "ATLAS_CORE_ZIP", "RopeWerks": "ROPEWERKS_ZIP"}[name])
    if not zip_path:
        return None
    with zipfile.ZipFile(zip_path) as z:
        if z.testzip():
            sys.exit(f"{Path(zip_path).name} is damaged")
        info, dll = json.loads(z.read("modinfo.json").decode("utf-8-sig")), OUT / name / f"{name}.dll"
        dll.parent.mkdir(parents=True, exist_ok=True)
        dll.write_bytes(z.read(dll.name))
    shutil.copyfile(zip_path, DIST / to)
    print(f"TAKEN {info['modid']} {info['version']} as it is, sha256 {hashlib.sha256((DIST / to).read_bytes()).hexdigest()}", flush=True)
    return dll


def names_a_folder(data):
    """Whether a file names a folder of this computer. The compiler writes where the symbols lie into a DLL, and with that the name of the account."""
    low = data.lower()
    for folder in (Path.home(), REPO, ATLAS_WT, ROPEWERKS, G):
        for way in (str(folder), folder.as_posix()):
            if way.lower().encode() in low or way.lower().encode("utf-16-le") in low: return True
    return re.search(rb"[a-z]:[\\/][^\x00-\x1f]{1,250}\.pdb", low) is not None


def pack(dest_zip, root, dll, license_path):
    with zipfile.ZipFile(dest_zip, "w", zipfile.ZIP_DEFLATED) as z:
        z.write(dll, dll.name)
        z.write(root / "modinfo.json", "modinfo.json")
        if (root / "modicon.png").exists():
            z.write(root / "modicon.png", "modicon.png")
        if license_path.exists():
            z.write(license_path, "LICENSE.txt")
        assets = root / "assets"
        if assets.exists():
            for f in assets.rglob("*"):
                if f.is_file():
                    z.write(f, f.relative_to(root).as_posix())
    with zipfile.ZipFile(dest_zip) as z:
        told = [n for n in z.namelist() if names_a_folder(z.read(n))]
    if told:
        dest_zip.unlink()
        sys.exit(f"{dest_zip.name} would name a folder of this computer in {', '.join(told)}")


ensure_icon()
DIST.mkdir(parents=True, exist_ok=True)
WORK.mkdir(parents=True, exist_ok=True)
# What the compiler lays aside goes with this run. Inside of a test run it is that run's own folder.
if "SLED_RUN_TEMP" not in os.environ:
    aside = tempfile.mkdtemp(prefix="tmp-", dir=WORK)
    os.environ["TEMP"] = os.environ["TMP"] = aside
    atexit.register(shutil.rmtree, aside, ignore_errors=True)

atlas_zip, ropes_zip = finished("AtlasCore", "atlasphysics.zip"), finished("RopeWerks", "ropewerks.zip")
atlas_dll = atlas_zip or compile_mod(
    "AtlasCore",
    ATLAS_WT / "src",
    GAME[:2] + [GAME[3], G / "VintagestoryLib.dll", G / "Mods/VSEssentials.dll", HARMONY]
    + [G / f"Lib/{n}.dll" for n in ("Newtonsoft.Json", "OpenTK.Mathematics", "OpenTK.Graphics")],
    ATLAS_WT,
)

ropes_dll = ropes_zip or compile_mod("RopeWerks", ROPEWERKS / "src", GAME + [G / "Mods/VSEssentials.dll", atlas_dll], ROPEWERKS)
sled_dll = compile_mod("SledWerks", MOD / "src", GAME + [G / "Mods/VSEssentials.dll", HARMONY, atlas_dll, ropes_dll], MOD, strict=True)

ver_str = json.loads((MOD / "modinfo.json").read_text("utf-8"))["version"]
if not atlas_zip:
    pack(DIST / "atlasphysics.zip", ATLAS_WT, atlas_dll, ATLAS_WT.parent / "LICENSE")
if not ropes_zip:
    pack(DIST / "ropewerks.zip", ROPEWERKS, ropes_dll, ROPEWERKS.parent / "LICENSE")
pack(DIST / "sledwerks.zip", MOD, sled_dll, REPO / "LICENSE")
pack(DIST / f"SledWerks_{ver_str}.zip", MOD, sled_dll, REPO / "LICENSE")

print("BUILT:", DIST / "atlasphysics.zip", DIST / "ropewerks.zip", DIST / "sledwerks.zip", DIST / f"SledWerks_{ver_str}.zip")
