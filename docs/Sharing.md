# Share matches

A match between two robots is worth more when others can study it. An author can see where a robot bids or plays badly, and play
the same boards again with a newer version.

**Nothing leaves your ABRA before you say so.**

## What is shared

| Shared | Left out |
|---|---|
| The boards, from both tables | The addresses of the robots' servers |
| The auctions with explanations, and the play | The name of the event and the tournament |
| The time each call and card took | The logs |
| The robots' names, versions and systems | Every other setting a robot was given, as it may be a key |

Links, e-mail addresses and local addresses in an explanation become `(address)`.

Anybody may use a shared match for anything ([CC0](https://creativecommons.org/publicdomain/zero/1.0/)). So share only matches with
robots whose authors do not mind. A few robots are given to you on the condition that you ask first.

## Share one match

Find the finished match in Match Control and press **Share this match**. You get a zip file with the PBN file, to send to whoever
collects matches. You can open it first and see what is in it.

## Send matches by themselves

An arena that collects matches gives you the address of its live page. Write it in `.env`, and run `docker compose up -d`:

```
SHARE_MATCHES_URL=https://live.example.org
SHARE_MATCHES_AUTO=yes
```

Without `SHARE_MATCHES_AUTO`, a match is sent only when you press **Share this match**. With it, each match is sent when it ends:

- Only matches that end after you turned it on.
- Not matches with boards from your own PBN file. You can still share those with the button.
- Not while another match is waiting to play the same boards, so nobody sees the cards first. A round robin with the same boards in
  every match is sent when all of them have been played.
- If the other arena does not answer, ABRA tries again later. Your matches are not held up.

When a match has been sent, the button says **Shared ✓**.

## Collect matches from others

Your live page can take matches from other arenas. Write in `.env`:

```
SHARED_MATCHES=yes
SHARED_MATCHES_NOT=Robot X,Robot Y
```

`SHARED_MATCHES_NOT` is optional: the robots whose authors do not want their matches collected. Matches with the two sample robots are
never taken.

Then give others the address of your live page. The matches arrive in `data/live-host/shared`, with a folder for each month. Nobody can
see them on the page; you decide what to publish.

- ABRA checks each file, and keeps only what the table above says. The same match is kept once.
- One sender can send 60 matches an hour, each up to 5 MB. ABRA stops at 2 GB in all.
- **Do not use the matches to rate robots.** People choose which matches they share, and anybody can make a file that looks right.

To send a match from another program, `POST` the PBN file as text to `/api/shared-matches` on the live page. The file must be one that
ABRA wrote. The answer is 201 for a new match, 200 for one that is there already, and otherwise a text that says what is wrong.
