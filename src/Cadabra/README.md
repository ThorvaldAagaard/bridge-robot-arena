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
2. **Many matches:** a robot's strengths and weaknesses across all its matches.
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
