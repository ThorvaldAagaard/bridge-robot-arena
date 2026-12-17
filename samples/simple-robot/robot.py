"""A minimal bridge robot that speaks the Seat Robot API. Python 3, no packages.

    python robot.py 9001 "Robot A"

It opens 1NT with 15-17 points and otherwise passes, and it always plays its lowest legal card. It is not meant
to play well: it shows the three endpoints a robot needs, and gives a new installation two teams to test with.
"""
import json
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse

SEATS, SUITS, RANKS = "NESW", "SHDC", "23456789TJQKA"
NAME = sys.argv[2] if len(sys.argv) > 2 else "Simple robot"
# What the robot is, and which convention cards it plays and knows how to read.
ABOUT = {"engine": NAME, "version": "1.0", "playsSystems": ["SAYC"], "readsSystems": ["SAYC"], "defaults": {"ourSystem": "SAYC"}}


def cards(hand):
    """'AKQ2.J54.T98.762' -> ['SA', 'SK', ...]"""
    return [suit + rank for suit, ranks in zip(SUITS, hand.split(".")) for rank in ranks]


def pairs(text):
    return [text[i:i + 2] for i in range(0, len(text), 2)]


def contract(dealer, calls):
    """The declarer and the trump suit ('N' for notrump)."""
    last = max(i for i, call in enumerate(calls) if call[0].isdigit())
    strain = calls[last][1]
    declarer = next(i for i in range(last % 2, last + 1, 2) if calls[i][0].isdigit() and calls[i][1] == strain)
    return (SEATS.index(dealer) + declarer) % 4, strain


def seat_on_play(declarer, trump, played):
    leader = (declarer + 1) % 4
    for i in range(0, len(played) - 3, 4):
        trick = played[i:i + 4]
        suit = trump if any(card[0] == trump for card in trick) else trick[0][0]
        winner = max((card for card in trick if card[0] == suit), key=lambda card: RANKS.index(card[1]))
        leader = (leader + trick.index(winner)) % 4
    return (leader + len(played) % 4) % 4


def lowest(choices):
    return min(choices, key=lambda card: (RANKS.index(card[1]), SUITS.index(card[0])))


def bid(q):
    points = sum("JQKA".find(card[1]) + 1 for card in cards(q["hand"]))
    nobody_has_bid = all(call == "--" for call in pairs(q.get("ctx", "")))
    if nobody_has_bid and 15 <= points <= 17:
        return {"bid": "1N", "explanation": "15-17 HCP, any shape"}
    return {"bid": "--", "explanation": ""}


def play(q):
    played = pairs(q.get("played", ""))
    if len(played) == 52 or not q.get("dummy"):
        return {"boardOver": True}
    declarer, trump = contract(q["dealer"], pairs(q["ctx"]))
    from_dummy = seat_on_play(declarer, trump, played) == (declarer + 2) % 4
    held = [card for card in cards(q["dummy"] if from_dummy else q["hand"]) if card not in played]
    led = played[len(played) // 4 * 4][0] if len(played) % 4 else None
    return {"card": lowest([card for card in held if card[0] == led] or held)}


class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        url = urlparse(self.path)
        q = {key: values[0] for key, values in parse_qs(url.query, keep_blank_values=True).items()}
        routes = {"/": lambda: ABOUT, "/bid": lambda: bid(q),
                  "/lead": lambda: {"card": lowest(cards(q["hand"]))}, "/play": lambda: play(q)}
        try:
            status, answer = (200, routes[url.path]()) if url.path in routes else (404, {"error": "not found"})
        except (KeyError, ValueError, IndexError) as e:
            status, answer = 400, {"error": f"{type(e).__name__}: {e}"}
        body = json.dumps(answer).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args):
        pass


if __name__ == "__main__":
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 9001
    print(f"{NAME} answers on http://127.0.0.1:{port}", flush=True)
    ThreadingHTTPServer(("", port), Handler).serve_forever()
