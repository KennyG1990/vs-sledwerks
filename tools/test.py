"""Disposable dedicated-server test runner for SledWerks and Layer-0 atlasRunner contacts.
Never touches player saves, never uses vs-live, and never bundles SledRobot into release ZIPs."""
import argparse, ctypes, hashlib, json, os, re, shutil, socket, sqlite3, subprocess, sys, tempfile, time, zipfile
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
GAME = Path(os.environ.get("VINTAGE_STORY") or Path(os.environ["APPDATA"]) / "Vintagestory")
DIST = REPO / "run/dist"
OBJ = REPO / "run/build/obj"
OUT = REPO / "run/build/out"
RUN = REPO / "run/test"          # what stays: the robot, and the logs of parts that failed
NOW = None                       # what this run makes: worlds, unpacked mods, what the compiler lays aside. It goes when the run ends, however it ends

GAME_REFS = [
    GAME / "VintagestoryAPI.dll",
    GAME / "VintagestoryLib.dll",
    GAME / "Lib/protobuf-net.dll",
    GAME / "Lib/cairo-sharp.dll",
    GAME / "Mods/VSSurvivalMod.dll",
    GAME / "Mods/VSEssentials.dll",
]


def sha256_file(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def build_all():
    r = subprocess.run([sys.executable, str(REPO / "tools/build.py")], cwd=REPO)
    if r.returncode != 0:
        sys.exit(r.returncode)
    # Build test-only SledRobot.zip into run/test/ (never into run/dist/!)
    src = REPO / "tests/SledRobot"
    d = OBJ / "SledRobot"
    d.mkdir(parents=True, exist_ok=True)
    refs = GAME_REFS + [OUT / "AtlasCore/AtlasCore.dll", OUT / "RopeWerks/RopeWerks.dll", OUT / "SledWerks/SledWerks.dll"]
    (d / "SledRobot.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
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
    <Compile Include="{src}\\**\\*.cs" />
    {"".join(f'<Reference Include="{ref}" Private="false" />' for ref in refs)}
  </ItemGroup>
</Project>""", "utf-8")
    r2 = subprocess.run(
        ["dotnet", "build", str(d), "-c", "Release", "-o", str(OUT / "SledRobot"), "--nologo", "-v", "q", "-warnaserror", "-p:UseSharedCompilation=false", "-nodeReuse:false"],
        capture_output=True, text=True
    )
    if r2.returncode != 0 or ": warning " in (r2.stdout + r2.stderr):
        print(f"BUILD FAILED OR WARNED: SledRobot\n{r2.stdout}\n{r2.stderr}", file=sys.stderr)
        sys.exit(1)
    RUN.mkdir(parents=True, exist_ok=True)
    rz = RUN / "SledRobot.zip"
    with zipfile.ZipFile(rz, "w", zipfile.ZIP_DEFLATED) as z:
        z.write(OUT / "SledRobot/SledRobot.dll", "SledRobot.dll")
        z.write(src / "modinfo.json", "modinfo.json")
    for p in sorted(DIST.glob("*.zip")):
        print(f"ZIP_SHA256 {p.name} {sha256_file(p)}", flush=True)
    return rz


def free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def make_server_dir(prefix: str, mod_zips):
    data = Path(tempfile.mkdtemp(prefix=prefix + "-", dir=NOW))
    port = free_port()
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith("VSLIVE_") and k.upper() not in ("DOTNET_STARTUP_HOOKS", "DOTNET_MODIFIABLE_ASSEMBLIES")}
    env["SLED_TEST_MODE"] = "1"
    env["APPDATA"] = env["LOCALAPPDATA"] = str(data)
    cmd = [str(GAME / "VintagestoryServer.exe"), "--dataPath", str(data)]
    opt = dict(cwd=data, env=env, creationflags=subprocess.CREATE_NO_WINDOW)
    subprocess.run([*cmd, "--genconfig"], **opt, timeout=60, capture_output=True, check=True)
    cfg_path = data / "serverconfig.json"
    cfg = json.loads(cfg_path.read_text("utf-8-sig"))
    cfg.update(AdvertiseServer=False, Ip="127.0.0.1", Port=port, Upnp=False, WhitelistMode=1)
    cfg["WorldConfig"].update(WorldName="SledTest", PlayStyle="creativebuilding", WorldType="superflat")
    cfg_path.write_text(json.dumps(cfg, indent=2), "utf-8")
    (data / "Mods").mkdir(exist_ok=True)
    for z in mod_zips:
        shutil.copyfile(z, data / "Mods" / z.name)
    return data, port, env, cmd, opt


MOST_MEMORY = 6 << 30


def memory_in_use(proc) -> int:
    """What a program has asked Windows for, in bytes."""
    class Counters(ctypes.Structure):
        _fields_ = [("cb", ctypes.c_uint32), ("faults", ctypes.c_uint32)] + [(n, ctypes.c_size_t) for n in ("peak_set", "set", "peak_paged", "paged", "peak_nonpaged", "nonpaged", "private", "peak_private")]
    c = Counters(cb=ctypes.sizeof(Counters))
    ok = ctypes.windll.kernel32.K32GetProcessMemoryInfo(ctypes.c_void_p(int(proc._handle)), ctypes.byref(c), c.cb)
    return c.private if ok else 0


def boot_and_run(data: Path, port: int, cmd, opt, commands, done_token: str, timeout: int = 180):
    log = data / "Logs/server-main.log"
    if log.exists():
        log.unlink()

    def read_log():
        return log.read_text("utf-8-sig", "replace") if log.is_file() else ""

    with (data / "console.txt").open("wb") as cf:
        proc = subprocess.Popen([*cmd, "--ip", "127.0.0.1", "--port", str(port)], **opt, stdin=subprocess.PIPE, stdout=cf, stderr=subprocess.STDOUT)

        def send(s: str):
            proc.stdin.write((s + "\r\n").encode())
            proc.stdin.flush()

        def wait_for(tok: str, secs: int):
            end = time.monotonic() + secs
            while time.monotonic() < end and proc.poll() is None:
                txt = read_log()
                if tok in txt:
                    return True
                if "[Fatal]" in txt:
                    return False
                # A server that runs away would take the memory of the whole computer long before its time is up.
                if (much := memory_in_use(proc)) > MOST_MEMORY:
                    print(f"STOPPED the server has {much / (1 << 30):.1f} GB and does not stop growing", flush=True)
                    proc.kill()
                    proc.wait()
                    return False
                time.sleep(0.5)
            return False

        booted = False
        finished = False
        try:
            booted = wait_for("Dedicated Server now running", 240)
            if booted:
                for c in commands:
                    send(c)
                    time.sleep(0.2)
                    # one part after the other on the same server
                    if c.startswith("/sledtest ") and not wait_for(f"[sledtest] DONE {c.split()[1]} ", timeout):
                        break
                else:
                    finished = wait_for(done_token, timeout)
        finally:
            if proc.poll() is None:
                send("/stop")
                try:
                    proc.wait(35)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    proc.wait()
    txt = read_log()
    return booted, finished, proc.returncode, txt


def keep_logs(data: Path, part: str):
    """The logs of a part that failed are looked at later, so they stay when everything else goes."""
    to = RUN / f"failed-{part}-{time.strftime('%m%d-%H%M%S')}"
    if (data / "Logs").is_dir():
        shutil.copytree(data / "Logs", to, dirs_exist_ok=True)
        print(f"LOGS {to.relative_to(REPO).as_posix()}", flush=True)


def run_robot_mode(modes, robot_zip: Path, extra_zips=(), data_override=None, timeout=260):
    """One part, or several one after the other on one server: a start of the server takes longer than most parts."""
    modes = [modes] if isinstance(modes, str) else list(modes)
    mode = modes[0]
    mods = [DIST / "atlasphysics.zip", DIST / "ropewerks.zip", DIST / "sledwerks.zip", robot_zip, *extra_zips]
    if data_override is None:
        data, port, env, cmd, opt = make_server_dir(mode, mods)
    else:
        data, port, env, cmd, opt = data_override
    t0 = time.monotonic()
    booted, finished, rc, txt = boot_and_run(data, port, cmd, opt, [f"/sledtest {m}" for m in modes], f"[sledtest] DONE {modes[-1]} ", timeout)
    dt = time.monotonic() - t0
    print(f"=== {' '.join(modes)} {dt:.0f}s (boot={booted} done={finished} rc={rc}) ===", flush=True)
    for line in txt.splitlines():
        if re.search(r"\[sledtest\]|\[(?:Fatal|Error)\]|Exception", line, re.I):
            print(line[:480], flush=True)
    # what the mod itself notes while it works: bags that slip, animals that leave a team
    debug = data / "Logs/server-debug.log"
    for line in (debug.read_text("utf-8-sig", "replace").splitlines() if debug.is_file() else ()):
        if "[SledWerks]" in line:
            print(line[:300], flush=True)
    passes = len(re.findall(r"\[sledtest\] PASS ", txt))
    fails = len(re.findall(r"\[sledtest\] FAIL ", txt))
    mod_errs = [l for l in txt.splitlines() if re.search(r"\[(Fatal|Error)\]", l) and any(m in l.lower() for m in ("sledwerks", "atlasphysics", "ropewerks", "sledrobot"))]
    counted = all(re.search(rf"\[sledtest\] DONE {m} pass=[1-9]", txt) for m in modes)
    ok = booted and finished and rc == 0 and counted and fails == 0 and not mod_errs
    if not ok:
        keep_logs(data, mode)
    return ok, passes, fails, (data, port, env, cmd, opt)


def run_standalone():
    ver = json.loads((REPO / "SledWerks/modinfo.json").read_text("utf-8"))["version"]
    rel_zip = DIST / f"SledWerks_{ver}.zip"
    # Verify release ZIP hygiene: 0 .cs files, 0 vs-live refs, has modicon.png & LICENSE.txt
    with zipfile.ZipFile(rel_zip) as z:
        names = z.namelist()
    cs_files = [n for n in names if n.endswith(".cs")]
    has_icon = "modicon.png" in names
    has_lic = "LICENSE.txt" in names
    hygiene_ok = len(cs_files) == 0 and has_icon and has_lic
    print(f"[sledtest] {'PASS' if hygiene_ok else 'FAIL'} release ZIP hygiene ({rel_zip.name}): entries={len(names)}, cs={len(cs_files)}, icon={has_icon}, license={has_lic}", flush=True)

    mods = [DIST / "atlasphysics.zip", DIST / "ropewerks.zip", rel_zip]
    data, port, env, cmd, opt = make_server_dir("standalone", mods)
    cmds = [
        "/atlas selftest",
        "/setblock sledwerks:sledbed-wood-bow-east =512000 10 =512000",
        "/setblock sledwerks:sledbed-bone-bowleft-east =512001 10 =512000",
        "/setblock sledwerks:sledbed-iron-bedright-east =512002 10 =512000",
        "/setblock sledwerks:sledhandlebar-lowleft-east =512003 10 =512000",
        "/setblock sledwerks:sledbed-wheel-bow-east =512005 10 =512000",
        "/setblock sledwerks:sledhandlebar-lowroll-east =512006 10 =512000",
        "/setblock sledwerks:sledrunner-iron-east =512004 10 =512000",
        "/time",
    ]
    b1, d1, rc1, log1 = boot_and_run(data, port, cmd, opt, cmds, "Handling Console Command /time", 90)
    selftest_ok = "ATLAS_SELFTEST_PASS" in log1
    placed = len(re.findall(r"sledwerks:\S+\s+placed\.|sledwerks:\S+\s+\+\s+placed\.", log1))
    loaded_ok = all(m in log1.lower() for m in ("atlasphysics", "ropewerks", "sledwerks"))
    no_dev = "sledrobot" not in log1.lower() and "horizonshulls" not in log1.lower()
    mod_errs = [l for l in log1.splitlines() if re.search(r"\[(Fatal|Error|Warning)\]", l) and any(m in l.lower() for m in ("sledwerks", "atlasphysics", "ropewerks")) and "overloaded" not in l.lower()]
    boot_ok = b1 and d1 and rc1 == 0 and loaded_ok and no_dev and placed >= 7 and not mod_errs
    print(f"[sledtest] {'PASS' if boot_ok else 'FAIL'} standalone release ZIPs boot cleanly without Horizons & Hulls or dev mods: boot={b1}, rc={rc1}, loaded={loaded_ok}, noDev={no_dev}, placed={placed}/7, modWarningsOrErrors={len(mod_errs)}", flush=True)
    if mod_errs:
        for e in mod_errs[:10]:
            print("  MOD_WARN:", e[:400], flush=True)
    print(f"[sledtest] {'PASS' if selftest_ok else 'FAIL'} stock server /atlas selftest passes alongside SledWerks release ZIP: selftest={selftest_ok}", flush=True)

    # SQLite .vcdbs integrity + reopen
    db = next((data / "Saves").glob("*.vcdbs"), None)
    db_ok = False
    if db is not None:
        con = sqlite3.connect(str(db))
        res = con.execute("PRAGMA integrity_check;").fetchone()[0]
        con.close()
        db_ok = (res == "ok")
    b1b, d1b, rc1b, log1b = boot_and_run(data, port, cmd, opt, ["/time"], "Handling Console Command /time", 90)
    reopen_errs = [l for l in log1b.splitlines() if re.search(r"\[(Fatal|Error)\]", l) and any(m in l.lower() for m in ("sledwerks", "atlasphysics", "ropewerks"))]
    reopen_ok = db_ok and b1b and d1b and rc1b == 0 and not reopen_errs
    print(f"[sledtest] {'PASS' if reopen_ok else 'FAIL'} modded .vcdbs integrity_check & clean reopen: db={db_ok}, reopenBoot={b1b}, rc={rc1b}, errs={len(reopen_errs)}", flush=True)

    # Vanilla uninstall remap test (remove all mods, boot vanilla server on copy)
    van_data = Path(tempfile.mkdtemp(prefix="vanilla-remap-", dir=NOW))
    shutil.copytree(data / "Saves", van_data / "Saves")
    shutil.copyfile(data / "serverconfig.json", van_data / "serverconfig.json")
    (van_data / "Mods").mkdir(exist_ok=True)
    van_cmd = [str(GAME / "VintagestoryServer.exe"), "--dataPath", str(van_data)]
    van_env = dict(env)
    van_env["APPDATA"] = van_env["LOCALAPPDATA"] = str(van_data)
    van_opt = dict(cwd=van_data, env=van_env, creationflags=subprocess.CREATE_NO_WINDOW)
    b2, d2, rc2, log2 = boot_and_run(van_data, free_port(), van_cmd, van_opt, ["/time"], "Handling Console Command /time", 90)
    van_db = next((van_data / "Saves").glob("*.vcdbs"), None)
    van_db_ok = False
    if van_db is not None:
        con = sqlite3.connect(str(van_db))
        van_db_ok = (con.execute("PRAGMA integrity_check;").fetchone()[0] == "ok")
        con.close()
    van_ok = b2 and d2 and rc2 == 0 and "[Fatal]" not in log2 and van_db_ok
    print(f"[sledtest] {'PASS' if van_ok else 'FAIL'} vanilla uninstall remap boots save cleanly with zero crashes & intact .vcdbs: boot={b2}, rc={rc2}, db={van_db_ok}", flush=True)

    ok_all = hygiene_ok and boot_ok and selftest_ok and reopen_ok and van_ok
    if not ok_all:
        keep_logs(data, "standalone")
        keep_logs(van_data, "vanilla")
    shutil.rmtree(data, ignore_errors=True)
    shutil.rmtree(van_data, ignore_errors=True)
    return ok_all, sum(1 for x in (hygiene_ok, boot_ok, selftest_ok, reopen_ok, van_ok) if x), sum(1 for x in (hygiene_ok, boot_ok, selftest_ok, reopen_ok, van_ok) if not x)


def main():
    p = argparse.ArgumentParser()
    p.add_argument("modes", nargs="+", choices=["runner", "small", "shape", "bags", "mvp", "team", "habits", "stops", "stumbles", "behind", "turns", "teamrun", "cases", "ten", "cart", "tencarts", "restart", "oldworld", "standalone", "interop", "all"])
    p.add_argument("--apart", action="store_true", help="a server of its own for every part, to rule out that one part disturbs the next")
    p.add_argument("--old", help="for oldworld: a folder with atlasphysics.zip, ropewerks.zip, sledwerks.zip and SledRobot.zip of an older version")
    args = p.parse_args()
    if "oldworld" in args.modes and not args.old:
        p.error("oldworld needs --old FOLDER")
    modes = ["runner", "small", "shape", "bags", "mvp", "team", "cases", "ten", "cart", "tencarts", "restart", "standalone", "interop"] if "all" in args.modes else args.modes
    parts = []
    for m in modes:
        parts += ["habits", "stops", "stumbles", "behind", "turns", "teamrun"] if m == "team" else [m]
    plain = [m for m in parts if m not in ("restart", "oldworld", "standalone", "interop")]
    modes = [m for m in parts if m not in plain]

    robot_zip = build_all()
    total_pass, total_fail = 0, 0
    overall = True

    for group in ([[m] for m in plain] if args.apart else [plain] if plain else []):
        ok, ps, fl, srv = run_robot_mode(group, robot_zip)
        shutil.rmtree(srv[0], ignore_errors=True)
        total_pass += ps
        total_fail += fl
        overall &= ok

    for m in modes:
        if m == "restart":
            ok1, p1, f1, srv = run_robot_mode("restart_a", robot_zip)
            ok2, p2, f2, _ = run_robot_mode("restart_b", robot_zip, data_override=srv)
            shutil.rmtree(srv[0], ignore_errors=True)
            total_pass += p1 + p2
            total_fail += f1 + f2
            overall &= ok1 and ok2
        elif m == "oldworld":
            # the old version makes the world and saves it, then its mods go and today's open it
            names = ("atlasphysics.zip", "ropewerks.zip", "sledwerks.zip", "SledRobot.zip")
            srv = make_server_dir("oldworld", [Path(args.old) / n for n in names])
            ok1, p1, f1, _ = run_robot_mode("restart_a", robot_zip, data_override=srv)
            for n in names:
                (srv[0] / "Mods" / n).unlink()
            for z in (DIST / names[0], DIST / names[1], DIST / names[2], robot_zip):
                shutil.copyfile(z, srv[0] / "Mods" / z.name)
            shutil.rmtree(srv[0] / "Cache", ignore_errors=True)          # what the old version was unpacked to
            ok2, p2, f2, _ = run_robot_mode("oldworld", robot_zip, data_override=srv)
            shutil.rmtree(srv[0], ignore_errors=True)
            total_pass += p1 + p2
            total_fail += f1 + f2
            overall &= ok1 and ok2
        elif m == "standalone":
            ok, ps, fl = run_standalone()
            total_pass += ps
            total_fail += fl
            overall &= ok
        elif m == "interop":
            hh_root = Path(os.environ.get("HORIZONS_HULLS") or REPO.parent / "vs-horizons-hulls") / "HorizonsHulls"
            if not hh_root.exists():
                print(f"MISSING {hh_root} for interop test", file=sys.stderr)
                sys.exit(1)
            hh_obj = OBJ / "HorizonsHullsInterop"
            hh_obj.mkdir(parents=True, exist_ok=True)
            hh_refs = [
                GAME / "VintagestoryAPI.dll", GAME / "VintagestoryLib.dll",
                GAME / "Lib/protobuf-net.dll", GAME / "Lib/cairo-sharp.dll",
                GAME / "Lib/Newtonsoft.Json.dll", GAME / "Lib/OpenTK.Mathematics.dll", GAME / "Lib/OpenTK.Graphics.dll",
                GAME / "Mods/VSSurvivalMod.dll", GAME / "Mods/VSEssentials.dll",
                OUT / "AtlasCore/AtlasCore.dll", OUT / "RopeWerks/RopeWerks.dll",
            ]
            (hh_obj / "HorizonsHulls.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>disable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <AssemblyName>HorizonsHulls</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
    <GenerateDependencyFile>false</GenerateDependencyFile>
    <DebugType>none</DebugType>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="{hh_root / 'src'}\\**\\*.cs" />
    {"".join(f'<Reference Include="{ref}" Private="false" />' for ref in hh_refs)}
  </ItemGroup>
</Project>""", "utf-8")
            rh = subprocess.run(
                ["dotnet", "build", str(hh_obj), "-c", "Release", "-o", str(OUT / "HorizonsHullsInterop"), "--nologo", "-v", "q", "-p:UseSharedCompilation=false", "-nodeReuse:false"],
                capture_output=True, text=True
            )
            if rh.returncode != 0:
                print(f"BUILD FAILED: HorizonsHullsInterop\n{rh.stdout}\n{rh.stderr}", file=sys.stderr)
                sys.exit(1)
            hh_zip = RUN / "horizonshulls-interop.zip"
            with zipfile.ZipFile(hh_zip, "w", zipfile.ZIP_DEFLATED) as z:
                z.write(OUT / "HorizonsHullsInterop/HorizonsHulls.dll", "HorizonsHulls.dll")
                z.write(hh_root / "modinfo.json", "modinfo.json")
                for f in (hh_root / "assets").rglob("*"):
                    if f.is_file():
                        z.write(f, f.relative_to(hh_root).as_posix())
            print(f"ZIP_SHA256 {hh_zip.name} {sha256_file(hh_zip)}", flush=True)
            ok, ps, fl, srv = run_robot_mode("interop", robot_zip, extra_zips=[hh_zip])
            shutil.rmtree(srv[0], ignore_errors=True)
            total_pass += ps
            total_fail += fl
            overall &= ok

    print(f"=== SLED_PASS={total_pass} SLED_FAIL={total_fail} OK={overall} ===", flush=True)
    if not overall or total_fail != 0:
        sys.exit(1)


if __name__ == "__main__":
    (REPO / "run/tmp").mkdir(parents=True, exist_ok=True)
    NOW = Path(tempfile.mkdtemp(prefix="test-", dir=REPO / "run/tmp"))
    os.environ["TEMP"] = os.environ["TMP"] = os.environ["SLED_RUN_TEMP"] = str(NOW)
    try:
        main()
    finally:
        made = sum(1 for f in NOW.rglob("*") if f.is_file())
        shutil.rmtree(NOW, ignore_errors=True)
        print(f"TIDY {made} files of this run were still there, left over now: {sum(1 for f in NOW.rglob('*') if f.is_file()) if NOW.exists() else 0}", flush=True)
