#!/usr/bin/env python3
"""Runs several copies of Bopl Battle on this PC against each other, without Steam and without a window.

  py -3 run_bench.py NAME --game DIR --bench BoplBench.dll --mods a.dll,b.dll [--mods1 ...] [options]

Peer 0 owns the lobby. --mods goes to every peer; --mods0, --mods1... replace it for one peer.
Prints one line per round (do the peers agree?) and a verdict. See README.md.
"""
import argparse, ctypes, json, os, re, shutil, subprocess, time
from pathlib import Path

ap = argparse.ArgumentParser()
ap.add_argument("name")
ap.add_argument("--game", required=True, help="a COPY of the game folder, prepared as README.md says")
ap.add_argument("--work", required=True, help="scratch folder for the instances and their logs")
ap.add_argument("--bench", required=True)
ap.add_argument("--mods", default="")
ap.add_argument("--peers", type=int, default=2)
ap.add_argument("--rounds", type=int, default=5)
ap.add_argument("--seed", type=int, default=1)
ap.add_argument("--slot", type=int, default=0, help="runs at the same time need different slots")
ap.add_argument("--fps", type=int, default=60)
ap.add_argument("--fast", action="store_true")
ap.add_argument("--latency", type=int, default=15)
ap.add_argument("--jitter", type=int, default=0)
ap.add_argument("--fault", default="")
ap.add_argument("--shots", default="")
ap.add_argument("--size", default="1920x1080", help="of the window, with --shots")
ap.add_argument("--every", type=int, default=15)
ap.add_argument("--timeout", type=int, default=100)
ap.add_argument("--env", action="append", default=[], help="NAME=VALUE for every peer, NAME@1=VALUE for one")
ap.add_argument("--cfg", action="append", default=[], help="file.cfg:Section:Key=Value[@peer]")
ap.add_argument("--keep", action="store_true", help="start with the mods and settings the last run in this slot left behind")
ap.add_argument("--quiet", action="store_true")
a, extra = ap.parse_known_args()
mods = {i: a.mods for i in range(a.peers)}
for i, x in enumerate(extra):
    m = re.fullmatch(r"--mods(\d)", x)
    if m: mods[int(m[1])] = extra[i + 1]

import _winapi
game, run = Path(a.game), Path(a.work) / "runs" / a.name
if run.exists(): shutil.rmtree(run)
run.mkdir(parents=True)
procs, homes = [], []
for i in range(a.peers):
    # Instances are kept and reused: Windows scans a new .exe path for up to a minute before letting it run.
    d = Path(a.work) / "instances" / f"s{a.slot}p{i}"
    (d / "BepInEx").mkdir(parents=True, exist_ok=True)
    for j in ("BoplBattle_Data", "MonoBleedingEdge", "BepInEx/core"):   # a cleanup of the temp folder may have taken them
        if not (d / j).exists(): _winapi.CreateJunction(str(game / j), str(d / j))
    for f in ("BoplBattle.exe", "UnityPlayer.dll", "winhttp.dll", "doorstop_config.ini"):
        if not (d / f).exists(): shutil.copy(game / f, d / f)
    for x in ("plugins", "config") if not a.keep else ():
        shutil.rmtree(d / "BepInEx" / x, ignore_errors=True); (d / "BepInEx" / x).mkdir()
    for x in [*d.glob("*.log"), *d.glob("*.png"), *(d / "BepInEx").glob("*.log"), *d.glob("clicked")]: x.unlink()
    homes.append(d)
    for f in [a.bench] + [m for m in mods[i].split(",") if m] if not a.keep else ():
        if Path(f).is_dir(): shutil.copytree(f, d / "BepInEx/plugins", dirs_exist_ok=True)
        else: shutil.copy(f, d / "BepInEx/plugins")
    cfgs = {}
    for c in a.cfg:
        body, _, peer = c.partition("@")
        if peer and int(peer) != i: continue
        file, sec, kv = body.split(":", 2)
        cfgs.setdefault(file, {}).setdefault(sec, []).append(kv.replace("=", " = ", 1))
    for file, secs in cfgs.items():
        (d / "BepInEx/config" / file).write_text("\n".join(f"[{s}]\n" + "\n".join(k) for s, k in secs.items()) + "\n")
    env = dict(os.environ, BENCH_INDEX=str(i), BENCH_PEERS=str(a.peers), BENCH_PORT=str(47110 + a.slot * 10), BENCH_SEED=str(a.seed),
               BENCH_ROUNDS=str(a.rounds), BENCH_FPS=str(a.fps if not a.fast else 1000), BENCH_FAST="1" if a.fast else "0",
               BENCH_LATENCY=str(a.latency), BENCH_JITTER=str(a.jitter), BENCH_FAULT=a.fault, BENCH_SHOTS=a.shots,
               BENCH_OUT=str(d), BENCH_EVERY=str(a.every))
    for e in a.env:
        k, v = e.split("=", 1); k, _, peer = k.partition("@")
        if not peer or int(peer) == i: env[k] = v
    args = [str(d / "BoplBattle.exe"), "-batchmode", "-logFile", str(d / "unity.log")]
    args += ["-screen-width", a.size.split("x")[0], "-screen-height", a.size.split("x")[1], "-screen-fullscreen", "0"] if a.shots else ["-nographics"]
    procs.append(subprocess.Popen(args, cwd=d, env=env))
    # Gentle on the PC: a few cores each. (Starting it at a lower priority makes the game hang before its first log line.)
    n = 5 if a.peers <= 2 else 3
    ctypes.windll.kernel32.SetProcessAffinityMask(int(procs[-1]._handle), ((1 << n) - 1) << (2 + n * ((a.slot * a.peers + i) % (20 // n))))
t0 = time.time()
while time.time() - t0 < a.timeout and any(p.poll() is None for p in procs): time.sleep(0.3)
timed_out = [p for p in procs if p.poll() is None]
for p in timed_out: p.kill()
for p in timed_out:
    try: p.wait(20)
    except subprocess.TimeoutExpired: print("  WARNING: an instance is slow to end, its slot isn't free yet")
time.sleep(0.5)
for i, d in enumerate(homes):
    for x in [*d.glob("*.log"), *d.glob("*.png")]: shutil.copy(x, run / f"p{i}-{x.name}")
    if (d / "BepInEx/LogOutput.log").exists(): shutil.copy(d / "BepInEx/LogOutput.log", run / f"p{i}-bepinex.log")

# ---- do the peers agree? ----
data, done, errs, info = [], [], [], []
for i in range(a.peers):
    f, s = run / f"p{i}-state-{i}.log", {}
    text = f.read_text(errors="replace") if f.exists() else ""
    lines = text[:text.rfind("\n") + 1].splitlines()   # a killed instance leaves half a line
    for l in lines:
        w = l.split(" ")
        if w[0] == "S" and len(w) > 7: s[(int(w[1]), int(w[2]))] = w
        elif w[0] == "DONE": done.append(l)
        elif w[0] == "E": errs.append(f"peer {i}: {l[:400]}")
        elif w[0] in "TG": info.append(f"peer {i}: {l}")
    data.append(s)
rounds = sorted({k[0] for s in data for k in s})
summary = []
def players(w): return {int(x.split(":")[0]): [float(v) for v in x.split(":")[1].split(",")] for x in w[7:] if re.match(r"^\d+:", x)}
for r in rounds:
    if r > a.rounds: continue
    common = sorted(t for (q, t) in data[0] if q == r and all((r, t) in s for s in data[1:]))
    row = dict(round=r, compared=len(common), objects=0, players=0, rng=0, first=None, last=None, maxdist=0.0, score=True)
    for t in common:
        base = data[0][(r, t)]
        for s in data[1:]:
            o = s[(r, t)]
            bad = [base[3] != o[3], base[4] != o[4], base[5] != o[5]]
            for k, b in zip(("objects", "players", "rng"), bad): row[k] += b
            if any(bad):
                row["first"] = t if row["first"] is None else row["first"]; row["last"] = t
            pb, po = players(base), players(o)
            for p in pb:
                if p in po:
                    if pb[p][3] > 0 and po[p][3] > 0: row["maxdist"] = max(row["maxdist"], ((pb[p][4]-po[p][4])**2 + (pb[p][5]-po[p][5])**2) ** .5)
                    row["score"] = pb[p][:3] == po[p][:3]  # judged on the last common tick
    summary.append(row)
    if not a.quiet: print(f"  round {r}: {row['compared']} checks, differing: objects {row['objects']} players {row['players']} rng {row['rng']}"
          + (f", from tick {row['first']} to {row['last']}, up to {row['maxdist']:.1f} apart, final score {'same' if row['score'] else 'DIFFERENT'}" if row["first"] is not None else ""))
clean = bool(summary) and all(r["first"] is None for r in summary)
if not a.quiet:
    for l in info + done: print("  " + l)
for l in errs[:6]: print("  ERROR " + l)
mode = "ALWAYS IN SYNC" if clean else ("NOTHING COMPARED" if not summary else "DIFFERENCES SEEN")
print(f"{a.name}: {mode}; rounds {len(summary)}/{a.rounds}, checks {sum(r['compared'] for r in summary)}, errors {len(errs)}, {'TIMED OUT, ' if timed_out else ''}{time.time()-t0:.0f} s")
(run / "summary.json").write_text(json.dumps(summary))
