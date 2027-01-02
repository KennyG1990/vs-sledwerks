"""Offline unit test runner for SledWerks (#9 universal harness & cross-mod interop, #22 claim tags, #11 wheel invariants, #24 broken-trace alert, stamina throttling).
Compiles SledRobot (-warnaserror) and OfflineTests (-warnaserror) without launching VintagestoryServer.exe.
    python tests/Offline/run.py"""
import os, subprocess, sys
from pathlib import Path

T = Path(__file__).resolve().parent
REPO = T.parents[1]
OUT = REPO / "run/build/out"
OBJ = REPO / "run/build/obj"
G = Path(os.environ.get("VINTAGE_STORY") or Path(os.environ["APPDATA"]) / "Vintagestory")

need = [OUT / "AtlasCore/AtlasCore.dll", OUT / "RopeWerks/RopeWerks.dll", OUT / "SledWerks/SledWerks.dll"]
for p in need:
    if not p.is_file():
        sys.exit(f"error: missing {p}; run tools/build.py first")

# 1. Verify SledRobot compiles cleanly with -warnaserror (no server launch)
robot_obj = OBJ / "SledRobot"
robot_obj.mkdir(parents=True, exist_ok=True)
robot_refs = [
    G / "VintagestoryAPI.dll",
    G / "VintagestoryLib.dll",
    G / "Lib/protobuf-net.dll",
    G / "Lib/cairo-sharp.dll",
    G / "Mods/VSSurvivalMod.dll",
    G / "Mods/VSEssentials.dll",
    *need,
]
(robot_obj / "SledRobot.csproj").write_text(
    f'''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>disable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <AssemblyName>SledRobot</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
    <GenerateDependencyFile>false</GenerateDependencyFile>
    <DebugType>none</DebugType>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="{REPO / "tests/SledRobot"}\\**\\*.cs" />
    {"".join(f'<Reference Include="{r}" Private="false" />' for r in robot_refs)}
  </ItemGroup>
</Project>''',
    "utf-8",
)
rr = subprocess.run(
    ["dotnet", "build", str(robot_obj), "-c", "Release", "-o", str(OUT / "SledRobot"), "--nologo", "-v", "q", "-warnaserror", "-p:UseSharedCompilation=false", "-nodeReuse:false"],
    capture_output=True,
    text=True,
)
if rr.returncode != 0 or ": warning " in (rr.stdout + rr.stderr):
    sys.exit(f"FAIL SledRobot compile:\n{rr.stdout}\n{rr.stderr}")
print("PASS SledRobot compiles cleanly (-warnaserror, 0 warnings, 0 errors)")

# 2. Build and run OfflineTests (-warnaserror)
off_obj = OBJ / "OfflineTests"
off_out = OUT / "OfflineTests"
off_obj.mkdir(parents=True, exist_ok=True)
off_out.mkdir(parents=True, exist_ok=True)
off_refs = [
    G / "VintagestoryAPI.dll",
    G / "VintagestoryLib.dll",
    G / "Lib/protobuf-net.dll",
    G / "Lib/Newtonsoft.Json.dll",
    G / "Mods/VSEssentials.dll",
    *need,
]
(off_obj / "OfflineTests.csproj").write_text(
    f'''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>disable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <AssemblyName>OfflineTests</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
    <GenerateDependencyFile>false</GenerateDependencyFile>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="{T}\\*.cs" />
    {"".join(f'<Reference Include="{r}" />' for r in off_refs)}
  </ItemGroup>
</Project>''',
    "utf-8",
)
r = subprocess.run(
    ["dotnet", "build", str(off_obj), "-c", "Release", "-o", str(off_out), "--nologo", "-v", "q", "-p:UseSharedCompilation=false", "-nodeReuse:false"],
    capture_output=True,
    text=True,
)
if r.returncode != 0:
    sys.exit(f"FAIL OfflineTests compile:\n{r.stdout}\n{r.stderr}")

env = dict(os.environ, PATH=str(G / "Lib") + os.pathsep + str(G) + os.pathsep + os.environ["PATH"])
res = subprocess.run([str(off_out / "OfflineTests.exe"), str(REPO)], env=env)
sys.exit(res.returncode)
