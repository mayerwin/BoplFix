# Bench

Runs 2 to 8 copies of Bopl Battle against each other on one PC, without Steam, a window or a second account. Each copy
plays with made-up button presses through the game's own online code, and writes down the state of the match every few
ticks; the script then compares what the copies wrote. This is how BoplFix, BoplUnbound and other mods are tested for desyncs.

`BoplBench.dll` is a plugin that only goes into the test copies: it replaces Steam's connections with local ones, and plays.

## Prepare (once)

1. Copy the game folder somewhere outside Steam, with BepInEx in it, without any plugin.
2. Give the copy its own place for settings and replays, so that it never touches yours. In
   `BoplBattle_Data/globalgamemanagers` and `BoplBattle_Data/app.info`, replace `Johan Gronvall` by `Bopl Benchtest` (same
   length; use a tool that leaves every other byte alone).
3. Build: `dotnet build tests/bench/BoplBench.csproj -c Release -p:GameDir="<game folder>"`

## Run

```
py -3 run_bench.py NAME --game <the copy> --work <scratch folder> --bench <BoplBench.dll> --mods a.dll,b.dll --rounds 5 --fast
```

The last line says `ALWAYS IN SYNC` or `DIFFERENCES SEEN`, with errors counted; the logs are in `<scratch folder>/runs/NAME`.
Peer 0 owns the lobby.

| Option | |
|---|---|
| `--peers 3` | how many copies |
| `--mods0`, `--mods1`... | other mods for one peer, for example two versions of the same one |
| `--latency 40 --jitter 25` | delay of every message, in ms |
| `--fast` | no waiting on the screens between rounds |
| `--fault move,score,kill,platform,drift,speed,rng` | disturb peer 1's match, as a bad mod would |
| `--cfg file.cfg:Section:Key=Value[@peer]` | a setting of a mod |
| `--shots menu,local,lobby,match,results` | take pictures of those screens (only `menu`: the run ends there) |
| `--size 1600x1000` | of the window, with `--shots` |
| `--keep` | start with the mods and settings the last run in that slot left behind |
| `--slot 1` | a second run at the same time |
| `--env NAME[@peer]=VALUE` | see below |

| Variable | |
|---|---|
| `BENCH_ABILITIES=Beam,Rock` | only pick these abilities (the names of their icons) |
| `BENCH_PICKUPS=any` or names | an ability to pick up falls on a player every 3 seconds |
| `BENCH_STATIC=Type:Member=value;...` | set a static field or property of a mod |
| `BENCH_CLICKS=lobby:more_speed*2;results:reset` | click UI objects by name, with the mouse (`_` is a space) |
| `BENCH_CLICKS=menu:Mods;menu:wait*2;menu:key_downArrow;menu:over_mods_back;menu:shot` | also waits (seconds), presses keys, only points at something, takes a picture |
| `BENCH_TICKS=210,300` | when in each round `--shots match` takes its pictures |
| `BENCH_NAMES=Blobby,Goo` | names of the players |
| `BENCH_UI=1` | writes the tree of UI objects next to every picture |
| `BENCH_DUMP=round:from:to` | write everything down between two ticks of a round (round 0: all) |

Good to know: on the results screen every PC moves its own slimes, so only scores are compared there, as in the unmodified
game. `OnGUI` isn't drawn without a window, so text drawn that way isn't in the pictures. A match that stops moving writes
what it waits for (`H` lines).
