# The Seat Robot API

This is how a bridge robot takes a seat in ABRA. Your robot is a small web server. ABRA asks it *what do you bid?*,
*what do you lead?* and *what do you play?*, and your robot answers.

- It works from any programming language, on any operating system, on your own computer or elsewhere.
- **Every request carries the whole position.** Your robot does not have to remember anything between requests.
- Only the first part of this page is required. Everything after [Optional parts](#optional-parts) you can add later, or
  never.

A complete robot in about 100 lines: [samples/simple-robot/robot.py](../samples/simple-robot/robot.py). To see whether yours
is ready, open **Robots** in Match Control, write its address, and press **Ask the robot**.

## What you must answer

All requests are `GET`, and all answers are JSON.

| Request | When | Your answer |
|---|---|---|
| `GET /` | Before a match, to see that you are there | Anything with status 200 |
| `GET /bid` | It is your turn to call | `{"bid": "1S"}` |
| `GET /lead` | You have the opening lead | `{"card": "HK"}` |
| `GET /play` | You must play a card, from card 2 of the first trick | `{"card": "H7"}` |
| `GET /play` with all 52 cards | The board is over | Anything with status 200 |

### The parameters

| Parameter | On | Meaning |
|---|---|---|
| `seat` | all | Who must decide: `N`, `E`, `S` or `W` |
| `hand` | all | That seat's **original 13 cards**, also in the middle of the play |
| `dealer` | all | `N`, `E`, `S` or `W` |
| `vul` | all | `None`, `NS`, `EW` or `All` |
| `ctx` | all | The auction so far; empty when nobody has called |
| `dummy` | `/play` | Dummy's original 13 cards |
| `played` | `/play` | Every card played so far, in the order played |
| `matchtype` | all | `IMP` (also when it is missing) or `MP` |
| `board` | all | The board number, for your logs |

**Ignore a parameter you do not know.** Do not answer `400` because of it: ABRA also sends the [optional parts](#optional-parts),
such as `meanings` and the time, and more may come.

### How things are written

**A hand** is spades, hearts, diamonds and clubs, separated by dots, with `T` for the ten: `AKQ2.J54.T98.762`. A void is
nothing between the dots: `AKQJT98765432...`.

**The auction** (`ctx`) is two characters for each call, without spaces, starting with the dealer:

| Call | Written |
|---|---|
| A bid | `1C` `1D` `1H` `1S` `1N` to `7N` |
| Pass | `--` |
| Double | `Db` |
| Redouble | `Rd` |

So `1S--2H--` is 1♠, pass, 2♥, pass. In your answer, `Pass`, `P`, `X`, `XX` and `1NT` are understood too.

**A card** is the suit and then the rank: `SA`, `HK`, `DT`, `C2`. `played` is the cards after each other: `HKH2H3HA`.

### Playing dummy's cards

When a card is due from dummy, **declarer** is asked. `seat` and `hand` are declarer's, and `dummy` is dummy's cards. Work out
from `played` whose turn it is: if it is dummy's, answer with a card from dummy.

### An example

Board 7, North deals, North/South are vulnerable. North opens 1♠, South raises to 2♠, North bids 4♠.

```
GET /bid?seat=N&dealer=N&vul=NS&matchtype=IMP&board=7&ctx=&hand=AKQ82.AJ4.KT9.76
 -> {"bid": "1S", "explanation": "12-21 HCP, 5+ spades"}

GET /bid?seat=S&dealer=N&vul=NS&matchtype=IMP&board=7&ctx=1S--&hand=T73.762.A54.Q985
 -> {"bid": "2S", "explanation": "6-9 HCP, 3+ spades"}

GET /lead?seat=E&dealer=N&vul=NS&matchtype=IMP&board=7&ctx=1S--2S--4S------&hand=J9.KQ98.876.J432
 -> {"card": "HK"}

Dummy's card, asked of declarer, North:
GET /play?seat=N&dealer=N&vul=NS&matchtype=IMP&board=7&ctx=1S--2S--4S------
         &hand=AKQ82.AJ4.KT9.76&dummy=T73.762.A54.Q985&played=HK
 -> {"card": "H2"}

West:
GET /play?seat=W&dealer=N&vul=NS&matchtype=IMP&board=7&ctx=1S--2S--4S------
         &hand=654.T53.QJ32.AKT&dummy=T73.762.A54.Q985&played=HKH2
 -> {"card": "H3"}

North again, this time from the own hand, because three cards are on the table:
GET /play?seat=N&dealer=N&vul=NS&matchtype=IMP&board=7&ctx=1S--2S--4S------
         &hand=AKQ82.AJ4.KT9.76&dummy=T73.762.A54.Q985&played=HKH2H3
 -> {"card": "HA"}
```

## The rules

**Answer from the request alone.** One server may be asked for all four seats, for both tables, and for the same position
twice. Never let what one seat knows reach another: that is cheating, and it makes your results worthless.

**One table against a field.** A robot may also play alone: in South, with another robot as its partner and as both opponents,
on the boards of a field file, and scored against the field's results. It is asked the same requests as in a match, for South
only. All four seats play the partner robot's card, and your robot is told that its own side plays that card.

**ABRA checks every answer.** An illegal call, a card the seat does not hold, and a revoke are refused, and the board stops.

**Say so when something is wrong.** Answer with an error status and tell what it is: `{"error": "hand is missing"}`. Never make
up a call or a card instead, because nobody can see that it happened.

**Time.** A request may take up to 5 minutes. If you are busy, answer `503`, or `429` with `Retry-After`; ABRA waits and asks
again for up to 5 minutes.

**On the internet,** use `https`. Plain `http` is accepted only on your own computer and your local network. If others must not
use your robot, require a token: ABRA sends it on `/bid`, `/lead` and `/play` as `Authorization: Bearer <token>`. Answer `401`
when it is missing or wrong.

## Optional parts

### Explain your calls

Please do; it makes matches far better to watch, and your opponents play against a robot that explains itself.

```
{"bid": "2D", "alert": true, "explanation": "Transfer: 5+ hearts"}
```

Explain every call that says something, not only the artificial ones. `alert` means that the call is artificial.

The text is free. If you have no style of your own, write the points first and then the suits: `"15-17 HCP, 2-5 hearts, 2-5 spades"`.
Programs can read that too, and [Cadabra](../src/Cadabra/README.md) compares it with the hand after the match.

- Write `HCP` for high-card points and `total points` when you count distribution as well. `points` alone can mean either.
- `5+ spades` is five or more, `4-5 hearts` is four or five, and `up to 3 clubs` is at most three.
- When there is nothing to tell, leave the explanation out. A `?` tells your opponents nothing.

### Hear what the opponents' calls mean

`meanings` is a JSON list with one text for each call in `ctx`: `["12-21 HCP, 5+ spades","","6-9 HCP, 3+ spades"]`.

- You are told about your **opponents'** calls. Your own and your partner's are empty, as at a real table, unless the request
  says `partnerMeanings=true`.
- A text that starts with `*` was alerted: `"* Transfer: 5+ hearts"`.
- The parameter is missing when there is nothing to tell.

### Say who you are

`GET /` may tell more about your robot. Everything is optional, and you can leave out what does not apply.

```
{
  "engine": "MyRobot", "version": "2.4.1",
  "playsSystems": ["SAYC", "21GF"],
  "readsSystems": ["SAYC", "21GF", "ACOL", "WBridge5-Sayc"],
  "cardings": ["STANDARD", "UDCA"],
  "defaults": {"ourSystem": "SAYC", "ourCarding": "STANDARD"},
  "players": true, "match": true, "manualAlerts": false, "dummyProgress": false
}
```

| Field | What it does |
|---|---|
| `engine`, `version`, `build` | Shown on the pages and written in the match file. Change `version` when your robot changes |
| `default_model` | Used for a missing `engine` or `version` |
| `playsSystems` | The systems you can play. Whoever starts a match can choose one |
| `readsSystems` | The opponents' systems you know. You are told their system only if it is listed here |
| `cardings` | The leads and signals you know by name |
| `nearest` | For a system of your own, the systems most like it, best first: `{"MyRobot-21GF": ["GIB-BBO", "21GF"]}`. An opponent that does not know your system is told the first one it knows. Without it, the organiser must choose |
| `defaults` | What you play when nobody chooses |
| `players` | `true`: you want to know who sits where |
| `match` | `true`: you want to be told when a match starts and ends |
| `manualAlerts` | `true`: your robot stops for a person when it hears an alert, so `meanings` comes without the `*` |
| `dummyProgress` | `true`: you want each card also while you are dummy |

The general names are `21GF`, `SAYC`, `ACOL`, `SEF`, `PRECISION` and `POLISH` for systems, and `STANDARD` and `UDCA` for carding.
If your system is something else, give it a name of its own, for example `MyRobot-21GF`.

### Be told the systems

If you list names on `GET /`, each request may carry `ourSystem`, `theirSystem`, `ourCarding` and `theirCarding`. "Our" is
always the side that is asked. You are only sent names you have listed. Answer `400` to a name you do not know; do not guess.

**A system chosen for a match is the one you play.** Your own default counts only when nobody chose. `ourCarding` then names
the carding of your default system, if you list it under `cardings`.

### Choose your own system against each opponent

Before a match, ABRA asks `GET /?eventType=match&event=...&partner=...&opponents=...`. Your answer is the same as for `GET /`,
and may also say what you prefer against them:

```
"preferred": {"ourSystem": "21GF", "theirSystem": "WBridge5-Sayc"}
```

`ourSystem` and `ourCarding` are used when nobody chose a system for you, and the opponents know it. `theirSystem` and
`theirCarding` are always used.

### Know who sits where

With `"players": true`, requests also carry `north`, `east`, `south`, `west`, `event` and `room` (`Open` or `Closed`).

### Know the time

| Parameter, in milliseconds | Meaning |
|---|---|
| `boardTimeLimitMs`, `boardTimeUsedMs` | Your side's time for this board, and how much is used |
| `sessionTimeLimitMs`, `sessionTimeUsedMs` | The same for the whole match |
| `sessionBoardsLeft` | Boards left, this one included |

You and your partner share the time. It is for information: ABRA records it and shows it, but does not stop a slow robot.

### Prepare for a match

With `"match": true`, ABRA asks `GET /?match=start&matchId=...&team=...&opponents=...&boards=...` before the first board. Load
what you need, and answer `200` when you are ready. Any other status means that you cannot play, and the match is not started.

`GET /?match=end&matchId=...&team=...` comes when it is over. Do not count on it: a match that is interrupted may never send it.

### Follow the play as dummy

With `"dummyProgress": true`, you are also sent a `/play` in dummy's seat after each card. There is nothing to choose; answer
anything with status 200. It is meant for robots that keep a game going and must see every card.

## If your robot keeps a game going

Some robots cannot start in the middle of a board. Then, for each request, start a new game, replay the auction and the cards
from `ctx` and `played`, and ask your robot. Keeping the game ready for the next request is fine, as long as you start over
when a request does not fit it.

A Windows robot that uses the Table Manager protocol needs none of this: start it with the wrapper described in the
[README](../README.md#3-you-have-a-windows-robot).

## Your robot and other arenas

This is the same API that Brill's daily events use. They have a few more requirements, described on
[their own page](https://brillchallenge.snippen.dk/seat-api.html).
