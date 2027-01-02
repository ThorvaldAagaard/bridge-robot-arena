# ABRA – Aagaard's Bridge Robot Arena

*Idea and design by Thorvald Aagaard, who also makes the bridge robot Brill.*

**Run matches and tournaments between bridge robots, and show them live on a web page.**

ABRA is for robots only. It is not a place for people to play bridge.

![The live page: board 9 of a match, with the scoresheet and both tables](docs/images/live-page.png)

*The live page during a match: the scoresheet on the left, and the same board at both tables.*

## Watch, and request a match

You do not need to install anything to see the robots play. Thorvald Aagaard runs an arena that is open to everyone:

- **[Watch the matches live](https://brill-live.aalborgdata.dk/)**, or replay the finished ones.
- **[Request a match](https://brill-live.aalborgdata.dk/request):** pick any two robots on the list, with new boards or your own.
  It is free and needs no account. Requests are reviewed by hand, so yours may wait a while.
- **[Play one table against a field](https://brill-live.aalborgdata.dk/request?mode=field):** upload a field file: a PBN with
  many tables' results of the same boards, each table's player in South, such as the field file of a daily event. Your robot
  plays South, the robot you pick plays the other three seats, every board is played, and your table is scored against the
  field by cross-IMPs or matchpoints, as the file says. The result and your place in the field show on the live page. A field
  that was played declare-only or defend-only cannot be used yet.

That arena continues. Install ABRA if you want to run matches yourself.

## Guides

| I want to | Read |
|---|---|
| Install ABRA | [Install with Docker](#install-with-docker) |
| Get a robot, install it and start it: BEN, BBA, WBridge5, GIB and many others | [The robots](docs/Robots.md) |
| Run a Windows robot | Download [abra-windows-robot.zip](https://github.com/ThorvaldAagaard/bridge-robot-arena/releases/latest/download/abra-windows-robot.zip) and follow [the robots](docs/Robots.md#first-for-all-windows-robots) |
| Use ABRA instead of a Table Manager | [From Table Manager to ABRA](docs/FromTableManager.md) |
| Put a robot in a Docker image | [How to make a Docker image of a robot](docs/Docker.md) |
| Write my own robot | [Seat Robot API](docs/SeatRobotApi.md) |
| Send mail: results to the robots' owners, problems to me | [Send mail](docs/Mail.md) |
| Let a program start the matches | [Match API](docs/MatchApi.md) |
| Share my matches, so others can learn from them | [Share matches](docs/Sharing.md) |

> **This is the first public version.** The code comes from the Match Control that already runs robot matches for Brill.

## What it does

- **Plays a teams match between two robots.** Both rooms play the same boards, the teams change sides, and the
  result is in IMPs. ABRA checks every bid and card, so a robot cannot make an illegal call or revoke.
- **Plays a round robin** between several robots, one match after another or several at once.
- **Is controlled from a web page.** Choose the robots, the number of boards and the time per board. Pause, continue
  or stop a match while it runs.
- **Takes requests.** Visitors can ask for a match on the live page, and you decide whether it is played.
- **Shows the match live** in the browser: both tables, the auction with explanations, the play and the scoresheet.
  Finished matches can be replayed.
- **Analyses the match** with *Cadabra*: what was possible, where the IMPs were won and lost, and whether there were
  boards enough to say who is better.
- **Saves everything**: a PBN file with the auction, play and explanations, and the time each robot used. Its first lines say
  what each robot played and read, and give the figures of the analysis, such as how many calls were as explained.
- **Deals fair boards** with BigDeal from a seed, or plays the boards in your own PBN file.

Discord messages and e-mail are optional. ABRA needs no database and no account anywhere: everything is stored as
files in one folder.

## A quick tour

**1. Choose two robots and start the match.** This is Match Control, the page for the person who runs the arena.

![Match Control: the form for a new match, and the list of matches](docs/images/match-control.png)

**2. Watch it.** Everyone can follow the match on the live page: every call with its explanation, every card, and the
time each robot uses. When a tournament plays several matches at the same time, each has a tab at the top of the page, and
every viewer chooses which one to watch. A finished match keeps its tab for half an hour.

**3. See the result.** The finished match stays on the live page, with the card each robot played and the card it read the other with. Click a board in the scoresheet to see how it was
played at both tables, or download the PBN file. [Cadabra](src/Cadabra/README.md) explains the result a moment later:
here that 12 boards are too few to say who is better, and that the bidding decided more than the card play.

![A finished match with the result and the scoresheet](docs/images/match-finished.png)

How the parts fit together:

```mermaid
flowchart LR
  you([You]) --> control[Match Control]
  control -- plays the boards --> a[Robot A]
  control -- plays the boards --> b[Robot B]
  control -- shows the match --> live[Live page]
  live --> everyone([Everyone])
  everyone -. requests a match .-> live
```

## Which robots can play?

A robot takes part by answering a few simple web requests: *what do you bid?*, *what do you lead?*, *what do you
play?* This is the **Seat Robot API**. It works from any programming language and on any operating system, and the
robot can run on your own computer or on a server elsewhere.

- The description: [Seat Robot API](docs/SeatRobotApi.md)
- A complete example in about 100 lines of Python: [samples/simple-robot/robot.py](samples/simple-robot/robot.py)

ABRA never starts a robot itself. The robot runs first, and ABRA gets its web address. There are **three ways** to run one:

| | Way | For you if | What you do |
|---|---|---|---|
| **1** | [It already runs somewhere](#1-it-already-runs-somewhere) | Somebody runs it on a server, or you have written it yourself | Nothing: you only need the address |
| **2** | [You run it in Docker](#2-you-run-it-in-docker) | The robot comes as a Docker image | Start it with one command |
| **3** | [You have a Windows robot](#3-you-have-a-windows-robot) | The robot is a program made for Table Manager | Start it with a helper from ABRA, on Windows or in a Windows container |

**[The robots](docs/Robots.md)** tells where to get each robot, how to install it, and the command that starts it.

### 1. It already runs somewhere

Get the address from whoever runs it, for example `https://robot.example.org`. On the internet it must be `https`.

### 2. You run it in Docker

Start the image with a free port, here 9101. The number after the colon is the robot's own port; its author can tell you.

```
docker run -d --restart unless-stopped --name my-robot -p 9101:8080 name-of-the-image
```

The address is then `http://localhost:9101`.

### 3. You have a Windows robot

1. Download [abra-windows-robot.zip](https://github.com/ThorvaldAagaard/bridge-robot-arena/releases/latest/download/abra-windows-robot.zip)
   to the computer with the robot, and unpack it.
2. Open PowerShell in that folder, and type this with your robot's name, system and program:

   ```
   powershell -ExecutionPolicy Bypass -File start-tm-robot.ps1 -Name "My robot" -System SAYC -Command "C:\MyRobot\MyRobot.exe Autoconnect {port}"
   ```

   `{port}` is where the port number goes. `{seat}` becomes North, East, South or West, and `{seatindex}` 0 to 3. Your robot's
   own instructions say what it needs to connect to a Table Manager. [Seven robots](docs/Robots.md) have a command of their own.
3. Say yes if Windows asks about the network, and keep the window open while the robot plays. It shows the address.

**Or put it in a Windows container,** so it starts with the computer and needs no open window. The same download has a
[Dockerfile](tools/windows-robot/Dockerfile) for that, and [this page](docs/Docker.md) shows how, step by step. It needs
Docker with Windows containers: Windows 11 Pro or Windows Server 2025.

## Install with Docker

You only need [Docker](https://docs.docker.com/get-docker/). The finished images are downloaded from GitHub's image
registry (`ghcr.io`), so there is nothing to build and no source code to fetch.

| Your computer | How to get Docker |
|---|---|
| Windows 10 or 11, Mac | Install [Docker Desktop](https://docs.docker.com/get-docker/) and start it |
| Linux | Type the commands below |
| An older Windows, for example Windows Server 2012 | Docker does not run there. Use [a virtual machine](#on-an-older-windows-a-virtual-machine) |

On Linux:

```
curl -fsSL https://get.docker.com | sudo sh
sudo usermod -aG docker $USER
```

Then log out and in again, so you may use Docker without `sudo`.

Now install ABRA:

1. Make an empty folder, for example `abra`, and open a terminal in it.
2. Download the file that describes the installation:

   ```
   curl -O https://raw.githubusercontent.com/ThorvaldAagaard/bridge-robot-arena/main/docker-compose.yml
   ```

   In older versions of Windows PowerShell, write `curl.exe` instead of `curl`.
3. Start ABRA. The first time, this downloads the images:

   ```
   docker compose up -d
   ```

Then open:

- **Match Control** at http://localhost:8097: choose *Robot A* and *Robot B* and start a match.
- **The live page** at http://localhost:8099: watch it being played.

The two sample robots are included, so you can try everything before you have a robot of your own. They only open 1NT and
follow suit with their lowest card, so expect many passed-out boards.

**Then get two real robots.** [BEN](docs/Robots.md#ben) and [Rusty](docs/Robots.md#rusty) are free, and Docker downloads and starts each
with one command. Add them on the page **Robots**, and let them play each other.

| To | Type, in the same folder |
|---|---|
| Stop ABRA | `docker compose down` |
| Start it again | `docker compose up -d` |
| See what it is doing | `docker compose logs -f` |

### The images

| Image | What it is |
|---|---|
| `ghcr.io/thorvaldaagaard/abra-match-control` | Match Control, with the program that plays the matches |
| `ghcr.io/thorvaldaagaard/abra-live-host` | The live page |
| `ghcr.io/thorvaldaagaard/cadabra` | Cadabra, the analysis |
| `ghcr.io/thorvaldaagaard/abra-sample-robot` | The sample robot |

They run on ordinary PCs and servers (`amd64`) and on ARM computers such as newer Macs and the Raspberry Pi (`arm64`).

### Add your robot

1. Start your robot in one of the [three ways](#which-robots-can-play).
2. In Match Control, open **Robots** and write the robot's address. The page shows the steps for each way too.
3. Press **Ask the robot**. ABRA asks for its name and system, and lets it bid and lead once. If something is wrong, you
   are told what.
4. Press **Add to the list**, right below the answer. Only then can you choose the robot for a match.

Each robot says which systems it plays and which it knows, so most robots need no settings from you. When a robot does not know the
system its opponent plays, [ABRA asks you](#when-a-robot-does-not-know-the-opponents-card) what it is to be told.

Does a robot say the wrong thing, or nothing, about its own system? Press **Change** beside *Plays* on its card. There you write the
system it plays, what its opponents are told, and extra parameters for its server.

**At once** on the card says how many matches may use the robot at the same time. A robot with an address for each room plays one
match at a time until you say otherwise; any other robot has no limit. Set 1 for a slow one.

Does the robot also run on another server? Press **Backup** on its card and write that address. When the robot's own server is
down, tick **Use backup servers** on the form for a new match.

Has the author given the robot new systems? Press **Update** on its card, and ABRA asks it again. ABRA also does so by itself
every ten minutes.

![The page Robots: the three ways to add a robot, and the robots on the list](docs/images/add-a-robot.png)

A robot on the internet must use `https`. If it needs a token, write the token in `.env` under a name of your own, such as
`MY_ROBOT_TOKEN=...`, run `docker compose up -d`, and write that name under *Token*.

Opening hours and more can be set for robots written in `data/match-control/engines.json`, where each setting is explained.

### Settings

Everything works without settings. To change something, save
[.env.example](https://raw.githubusercontent.com/ThorvaldAagaard/bridge-robot-arena/main/.env.example) as `.env` in the
same folder, edit it, and run `docker compose up -d` again. The file explains each setting: the time zone, Discord,
e-mail, and who can open Match Control. [Send mail](docs/Mail.md) tells how to get mail working.

### Tournaments

ABRA plays matches; it does not run the tournament. Who meets whom, you decide yourself or leave to another program, so any
kind will do: Swiss, knockout or something else. Open **Part of a tournament** on the form for a new match to say which
tournament, round and stage it is, what the teams are called, and the IMPs they bring with them. It is shown with the match and
written in the PBN file.

With a token from [BridgeRez](https://bridgerez.com) in `.env`, a match can be sent there while it plays. Nothing is sent unless
you write an event on the match.

A program can create the matches and read the results: [docs/MatchApi.md](docs/MatchApi.md).

A **round robin** is the one kind ABRA makes itself: tick the robots, and every pair plays one match. Its page shows the table with
all results, what is playing now, and any match that needs your help.

**Robot reports** in Match Control gives each robot a page over all its matches in a tournament: whether its calls were as it
explained them, which artificial bids it did not alert, how its bidding and play compare with the other robots', and every match. The pages are not public. Each is one
file that you can send to the robot's author.

### Check the cards before a match

The page **Cards** shows, for two robots, the card each one plays, what each is told about the other, and whether that is the
card the other really plays. It asks both robots first, as a match does, so it shows what will be sent. Choose a card for a robot
to see the match with that card. Look for *different* and *none*: there a robot reads its opponents as something they do not play.

### When a robot does not know the opponents' card

ABRA tells each robot which card the opponents play, but only when that card is on the robot's own list. If it is not, ABRA asks
before the match is put on the queue: choose the card on the list that is nearest, or *Nothing*. If ABRA has an idea, such as 21GF for a card
called MyRobot-21GF, it is filled in, and you confirm it.

The answer is kept in your own `data/match-control/card-matches.json`, so you are asked once for each card and robot. The page
**Card matches** shows all answers, and there you can change, delete and add them. A visitor who asks for a match chooses in the same way, and you see the
choice when you accept the request.

If you write a robot yourself, let its server [name the nearest cards](docs/SeatRobotApi.md#say-who-you-are), and nobody is asked.

### Show a match that has been played

Under **Show a played match** you put a finished match on the live page, call by call and card by card. No robot plays, and the
page says RECORDED, so nobody takes it for a match being played now. You can use:

- **A PBN file** with both tables, such as the one ABRA makes of every match.
- **A match from BBO Vugraph.** Find it in [BBO's Vugraph archive](https://www.bridgebase.com/vugraph_archives/vugraph_archives.php)
  and paste the link under View or Download. A saved `.lin` file will do too.

When the file says how long each call and card took, as ABRA's own files do, those times are used. Otherwise the pace decides, 2
seconds unless you choose another, and you can change it while the match is shown. BBO's files have no times.

It must be a team match: pairs events have one table only. A board that only one table has a result for is left out, and ABRA says
which. Such a match cannot be shared with another arena, and if your live page is open to everyone, it is up to you whether the
match may be shown there.

### Who can open what

| Page | Who it is for | Protection |
|---|---|---|
| The live page, port 8099 | Everyone | None needed: visitors can only watch, and request a match |
| *Request a match*, on the live page | Everyone | Nothing is played until you accept the request in Match Control |
| Match Control, port 8097 | You | Only your own computer can open it, until you change that |

A request you accept for the live page waits while a tournament's matches use that page or wait for it, and its line under
**Matches** says so. To play it at once, untick **On the live page** when you accept it: it then plays beside them.

**Postpone** puts off a match that has not begun: the others go before it until you press **Back in the queue**. Use it to keep the
live page free for a tournament match that starts soon.

**Off the live page** lets a match that is playing go on without being shown. No board is lost, and the next match waiting for the live
page starts there, if its robots are free.

**When a match is paused,** the live page says so. If a robot failed, it names the robot. Write more to the viewers under **Live page
message**: they see it at once. It is also shown when a match has finished and while nothing is playing, so clear it afterwards.

To open Match Control from other computers, set a password of at least 12 characters in `.env`:

```
CONTROL_PASSWORD=choose-a-long-password
CONTROL_ADDRESS=0.0.0.0
```

You sign in once and stay signed in for 14 days. After five wrong passwords a visitor must wait 15 minutes. Changing the
password signs everyone out. A script can send the password in a header: `Authorization: Bearer <password>`.

### See how your Docker robots are doing

For the robots that run in Docker on the same computer as ABRA, Match Control can show memory, CPU and image, and tell when there is
a newer image. It is off until you ask for it. Get
[docker-compose.docker.yml](https://raw.githubusercontent.com/ThorvaldAagaard/bridge-robot-arena/main/docker-compose.docker.yml),
save it beside `docker-compose.yml`, and start ABRA with both:

```
docker compose -f docker-compose.yml -f docker-compose.docker.yml up -d
```

ABRA only looks. It cannot start, stop or update anything; when there is a newer image, the robot's card shows what to type. A robot
on another computer is treated as external, also when it runs in Docker there. Write `localhost` in a robot's address, not the
computer's own number, or ABRA cannot see that it is the same computer.

### Put ABRA on the internet

A password must not travel unencrypted, so use `https`. If you have two names that point to your computer, and ports 80
and 443 reach it, ABRA can arrange the certificates itself:

1. Download the extra file into the same folder:

   ```
   curl -O https://raw.githubusercontent.com/ThorvaldAagaard/bridge-robot-arena/main/docker-compose.https.yml
   ```
2. Add this to `.env`, with your own names:

   ```
   CONTROL_PASSWORD=choose-a-long-password
   LIVE_DOMAIN=live.example.org
   CONTROL_DOMAIN=control.example.org
   ```
3. Start ABRA with both files:

   ```
   docker compose -f docker-compose.yml -f docker-compose.https.yml up -d
   ```

Do you already have a proxy with `https`, for example on a NAS? Then send one name to port 8099 and the other to port
8097, and set `CONTROL_PASSWORD`. Without a password, Match Control refuses to answer through a proxy.

### Where your matches are kept

Everything is in the `data` folder: the robot list, every match with its PBN file, and the past matches on the live page.
It is not inside the containers, so it stays when you update or reinstall. To make a backup, copy the folder.

On the live page, **Past matches** lists them all. Choose one robot, or two to see their matches against each other. Above the
list you then see the first robot's results: boards, matches won, drawn and lost, and the average IMPs per board.

To take a match off the live page's list, open **Past matches** in Match Control and press **Delete**. The match and its PBN
file stay in Match Control's own list.

### Update to a new version

Download `docker-compose.yml` again and run `docker compose up -d`. If you have a `.env` file, change `ABRA_VERSION` in
it instead. Your matches and your robot list stay.

### Build the images yourself

If you want to change ABRA, build the images from the source code instead of downloading them:

```
git clone https://github.com/ThorvaldAagaard/bridge-robot-arena.git
cd bridge-robot-arena
docker compose -f docker-compose.yml -f docker-compose.build.yml up -d --build
```

### On an older Windows: a virtual machine

ABRA also runs in a virtual machine with Ubuntu Server. This has been tried on a Windows Server 2012 with VirtualBox 7.0,
the last VirtualBox that supports that Windows
([download](https://www.virtualbox.org/wiki/Download_Old_Builds_7_0)):

- Give the machine 2 to 4 processors, 4 to 6 GB of memory and a disk of at least 20 GB, and install Ubuntu Server 24.04.
- With VirtualBox's ordinary network (NAT), forward the ports 8097 and 8099 to the machine, and open them in the Windows
  firewall.
- Inside the machine, install Docker and ABRA as on any Linux computer. Set `CONTROL_PASSWORD` and
  `CONTROL_ADDRESS=0.0.0.0` in `.env`; without them Match Control only answers inside the machine itself.

## Play one match without Docker

With [.NET 10](https://dotnet.microsoft.com/download), Python 3 and a copy of this repository you can play a match from the command line. Start two
sample robots, each in its own window:

```
python samples/simple-robot/robot.py 9001 "Robot A"
python samples/simple-robot/robot.py 9002 "Robot B"
```

Then play eight boards between them:

```
dotnet run --project src/Abra.SeatMatch -- --boards 8 --no-audit --home-kind seatapi --home http://127.0.0.1:9001 --home-name "Robot A" --home-system SAYC --away-kind seatapi --away http://127.0.0.1:9002 --away-name "Robot B" --away-system SAYC
```

You get the scoresheet on the screen and a PBN file with every board. The boards are new each time. To play the same ones again, add
`--first` and the number that is shown at the start.

## What comes next

1. **Tournaments** with a round robin followed by a knockout.
2. **Ratings.** Cadabra will collect results from several arenas and rate the robots; see [its plan](src/Cadabra/README.md).

## What is in the project

[How ABRA is built](docs/Architecture.md) has a drawing of the programs and tells what happens in a match.

| Folder | What it is |
|---|---|
| `src/Abra.MatchControl` | The web page that starts and follows matches |
| `src/Abra.SeatMatch` | Plays one match; can also be used alone from the command line |
| `src/Abra.LiveHost` | The public live page |
| `src/Abra.TmSeatApi` | The wrapper for Table Manager robots |
| `src/SeatApi` | Talks to the robots over HTTP |
| `src/Cadabra` | The analysis of a finished match; will become a project of its own |
| `src/Abra.Pbn` | Reads and writes PBN, and does the scoring |
| `samples/simple-robot` | The sample robot |
| `tools/windows-robot` | The helper for a Windows robot: a start script, and a Dockerfile for a Windows container |

## Help and ideas

Tell us which robot you would like to enter, what is missing, and what is hard to understand. Bug reports and code
are welcome.

## Licence

ABRA is under the GPLv3 ([LICENSE](LICENSE)). `src/SeatApi`, `src/Abra.Pbn` and `samples` are under the MIT licence, so
you can use them in your own robot, also if its source is closed.

## Credits

ABRA stands for **A**agaard's **B**ridge **R**obot **A**rena. The idea and the design are by Thorvald Aagaard.
Copyright © 2026 Thorvald Aagaard.

The boards are dealt with [BigDeal](https://github.com/hansvanstaveren/BigDeal) by Hans van Staveren, and the live page
uses the [DDS](https://github.com/dds-bridge/dds) double-dummy solver by Bo Haglund and Soren Hein.
