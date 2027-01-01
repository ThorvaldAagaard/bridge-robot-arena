# The robots: where to get them, how to install and start them

ABRA has no robots of its own apart from two simple samples. This page tells, for each well-known robot, **where to get it**, **how to
install it** and **how to start it** for ABRA.

**You can get these yourself:**

| Robot | Price | Where to get it | How it runs |
|---|---|---|---|
| [BEN](#ben) | Free | Docker downloads it | In Docker, with one command |
| [Rusty](#rusty) | Free | Docker downloads it. [Its home page](https://bridge-craftwork.com/) | In Docker, with one command |
| [Contr52](#contr52) | Free | Docker downloads it. [Source code](https://github.com/irom77/contr52) | In Docker, with one command |
| [BBA](#bba) | Free | [Its home page](https://sites.google.com/view/bbaenglish) | On Windows, with a script from ABRA |
| [WBridge5](#wbridge5) | Free | [wbridge5.com](http://www.wbridge5.com/) | On Windows, with a script from ABRA, or [in Docker](Docker.md#wbridge5-step-by-step) |
| [Ray's Bridge Game](#rays-bridge-game) | See its page | [raysbridgegame.com](https://raysbridgegame.com/) | On Windows, with a script from ABRA |
| [Shark Bridge](#shark-bridge) (PowerShark) | See its page | [thesharkbridgecompany.com](https://www.thesharkbridgecompany.com/shark-bridge-game) | On Windows, with a script from ABRA |
| [Q-Plus Bridge](#q-plus-bridge) | Costs money; there is a trial version | [q-plus.com](https://www.q-plus.com/engl/home_f.htm) | On Windows, with a script from ABRA |
| [Micro Bridge](#micro-bridge) | Free | Docker downloads it. [Its home page](https://www.jcbl.or.jp/home/enjoy/microbridge/tabid/1837/Default.aspx) (in Japanese) | In Docker, with one command, or on Windows, with a script from ABRA |
| [GIB](#gib) | No longer sold | You must have it already | On Windows, with a script from ABRA |

**For these you must ask the author:**

| Robot | More about it | Ask for | Read |
|---|---|---|---|
| Brill | [Brill Bridge Challenge](https://brill.aalborgdata.dk/) | Permission to download the Docker image | [Robots in Docker](#robots-in-docker-that-you-must-ask-for) |
| BrilliaNN | [Brill Bridge Challenge](https://brill.aalborgdata.dk/) | Permission to download the Docker image | [Robots in Docker](#robots-in-docker-that-you-must-ask-for) |
| Lia | [IntoBridge](https://intobridge.com/), where it plays | Permission to download the Docker image | [Robots in Docker](#robots-in-docker-that-you-must-ask-for) |
| Pidgin | [Try it](https://bridge.localgeek.jp/), [source code](https://github.com/hsperr/pidgin) | Permission to download the Docker image | [Robots in Docker](#robots-in-docker-that-you-must-ask-for) |
| Creole | [Try it](https://bridge.localgeek.jp/) | Permission to download the Docker image | [Robots in Docker](#robots-in-docker-that-you-must-ask-for) |
| BRL | [Source code](https://github.com/harukaki/brl) | It is inside Pidgin's image: ask for that one | [Robots in Docker](#robots-in-docker-that-you-must-ask-for) |
| CardBot | [The framework it is built on](https://github.com/frigoow/cardbot-framework) | Permission to download the Docker image | [Robots in Docker](#robots-in-docker-that-you-must-ask-for) |
| RoboBridge | No longer sold or given to the public | Permission to download the Docker image | [Robots in Docker](#robots-in-docker-that-you-must-ask-for) |
| BBA ZBridge | [ZBridge](https://zbridge.club/), where it plays | The Docker image, or the address | [Robots in Docker](#robots-in-docker-that-you-must-ask-for) |
| OpenBridge | [openbridgeclub.com](https://openbridgeclub.com/), where it plays | The address and a token | [Robots at their authors](#robots-that-run-at-their-authors) |
| DownTwo | It has no page | The address and a token | [Robots at their authors](#robots-that-run-at-their-authors) |
| Tenace | [Source code](https://github.com/daniell76/tenace) | The address and a token | [Robots at their authors](#robots-that-run-at-their-authors) |
| BBO BEN | [Bridge Base Online](https://www.bridgebase.com/), where it plays | The address | [Robots at their authors](#robots-that-run-at-their-authors) |
| Bridge Baron | [About it](https://www.computerbridge.se/bridge-baron-29/) | The address | [Robots at their authors](#robots-that-run-at-their-authors) |
| Meadowlark | [meadowlarkbridge.com](https://meadowlarkbridge.com/) | The address | [Robots at their authors](#robots-that-run-at-their-authors) |
| MortyAI, MortyAINovel | Built on BEN; they have no page | The address | [Robots at their authors](#robots-that-run-at-their-authors) |

**Not supported at the moment:** [Jack, Blue Chip Bridge, Bridge Captain and Jethro](#not-supported-at-the-moment).

You can read about each robot, and who made it, on [Brill Bridge Challenge](https://brill.aalborgdata.dk/#robots), where most of them play every day.
[computerbridge.se](https://www.computerbridge.se/) tells about the older programs.

Is yours not here? [Another robot, or your own](#another-robot).

Do you want a robot in a Docker container? [How to make a Docker image of a robot](Docker.md).

## First, for all Windows robots

1. On the computer with the robot, download
   [abra-windows-robot.zip](https://github.com/ThorvaldAagaard/bridge-robot-arena/releases/latest/download/abra-windows-robot.zip).
2. Unpack it, for example to `C:\abra-windows-robot`.
3. Open that folder in the File Explorer, write `powershell` in the address line at the top, and press Enter.

Type the robot's command, below, in that window. When the robot is ready, the window shows an address. Write it in ABRA on the page
**Robots**, and press **Ask the robot**. Say yes if Windows asks about the network. Keep the window open while the robot plays; Ctrl+C stops it.

The windows of some robots open and close by themselves while they play: leave them alone.

Two robots on the same computer need different ports: add `-Port 9111` to the second one. Each robot uses two ports, here 9111 and 9112.

## BEN

An [open-source robot](https://github.com/lorserker/ben) with neural networks.

**Get, install and start it:** you need [Docker](https://docs.docker.com/get-docker/). This command does the rest:

```
docker run -d --restart unless-stopped --name ben -p 8085:8085 ghcr.io/lorserker/ben-play:latest
```

| | |
|---|---|
| Address in ABRA | `http://localhost:8085`, for both rooms |
| Systems | It tells ABRA which ones it plays; choose one on the form for a match |
| Needs | About 4 GB of memory. The first answer can take a few minutes, while it loads its networks |

**BENCB** is BEN with another card player, CardBot, from the same container. Add it to ABRA as a second robot, with the address
`http://localhost:8085?playEngine=BENCB`.

**Muppet** is BEN with the strong pass bidding of [BRL](https://github.com/harukaki/brl) and CardBot's card play: a pass can be a strong
hand, and 1C is weak. It needs BEN 0.9.0.11 or later and a container of its own, which takes as much memory as BEN's:

```
docker run -d --restart unless-stopped --name muppet -p 8086:8085 ghcr.io/lorserker/ben-play:latest python3 gameapi.py --config config/Muppet.conf --host 0.0.0.0 --allowed-hosts "*"
```

Its address in ABRA is `http://localhost:8086`. It does not explain its calls.

## Rusty

An [open-source robot](https://github.com/bridge-craftwork/rusty-bidding-bot) that bids by written rules. The same container has CardBot,
which plays the cards for it.

**Get, install and start it:** you need [Docker](https://docs.docker.com/get-docker/). This command does the rest:

```
docker run -d --restart unless-stopped --name rusty -p 8006:8006 ghcr.io/bridge-craftwork/rusty-seat-service:latest-combined
```

| | |
|---|---|
| Address in ABRA | `http://localhost:8006`, for both rooms |
| System it plays | Write `GIB-BBO`: it plays nearly the same 2/1 as GIB on BBO, and does not tell ABRA its system |
| Needs | About 1 GB of memory, and an ordinary PC processor (amd64): there is no image for ARM |

## Contr52

An [open-source robot](https://github.com/irom77/contr52) built on Creole. It bids GIB's 2/1 as BBO plays it.

**Get, install and start it:** you need [Docker](https://docs.docker.com/get-docker/). This command does the rest:

```
docker run -d --restart unless-stopped --name contr52 -p 8076:8080 ghcr.io/irom77/contr52:latest
```

| | |
|---|---|
| Address in ABRA | `http://localhost:8076`, for both rooms |
| System it plays | `GIB-BBO`; it tells ABRA so itself. It reads every opponent as `GIB-BBO` too |
| Needs | About 1 GB of memory, and an ordinary PC processor (amd64): there is no image for ARM |

## BBA

Bridge Bot Analyzer, a free Windows program that plays many systems.

**Get it:** open [its home page](https://sites.google.com/view/bbaenglish) and follow the link to the download. Take `BBA.zip`.

**Install it:** unpack the zip file to a folder, for example `C:\BBA`. There is no setup program. If Windows will not start it, right-click
`BBA.exe`, choose **Properties**, and tick **Unblock**.

**Start it:**

```
powershell -ExecutionPolicy Bypass -File robots\BBA\start.ps1 -Folder "C:\BBA" -System BBA-21GF
```

| | |
|---|---|
| `-Folder` | Where `BBA.exe` is |
| `-System` | The system it plays. ABRA comes with three: `BBA-21GF` (2/1, used if you write nothing), `BBA-Sayc`, and `GIB-BBO` (2/1 as GIB plays it on BBO). You can also write the name of any `.bbsa` file in BBA's own folder, such as `Acol` or `WJ`. BBA reads its opponents as if they played the same |

Versions from December 2026 answer ABRA by themselves. Then you do not need `-System`, but choose the system on the form for each match. The
script finds out which kind you have, and copies the three systems to BBA's folder if they are not there.

## WBridge5

A free Windows program, world champion several times.

**Get it:** open [wbridge5.com](http://www.wbridge5.com/) and choose **Télécharger Wbridge5**. The page is in French; the program also speaks
English.

**Install it:** run `Wbridge5_setup.exe`, and note the folder it is installed in.

**Start it:**

```
powershell -ExecutionPolicy Bypass -File robots\WBridge5\start.ps1 -Folder "C:\WBridge5"
```

| | |
|---|---|
| `-Folder` | Where `Wbridge5.exe` is. Your own copy is not touched: WBridge5 plays from copies of it |
| System | `WBridge5-Sayc`, its own |

**The settings files.** WBridge5 reads how both sides play from `WBRIDGE5.INI`: the lines that begin with `Ns` are North-South's system, and
those with `EO` East-West's. Lines that end in `NS` or `EO`, such as `SignalNS`, say how the side leads and signals. It has to know the opponents' system as well as its own. `robots\WBridge5\cards` holds a file for each robot
it may meet, with WBridge5's system under `Ns` and the opponent's under `EO`. When it meets another opponent, WBridge5 is started again
with the file for that robot, and with the two sides changed round in the room where it sits East-West.

- The file is found by the opponent's name in ABRA: `WBridge5-GIB.INI` for the robot `GIB`.
- A robot without a file is read as GIB, which plays the most common 2/1.
- To add one, copy a file, give it the robot's name, and change the `EO` lines: 1 = plays it, 0 = does not.

| `Ns` / `EO` + | Convention | | |
|---|---|---|---|
| `1Sa`, `1SaNV` | Lowest strength of 1NT, vulnerable and not | `Landy`, `Multi_landy` | Landy, Multi-Landy |
| `2faible` | Weak twos | `Rkcb` | Roman Key Card Blackwood |
| `Texas`, `TexMin` | Transfers to the majors, to the minors | `Splinter` | Splinters |
| `Maj51SA`, `Min61SA` | 1NT may hold a five-card major, a six-card minor | `Gerber` | Gerber |
| `2SaJacoby` | Jacoby 2NT | `Bergen` | Bergen raises |
| `Mic`, `Leaping` | Michaels, Leaping Michaels | `Namyats`, `Gambling` | Namyats, Gambling 3NT |

Not every name is explained here; WBridge5 shows them all in its own settings.

## Ray's Bridge Game

A bridge program in Java that bids and plays by rules you can read and change.

**Get it:** open [raysbridgegame.com](https://raysbridgegame.com/) and choose **Download the game**. You also need
[Java 25](https://adoptium.net/) or newer, which is free.

**Install it:** put `raysbb.jar` in a folder, for example `C:\raysbb`.

**Start it:**

```
powershell -ExecutionPolicy Bypass -File robots\RaysBridgeGame\start.ps1 -Folder "C:\raysbb"
```

| | |
|---|---|
| `-Folder` | Where `raysbb.jar` is. Newer rules beside it (`rbgb9.xml`, `rbgp9.xml`) are used |
| `-Java` | Where `java.exe` is, if the script does not find it |
| System | `Rays-Sayc`, its own Standard American |

## Shark Bridge

The robot in Shark Bridge is called PowerShark.

**Get it:** open [Shark Bridge's page](https://www.thesharkbridgecompany.com/shark-bridge-game) and choose the version for Windows.

**Install it:** run the setup program, and start Shark Bridge by hand once, to see that it works.

**Start it:**

```
powershell -ExecutionPolicy Bypass -File robots\SharkBridge\start.ps1
```

| | |
|---|---|
| `-Folder` | Where `SharkBridge.exe` is, if you installed it in another place than the usual |
| System | `Shark-Sayc`: the system you have chosen in Shark Bridge for North-South |

How it reads its opponents is in `robots\SharkBridge\cards`: six systems, and the script chooses the nearest one for each robot.

## Q-Plus Bridge

**Get it:** [q-plus.com](https://www.q-plus.com/engl/home_f.htm). It costs money, and the trial version has only 52 deals. The script is for
version 17.

**Install it:** run the setup program, start Q-Plus by hand once, and activate it.

**Start it:**

```
powershell -ExecutionPolicy Bypass -File robots\QPlus\start.ps1 -Folder "C:\QBRIDGE"
```

| | |
|---|---|
| `-Folder` | Where `QBRIDGE.EXE` is |
| `-System` | What it plays: a file in Q-Plus's folder `CONFIG\BIDRULE`, without `.RCE`. Without it: `Q-SY2-X`, Q-Plus's own choice for competitions |
| System | `QPlus-21GF` |

- **Do not use Q-Plus yourself while it plays here.** Both would use the same settings. The script keeps your own settings, and puts them back
  when you stop the robot with Ctrl+C.
- It adds five systems to `CONFIG\BIDRULE` (their names begin with `C-`), so that Q-Plus understands its opponents.

## Micro Bridge

World champion in 2019. Open source (MIT licence), from the
[Japan Contract Bridge League](https://www.jcbl.or.jp/home/enjoy/microbridge/tabid/1837/Default.aspx); the page is in Japanese for now.

**Get, install and start it:** you need [Docker](https://docs.docker.com/get-docker/). This command does the rest, with no Windows and no
download from the home page:

```
docker run -d --restart unless-stopped --name micro-bridge -p 8080:8080 ghcr.io/thorvaldaagaard/micro-bridge:latest
```

| | |
|---|---|
| Address in ABRA | `http://localhost:8080`, for both rooms |
| Systems | It tells ABRA which ones it plays: `MicroBridge`, its own, if you choose none |
| Needs | An ordinary PC processor (amd64). On ARM it runs, but slowly |
| How hard it thinks | 9 of 9. An opening lead can take more than a minute. For faster matches, add `-e MB_PLAY_LEVEL=8` to the command |

It explains every call and alerts the artificial ones. It finds out who its opponents are by itself, and reads each with a system made for
them. [Its repository](https://github.com/ThorvaldAagaard/Micro-bridge) tells more, and has the maker's guides in English.

### Micro Bridge on Windows

You can also run the Windows program, Micro Bridge 14, with a script from ABRA. Download it from the home page above; it has the folders
`NormalSet` and `TournametSet` (it is spelled so). Unpack it to a folder, for example `C:\mbridge14`, and start it:

```
powershell -ExecutionPolicy Bypass -File robots\MicroBridge\start.ps1 -Folder "C:\mbridge14"
```

| | |
|---|---|
| `-Folder` | The folder with `NormalSet` and `TournametSet` in it |
| `-PlayLevel` | How hard it thinks, 1 to 9. Without it: 8. 9 plays a little better, and takes three times as long |
| System | `MicroBridge`, its own |

It plays the maker's tournament system, `MXX`, against every robot: its maker says it is the best debugged and the strongest.

## GIB

GIB 6.2, the Windows program. (The robots on Bridge Base Online are a newer GIB that you cannot get.)

**Get it:** GIB is no longer sold, and its home page is closed, so you must have it already. You also need
[TMGib.exe](https://github.com/ThorvaldAagaard/Bridge-Robot-Utilities/releases/latest/download/TMGib.exe), a free program that connects GIB
to a bridge table.

**Install it:** put `bridge.exe`, `EVAL.DAT` and `MB.TXT` from GIB together in one folder, for example `C:\GIB`, and `TMGib.exe` in another,
for example `C:\Utilities`.

**Start it:**

```
powershell -ExecutionPolicy Bypass -File robots\GIB\start.ps1 -Folder "C:\GIB" -TMGib "C:\Utilities\TMGib.exe"
```

| | |
|---|---|
| `-Folder` | The folder with the three files |
| `-TMGib` | Where `TMGib.exe` is |
| `-Deals` | How many hands GIB imagines for each card, 100 unless you say otherwise. Fewer is faster and weaker |
| `-BuiltIn` | Write this to let GIB bid as it does by itself (`GIB-BBO`) |

**Its system** is in two small files, `sys.ns` and `sys.ew`. ABRA comes with a pair, a 2/1 system called `GIB-21GF`, and the script copies
them to GIB's folder if there are none. If you have your own there, they are used and never changed.

- **It is slow.** Some cards take more than two minutes. Allow about five minutes a board.
- **It stops on some hands.** The helper sees it, starts GIB again with fewer deals, and finishes the board.

## Robots in Docker that you must ask for

These come as Docker images, but the images are not public: Brill, BrilliaNN, Lia, Pidgin, Creole, BRL,
CardBot, RoboBridge and BBA ZBridge.

1. Ask the robot's author for permission to download the image. Brill and BrilliaNN are by Thorvald Aagaard, who also made ABRA. Pidgin
   and Creole have the same author. BRL is by others, but it is in Pidgin's image, so there you ask once for both.
2. The author tells you the image's name, the robot's own port, and how to sign in. For an image on GitHub, that is:

   ```
   docker login ghcr.io
   ```
3. Start it with a free port, here 9101. The number after the colon is the robot's own port:

   ```
   docker run -d --restart unless-stopped --name the-robot -p 9101:8080 name-of-the-image
   ```
4. The address in ABRA is then `http://localhost:9101`.

## Robots that run at their author's

You install nothing. The robot runs on its author's server, and ABRA asks it over the internet.

| Robot | What you need |
|---|---|
| OpenBridge, DownTwo, Tenace | The address and a token |
| BBO BEN, Bridge Baron, Meadowlark, MortyAI, MortyAINovel | The address |

1. Ask the robot's author. Tell them how many matches you would like to play, because it is their server that does the work.
2. Did you get a token? Write it in the file `.env` beside `docker-compose.yml`, under a name you choose, and start ABRA again with
   `docker compose up -d`:

   ```
   OPENBRIDGE_TOKEN=the-token-you-got
   ```
3. In ABRA, open **Robots** and write the address. Under **Token**, write the name from `.env`, here `OPENBRIDGE_TOKEN`, not the token itself.
4. Press **Ask the robot**.

Do not publish an address or a token you were given.

**You do not know how to reach an author?** [Write to us](https://github.com/ThorvaldAagaard/bridge-robot-arena/issues), and we pass it on.

## Not supported at the moment

| Robot | Where to find it | Why |
|---|---|---|
| Jack | [jackbridge.com](https://www.jackbridge.com/eindex.htm) | It speaks a Table Manager language of its own |
| Blue Chip Bridge | No longer sold. [About it](https://www.computerbridge.se/blue-chip-bridge/) | It asks for its CD |
| Bridge Captain | Retired. [Its old page](https://web.archive.org/web/20260518182448/https://www.bridgecaptain.com/) in the Internet Archive | It bids, but plays its cards by looking at all four hands |
| Jethro | In [ZBridge](https://zbridge.club/) | Its server does not take part in ABRA matches yet |

## Another robot

**Does it answer the [Seat Robot API](SeatRobotApi.md)?** Then ABRA only needs its address.

**Is it a Windows program for Table Manager, started with a command?** Use `start-tm-robot.ps1`:

```
powershell -ExecutionPolicy Bypass -File start-tm-robot.ps1 -Name "My robot" -System SAYC -Command "C:\MyRobot\MyRobot.exe Autoconnect {port}"
```

`{port}` is the port number, `{seat}` North, East, South or West, and `{seatindex}` 0 to 3.

**Does it need settings for each opponent?** Let the command be a script of your own that writes them and then starts the robot.
[WBridge5's](../tools/windows-robot/robots/WBridge5/seat.ps1) is an example. The helper tells the script:

| Variable | What it is |
|---|---|
| `ABRA_OPPONENT` | The opponent's name, for example `GIB`. `GIB-BBO` is a robot ABRA knows only by that card: it bids like GIB, but may signal in another way. Empty until a match has begun |
| `ABRA_SCORING` | `IMP` or `MP` |

**Must somebody press Connect?** Shark Bridge, Q-Plus and Micro Bridge can only join a table from a window, where the seat and the port are
filled in. For another program like that you need a small script that does it, and stays until the program ends.
[Shark Bridge's](../tools/windows-robot/robots/SharkBridge/connect.ps1) is an example.

Both rooms play at once. If the robot reads its settings from a file beside itself, give each side a copy of the folder, as WBridge5's
script does.
