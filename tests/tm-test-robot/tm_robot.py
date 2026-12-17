"""A Table Manager robot for testing Abra.TmSeatApi without a real one. It plays as samples/simple-robot does.

    TM_COMMAND: python tests/tm-test-robot/tm_robot.py {port} {seatindex}
"""
import os
import re
import socket
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "samples", "simple-robot"))
import robot  # noqa: E402

NAMES = ["North", "East", "South", "West"]
port, me = int(sys.argv[1]), int(sys.argv[2])
table = socket.create_connection(("127.0.0.1", port)).makefile("rw", encoding="latin-1", newline="\r\n")


def say(text):
    table.write(text + "\n")
    table.flush()


def hear():
    line = table.readline()
    if not line or line.startswith("End of session"):
        sys.exit(0)
    return line.strip()


def ready(what):
    say(f"{NAMES[me]} ready for {what}")
    return hear()


def hand_of(line):
    """"North's cards : S A K 2. H -. D 3. C 4." -> "AK2..3.4" """
    return ".".join("".join(suit.split()[1:]).replace("-", "") for suit in line.split(":")[1].strip().rstrip(".").split("."))


def auction(dealer, hand):
    calls = []
    while len(calls) < 4 or calls[-3:] != ["--"] * 3:
        seat = (dealer + len(calls)) % 4
        if seat == me:
            call = robot.bid({"hand": hand, "ctx": "".join(calls)})["bid"]
            say(f"{NAMES[me]} passes" if call == "--" else f"{NAMES[me]} bids {call[0]}NT")
        else:
            line = ready(f"{NAMES[seat]}'s bid")
            bid = re.search(r" bids (\d)(NT|[SHDC])", line)
            call = bid[1] + bid[2][0] if bid else {"passes": "--", "doubles": "Db"}.get(line.split()[1], "Rd")
        calls.append(call)
    return calls


def play(dealer, calls, hand):
    declarer, trump = robot.contract(robot.SEATS[dealer], calls)
    dummy, dummy_hand, played = (declarer + 2) % 4, None, []
    while len(played) < 52:
        if len(played) == 1 and me != dummy:
            dummy_hand = hand_of(ready("dummy"))
        seat = robot.seat_on_play(declarer, trump, played)
        if me == (declarer if seat == dummy else seat):
            if len(played) % 4 == 0:
                hear()  # "North to lead"
            card = robot.lowest(robot.cards(hand)) if not played else robot.play(
                {"played": "".join(played), "hand": hand, "dummy": dummy_hand, "dealer": robot.SEATS[dealer], "ctx": "".join(calls)})["card"]
            say(f"{NAMES[seat]} plays {card[1]}{card[0]}")
        else:
            wire = ready(f"{NAMES[seat]}'s card to trick {len(played) // 4 + 1}").split(" plays ")[1]
            card = wire[1] + wire[0]
        played.append(card)


say(f'Connecting "Test robot" as {NAMES[me].upper()} using protocol version 18')
hear()
ready("teams")
say(f"{NAMES[me]} ready to start")
while True:
    while hear() != "Start of board":  # the thinking times of the board before come first
        pass
    board = ready("deal")
    dealer = next(i for i, name in enumerate(NAMES) if f"Dealer {name}" in board)
    hand = hand_of(ready("cards"))
    calls = auction(dealer, hand)
    if any(call != "--" for call in calls):
        play(dealer, calls, hand)
