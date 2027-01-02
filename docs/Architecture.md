# How ABRA is built

For people who want to read or change the code. To use ABRA, the [README](../README.md) is enough.

ABRA is a few small programs that talk to each other, and to the robots, over HTTP. They are written in C# for .NET 10. There is no
database: everything is kept in files.

```mermaid
flowchart LR
    organiser([Organiser])
    viewer([Viewers])
    robots[Robots]

    subgraph ABRA
        control["Match Control<br>port 8097"]
        seatmatch["SeatMatch<br>one for each match"]
        live["Live Host<br>port 8099"]
        cadabra["Cadabra<br>port 8095, inside only"]
    end

    organiser --> control
    viewer --> live
    control -- starts --> seatmatch
    seatmatch -- asks for calls and cards --> robots
    control -- asks who it is --> robots
    seatmatch -- each call and card --> live
    control -- what comes next, past matches --> live
    control -- a finished match --> cadabra
```

An arrow shows who asks whom. A robot never contacts ABRA, and ABRA never starts a robot.

## The programs

| Folder in `src` | What it does |
|---|---|
| `Abra.MatchControl` | The organiser's page and the [Match API](MatchApi.md). It keeps the list of robots and matches, decides when a match can begin, and starts it |
| `Abra.SeatMatch` | Plays one match: deals, asks the robots, checks that each call and card is legal, and counts the IMPs. It can also show a match that has been played, from its file (`--replay`). It also runs alone from the command line |
| `Abra.LiveHost` | The public page: the match being played, past matches and tournaments. It can only show what it is sent |
| `Cadabra` | Reads a finished match and explains where the IMPs were won and lost. It knows nothing of the rest of ABRA |
| `Abra.TmSeatApi` | Runs on the robot's computer, not in ABRA. It starts a Table Manager robot and answers ABRA for it. [How to use it](Robots.md) |

They share three pieces of code:

| Folder in `src` | What it is |
|---|---|
| `Abra.Pbn` | Cards, deals, auctions, scores and PBN files |
| `SeatApi` | The [Seat Robot API](SeatRobotApi.md), as ABRA uses it to ask a robot |
| `Shared` | A few files that several programs compile in, such as the name and version |

The licence is GPLv3, but `Abra.Pbn`, `SeatApi` and the sample robots are MIT, so that anybody can build a robot on them. Code from the
other folders may not be copied into them.

## What happens in a match

1. The organiser chooses two robots on Match Control, or a program asks for a match through the Match API. The match is put in the queue.
2. When both robots are free, Match Control starts a SeatMatch for it.
3. SeatMatch plays every board in two rooms, with the robots changing seats. The rooms can play at the same time. For each turn it sends
   the robot its hand and everything that has happened on the board.
4. If the match is on the air, SeatMatch sends each call and card to Live Host, which passes it on to everybody watching.
5. If a robot does not answer, the match pauses after a few tries and the organiser is told why. It can be resumed where it stopped.
6. When the match is over, Match Control stores the files, sends the match to Cadabra, writes the figures in the first lines of the PBN
   file, and puts both on the live page under the past matches.

Each match is a program of its own, so one that fails cannot disturb the others.

## Where the data is

Everything is in the folder `data`, beside `docker-compose.yml`. Copy that folder, and you have a backup.

| In `data/match-control` | |
|---|---|
| `engines.json`, `engines.edits.json` | The robots, and what was changed or added on the page **Robots** |
| `card-matches.json` | What a robot is told about a card it does not know, as answered on the pages |
| `jobs.json`, `events.json` | The matches and the tournaments |
| `matches/` | A folder for each match, with its PBN, log and analysis |
| `tournament-reports/` | The robots' reports over a tournament. They are made again when needed |
| `shared-matches.json` | Which matches have been [shared](Sharing.md) |

| In `data/live-host` | |
|---|---|
| `past/` | The past matches on the public page |
| `requests.json` | Matches that visitors have asked for |
| `shared/` | Matches that other arenas have [shared](Sharing.md) with this one |

## Who can reach what

- **Match Control** is for the organiser. It answers only on its own computer unless you change `CONTROL_ADDRESS`, and then it should
  have a password.
- **The live page** is public and has no buttons that change anything. Visitors can ask for a match, and the organiser decides.
- Matches are sent to Live Host on port 8098, which is not open outside Docker.

## The tests

`dotnet test Abra.slnx` runs them all. Each folder in `tests` belongs to a program in `src`. The tests of `Abra.TmSeatApi` also play
whole boards with a small Table Manager robot in Python, `tests/tm-test-robot`. Tests that need a program you don't have are skipped.
