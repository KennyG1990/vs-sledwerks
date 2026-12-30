"""Play the sled in the real game window (the dev editor without a screen), with keys and mouse. Needs the vs-live repository beside this one, or VS_LIVE that says where it is.
Usage: hands.py pup,dogs ZIP... (also sled: a bred team, breed: from two wild ones), one after the other in the same world (the mod ZIPs to play with; Sled Hands is built and added here). SIZE=1280x720 and SLED_FILM=1 are optional."""
import importlib.util, json, os, re, shutil, subprocess, sys, time, uuid, zipfile
from pathlib import Path
REPO = Path(__file__).resolve().parents[1]; ROOT = Path(os.environ.get("VS_LIVE") or REPO.parent / "vs-live"); T = REPO / "run/hands"; T.mkdir(parents=True, exist_ok=True); GAME = Path(os.environ["APPDATA"]) / "Vintagestory"
part, zips = sys.argv[1], [Path(z) for z in sys.argv[2:]]; tag = uuid.uuid4().hex[:6]; run = T / f"{part.replace(',', '-')}-{tag}"; mods = run / "data/Mods"; shots = run / "shots"; mods.mkdir(parents=True); shots.mkdir()

obj = T / "obj"; obj.mkdir(exist_ok=True); sled = next(z for z in zips if "sled" in z.name.lower()); atlas = next(z for z in zips if "atlas" in z.name.lower()); lib = run / "lib"; lib.mkdir()
for z in (sled, atlas):
    with zipfile.ZipFile(z) as f: [f.extract(n, lib) for n in f.namelist() if n.endswith(".dll") and "/" not in n]
refs = [GAME / "VintagestoryAPI.dll", GAME / "VintagestoryLib.dll", GAME / "Mods/VSSurvivalMod.dll", GAME / "Mods/VSEssentials.dll", GAME / "Lib/0Harmony.dll", GAME / "Lib/OpenTK.Graphics.dll", GAME / "Lib/OpenTK.Mathematics.dll", GAME / "Lib/protobuf-net.dll", *lib.glob("*.dll")]
(obj / "SledHands.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>SledHands</AssemblyName><EnableDefaultCompileItems>false</EnableDefaultCompileItems><AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath><GenerateDependencyFile>false</GenerateDependencyFile></PropertyGroup>
<ItemGroup><Compile Include="{REPO / 'tests/SledHands'}\\*.cs" />{"".join(f'<Reference Include="{r}" Private="false" />' for r in refs)}</ItemGroup></Project>""", "utf-8")
b = subprocess.run(["dotnet", "build", str(obj), "-c", "Release", "-o", str(obj / "out"), "-v", "q", "-nologo"], capture_output=True, text=True)
if b.returncode: sys.exit("\n".join(sorted({l for l in b.stdout.splitlines() if "error" in l})[:20]))
if part == "build": print("BUILT"); shutil.rmtree(run); sys.exit()
with zipfile.ZipFile(mods / "sledhands.zip", "w") as f: f.write(obj / "out/SledHands.dll", "SledHands.dll"); f.write(REPO / "tests/SledHands/modinfo.json", "modinfo.json")
for z in zips: shutil.copyfile(z, mods / z.name)

os.environ["VSLIVE_API_PORT"] = os.environ.get("CLIENT_PORT", "47830"); sys.dont_write_bytecode = True; sys.path.insert(0, str(ROOT / "scripts/harness/hotload8"))
import test as h
spec = importlib.util.spec_from_file_location("cb1", ROOT / "scripts/harness/crossbow1/test.py"); cb1 = importlib.util.module_from_spec(spec); spec.loader.exec_module(cb1)
assert not h.repo_processes("VsLive.Editor", "VsLive.Engine"), "dev editor already running"
def shot(to):
    """A busy computer may not draw a picture in time. That is no reason to end the run."""
    for i in range(4):
        try: return cb1.save_shot_fast(to)
        except Exception as e: why = e; time.sleep(2)
    print(f"NO PICTURE {to.name}: {why}", flush=True)
blank = run / "blank"; (blank / "assets/sledblank/lang").mkdir(parents=True); (blank / "assets/sledblank/lang/en.json").write_text("{}"); (blank / "modinfo.json").write_text(json.dumps(dict(type="content", modid="sledblank", name="Blank", version="0.0.1", dependencies={"game": "1.22.0"})))
env = os.environ.copy(); env.update(VSLIVE_DATA_PATH=str(run / "data"), VSLIVE_PREFS_PATH=str(run / "prefs.json"), VSLIVE_MCP_AGENTS_PATH=str(run / "agents.json"), VSLIVE_LAYOUT_PROFILE="sled-" + tag, VSLIVE_MUTE="1", VSLIVE_HEADLESS="1", VSLIVE_SCRUB_SIGNIN="1")
for k in ("VSLIVE_TEST_WORLD", "VSLIVE_MCP_TOKEN", "SLED_FILM"): env.pop(k, None)
if os.environ.get("SLED_FILM"): env["SLED_FILM"] = str(run / "sled.mp4")
for k in ("VSLIVE_DATA_PATH", "VSLIVE_PREFS_PATH", "VSLIVE_MCP_AGENTS_PATH"): os.environ[k] = env[k]
world = "sled-" + tag; log = run / "data/Logs/client-main.log"; t0 = time.time(); failed = 0
def say(*a):
    global failed; failed += str(a[0]).startswith("FAIL"); print(f"[{time.time() - t0:4.0f}s]", *a, flush=True)
wide, high = os.environ.get("SIZE", "1280x720").split("x"); start = subprocess.STARTUPINFO(); start.dwFlags |= subprocess.STARTF_USESHOWWINDOW; start.wShowWindow = 4
ed = subprocess.Popen([str(ROOT / "bin/VsLive.Editor.exe"), "--headless", "--play", "--width", wide, "--height", high, "--api-port", str(h.G), "--world", world, "--mod", str(blank)], cwd=ROOT, env=env, startupinfo=start)
try:
    h.wait(lambda: h.editor("state").get("pid") == ed.pid, 90)
    # On a busy computer the game may need longer than one request waits for. Ask again, for as long as it is alive.
    def ask(path, body, seconds=180): h.wait(lambda: (h.api(path, body), True)[1], seconds)
    try: h.ready(world)
    except OSError as e: say("slow:", str(e)[:120]); ask("dialogs/close", {}); h.wait(lambda: h.api("status")["paused"] is False, 180)
    say("in world")
    for c in ("/time set 11:00", "/time speed 0", "/weather setprecip -1", "/weather acp 0", "/weather setw lightbreeze", "/gamemode survival"): ask("command", {"text": c})
    ask("viewport", {"mode": "free", "cameraMode": "firstperson"}); time.sleep(4); seen = 0
    for part in part.split(","):
      ask("command", {"text": ".hands " + part}); say("----", part); end = time.time() + 900; done = False
      while time.time() < end and not done:
        lines = [l for l in log.read_text("utf-8", "replace").splitlines() if "[hands]" in l]
        for l in lines[seen:]:
            t = l.split("[hands] ", 1)[1]
            if t.startswith("SHOT "): shot(shots / (t[5:].strip() + ".png"))
            else: say(t[:400])
            done |= t.startswith("DONE")
        seen = len(lines); time.sleep(.1)
        if (run / "data/Logs/client-crash.log").exists(): say("FAIL the game crashed"); break
        if (run / "stop").exists(): say("FAIL stopped by hand"); break        # an empty file called stop ends the run in an orderly way
      if not done: say("FAIL TIMEOUT"); break
finally:
    try: cb1.stop_and_close_editor(ed.pid); say("closed", h.repo_processes("VsLive.Editor", "VsLive.Engine"))
    except Exception as e:
        say("FAIL the game did not close by itself:", e)      # only the one started here is ended
        ask = "Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -like '*" + run.name + "*' -and $_.Name -like 'VsLive.E*' } | ForEach-Object { taskkill /F /PID $_.ProcessId }"
        print(subprocess.run(["powershell", "-NoProfile", "-Command", ask], capture_output=True, text=True).stdout)
    for n in ("clientsettings.json", "clientsettings.json.bkp", "clientsettings.bkp"): (run / "data" / n).unlink(missing_ok=True)   # these copies hold sign-in data
    errs = {l[20:260] for f in ("client-main.log", "server-main.log") if (run / "data/Logs" / f).exists() for l in (run / "data/Logs" / f).read_text("utf-8", "replace").splitlines() if re.search(r"\[(Error|Fatal)\]", l)}
    print("FAIL" if errs else "PASS", "no errors in the logs of the game:", len(errs)); print("\n".join(sorted(errs)[:12])); print(run)
sys.exit(1 if failed or errs else 0)
