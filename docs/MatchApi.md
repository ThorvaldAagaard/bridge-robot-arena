# Match API

This is how a program asks ABRA to play a match, and reads the result. Use it for a tournament: your program decides who meets
whom, and ABRA plays. Any kind of tournament will do, because ABRA does not need to know its rules.

All addresses are on Match Control, for example `http://localhost:8097`. If Match Control has a password, send it with every
request:

```
Authorization: Bearer your-password
```

## Which robots are there?

`GET /api/engines` gives the list. Use a robot's `name`. `cards.cards` are the systems it can play, and `cards.default` is the
one it plays when you choose none.

## Start a match

`POST /api/matches`, with the fields as a form (`multipart/form-data` or `application/x-www-form-urlencoded`):

```
curl -H "Authorization: Bearer your-password" \
  -F home=BEN -F away=Lia -F boards=16 -F seed=cup-round-3 \
  -F tournament="Winter Cup" -F stage=Swiss -F round=3 \
  http://localhost:8097/api/matches
```

The answer is the match as JSON. Keep its `id`. If something is wrong, you get status 400 and a sentence that says what.

### The match

| Field | What it is |
|---|---|
| `home`, `away` | The two robots. Needed |
| `homeCard`, `awayCard` | The systems they play. Without it: the robot's default |
| `boards` | How many boards. Needed |
| `seed` | A text. The same seed gives the same boards, so all matches of a round can play the same. Without it: new random boards |
| `pbn`, `start` | Or a PBN file with the boards, and the first board in it to play |
| `title` | The title on the live page. Without it, ABRA makes one from the tournament's fields |
| `stream` | `true`: show it on the live page. Such matches play one after another |
| `parallel` | `true`: play it beside other matches, not on the live page |
| `liveWhenIdle` | With `parallel`: show it on the live page while nothing else is there. A tournament's matches that play at the same time each get a tab there |
| `reference` | Your own name for the match, at most 100 characters. See below |
| `timePerBoard` | Thinking time in seconds for a board. Without it: 120 |

**Give every match a `reference`**, for example your own number for it. If you get no answer, send the same request again: a
reference makes one match only, and you get that match back. To play it over, use a new reference.

### The tournament

Everything here is optional.

| Field | What it is |
|---|---|
| `tournament` | Its name |
| `round` | A number from 1 |
| `stage` | For example `Swiss`, `Round robin`, `Quarter-final`, `Semi-final` or `Final` |
| `tournamentUrl` | Its page. The live page links to it while the match is there |
| `homeTeam`, `awayTeam` | What the teams are called, when that is not the robot's name |
| `homeCarry`, `awayCarry` | IMPs a team brings into the match, for example `12.5` |
| `bridgerezEvent` | Send the match to this event on BridgeRez while it plays. Match Control needs `BRIDGEREZ_TOKEN` in `.env` |
| `lastMatch` | `true`: BridgeRez is told that the tournament is over when this match ends |

BridgeRez places a match by its round and its teams. Give every match a round, and a team the same name every time. The carry-over
is not sent as a separate figure to BridgeRez.

## Show a match that has been played

`POST /api/played-matches` puts a finished team match on the live page, without any robot. Send the fields as a form:

| Field | What it is |
|---|---|
| `file` | A PBN file, or a BBO file (`.lin`), with both tables |
| `link` | Or a match in BBO's Vugraph archive: its link, or its number |
| `title` | The title on the live page. Without it: what the file says |
| `pace` | Milliseconds between calls and cards that have no time in the file. Without it: 2000 |
| `independentRooms` | `true`: each table goes on without waiting for the other |

The answer is a match like any other, with `recorded` true. `warnings` says which boards were left out, and why.

## Change your mind

`POST /api/matches/{id}/move` with `to` changes where a match plays that has not begun: `live` (on the live page), `parallel` (beside the
others) or `offline` (not here; it leaves the queue for good). The answer says what came of it: `{"change": "Moved"}`, `Withdrawn`,
`Unchanged` or `TooLate`.

`POST /api/matches/{id}/postpone` puts off a match that has not begun, and `?on=0` puts it back in the queue. Meanwhile it is still
`Queued`, with `postponed` true. A match that has begun answers 409.

`POST /api/matches/{id}/off-air` takes a match that is playing off the live page. It plays on beside the others, and the next match
gets the page.

## Read the result

`GET /api/matches/{id}` gives one match, `GET /api/matches?reference=...` the one with your reference, and `GET /api/matches` all,
the newest first. Once or twice a minute is enough.

| Field | What it is |
|---|---|
| `state` | `Queued`, `Running`, `Finished`, `Cancelled`, `Interrupted` or `Failed` |
| `homeImps`, `awayImps` | The result on the boards, **without** the carry-over |
| `carryHome`, `carryAway` | The carry-over, as you gave it |
| `played`, `total`, `void` | Boards with a result, boards in all, and boards without a result because a robot failed |
| `error` | What went wrong, if something did |
| `bridgerezResult` | How many times BridgeRez took what was sent, and how many times not |

A match that is `Finished` with `void` above 0 can be continued: `POST /api/matches/{id}/continue` plays those boards again. So can
one that was stopped. `POST /api/matches/{id}/cancel` stops a match, or takes it off the queue.

A round robin started in Match Control is at `GET /api/events/{id}`, with its standings and all its matches.

`GET /api/tournaments` lists the tournaments with a finished match, each with a `key`. `GET /api/tournaments/report?key=...` is a report
for every robot in it as JSON, `/api/tournaments/robot?key=...&robot=...` one robot's page, and `/api/tournaments/robots.zip?key=...` all
the pages.

The PBN file is at `GET /api/matches/{id}/files/{pbn}`, where `pbn` is the match's own field of that name.

## Be told instead of asking

ABRA can tell your site what happens. ABRA calls the site, so ABRA itself need not be on the internet. Write two lines in `.env`
and start ABRA again:

```
SITE_UPDATE_URL=https://your-site.example/abra
SITE_UPDATE_TOKEN=any long text that your site knows too
```

The address must be `https`, unless it is on your own network. ABRA sends a `POST` with `Authorization: Bearer <the token>` and one
of these two as JSON.

**A match**, for every match with a `reference`: when it is queued, starts, has played a board, pauses, stops or ends.

```
{"type": "match", "match": {
  "id": "23dfc80037f5", "reference": "cup-7", "state": "Running", "paused": false, "closed": false, "run": 1,
  "home": "BEN", "away": "Lia", "homeCard": null, "awayCard": "LIA-Sayc",
  "homeImps": 12, "awayImps": 5, "carryHome": 0, "carryAway": 0, "played": 3, "total": 16, "void": 0,
  "onLivePage": true, "error": null, "waiting": null, "voidPenaltyTeam": null,
  "startedUtc": "2026-12-16T20:00:00Z", "endedUtc": null, "pbn": null}}
```

`run` goes up by one each time a match is continued, and its new result replaces the one before. `closed` means that nobody will
continue it. `waiting` says why a match has not begun, or why it pauses. When it is `Finished`, `pbn` is the name of its file.

**The robots**, when ABRA starts and when the list changes. It is always the whole list: a robot that is not in it is gone.

```
{"type": "robots", "robots": [
  {"name": "BEN", "available": true, "systems": ["BEN-21GF", "SAYC"], "defaultSystem": "BEN-21GF", "hours": "06:30-06:00"}]}
```

Every message tells the whole state, so only the last one counts, and it does no harm to get one twice. Answer with any status from
200 to 299 when you have it. With 400, 404, 409, 410, 413 or 422 you say that you do not want it, and it is not sent again. After anything
else ABRA tries again, first after 5 seconds and later every 5 minutes, and then sends how things are by then.
