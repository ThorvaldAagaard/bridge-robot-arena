# Cadabra

**Calculate, analyse, diagnose – for ABRA.** ABRA plays the match; Cadabra explains it.

*Idea by Thorvald Aagaard.*

## What it does

Cadabra reads a teams match, a PBN file with every board played at both tables, and answers with a report:

| | |
|---|---|
| **Calculate** | What was possible on each board with all four hands in view (double dummy) |
| **Analyse** | How many IMPs came from the bidding and how many from the card play; contracts, games and slams; opening leads; tricks lost as declarer and in defence |
| **Diagnose** | The most expensive decisions, card by card, and whether there were boards enough to say who is better |
| **Compare** | Whether the calls were as explained: the points and suit lengths each explanation states, against the hand that made the call |

**Calls and explanations.** Up to 2 high-card points or 1 card outside the explanation counts as near. More is far off. A call
that is far off again and again is shown as a pattern when a robot that is far off one time in twenty would do so less than one
time in a hundred. Then the explanation or the bidding is probably wrong; the report cannot say which. Total points,
alternatives ("5+ spades or 5+ hearts") and words like "typically" are not checked, so look at how many calls were.

**Artificial bids without an alert.** In the Seat API an alert means that the call is artificial. Two things tell that a bid without
one was: its own explanation ("Transfer", "Stayman", "0-1 hearts"), or the hand, when a suit the partnership has not bid before is bid
on two cards or fewer. The hand is believed only when it is so at least every second time, or too often to be chance. Completing a
transfer, and a short suit that is told about ("2+ clubs"), do not count. Doubles and redoubles are not looked at, and of the passes
only the strong one. An artificial bid that happens to be made on a long suit, with nothing said, cannot be seen.

**A whole tournament.** `POST /api/analyse-tournament` takes all the matches and answers with a report for each robot:
[Tournament.cs](Tournament.cs) describes both. A call that is off once in each match is seen here, where one match is too short.
The same hand counts once, because the matches of a round robin often have the same boards.

**A word about "cost".** With all four hands in view, the best play is often not the play a good player would find. So the
report says what a card cost, never that it was a mistake. Over many boards, the comparison between two robots is fair,
because both played the same cards.

## Use it

It is part of ABRA: the report appears on the live page and in Match Control after each match. It can also be used alone, with
a PBN file from any program that writes `[Room "Open"]` and `[Room "Closed"]`:

```
docker run -d --pull always -p 8095:8095 ghcr.io/thorvaldaagaard/cadabra:latest
curl --data-binary @match.pbn http://localhost:8095/api/analyse
```

The answer is JSON; [Report.cs](Report.cs) describes every field. It takes about a tenth of a second for each board.

## The plan

Cadabra starts here, because it and ABRA have to grow together at first. It is meant to become a project of its own.

1. **Now:** one match in, one report out.
2. **Many matches:** a robot's strengths and weaknesses across all its matches. Done for the matches of one tournament.
3. **Its own project, with ratings and perhaps a ladder.** Several arenas send their results to one place.

What that needs, so nothing built before then stands in the way:

- **Cadabra uses nothing of ABRA's but `Abra.Pbn`,** which reads and writes PBN. They talk over HTTP, so moving it means moving
  this folder, `tests/Cadabra.Tests` and one part of the Dockerfile. The image keeps its name.
- **Ratings count only matches that Cadabra has set up:** it decides who meets whom and on which boards, and an arena it knows
  plays them. Otherwise people could choose easy opponents, or send only the good results.
- **A rating belongs to a version of a robot,** not only to its name.

## Thanks

The double-dummy results come from [DDS](https://github.com/dds-bridge/dds) by Bo Haglund and Soren Hein (Apache 2.0),
with one line changed so that it also runs on a computer without a swap file.
