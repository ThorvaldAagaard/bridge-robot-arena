# From Table Manager to ABRA

For you who run robot matches with a Table Manager today, such as TMJob or Bridge Moniteur, with or without a launcher that starts the
robots. This page shows how to play the same match in ABRA, and what is different.

## What is different

With a Table Manager, the robots come to the table: each robot is started four times and connects to a port, once for each seat. In ABRA
it is the other way round: each robot is started once and has an address, and ABRA asks it.

| | With a Table Manager | With ABRA |
|---|---|---|
| Start a robot | Four programs, each with its own seat, host and port | One command, once. The helper starts the four programs for you |
| Choose the seats | You fill them in, and must not mix them up | You don't. ABRA seats both teams, and they change sides between the rooms |
| Boards | You load a file | Dealt by ABRA, from a seed if you like, or from your own PBN file |
| The next match | Restart the robots, set it up again | Choose two robots, or let ABRA play them all against each other |
| A robot on the internet | Needs a program in between | Write its address |
| Watch | On the computer that runs it | In the browser, from anywhere you allow |
| Result | The Table Manager's log and score | IMPs, scoresheet, PBN file and an analysis |

## Your first match

As an example: WBridge5 against BBA, both on your Windows computer.

1. **Install ABRA** as described in the [README](../README.md#install-with-docker). It needs Docker, which can be on the same computer.
2. **Close the Table Manager and the launcher.** ABRA does not use them.
3. **Download [abra-windows-robot.zip](https://github.com/ThorvaldAagaard/bridge-robot-arena/releases/latest/download/abra-windows-robot.zip)**,
   unpack it, and open PowerShell in that folder.
4. **Start the two robots**, each in its own PowerShell window. Use the folders where you already have them:

   ```
   powershell -ExecutionPolicy Bypass -File robots\WBridge5\start.ps1 -Folder "C:\WBridge5"
   powershell -ExecutionPolicy Bypass -File robots\BBA\start.ps1 -Folder "C:\BBA" -Port 9111
   ```

   Each window shows the robot's address. Keep both open.
5. **Add them to ABRA.** Open http://localhost:8097, choose **Robots**, write the first address and press **Ask the robot**, then
   **Add to the list**. Do the same with the other. You only do this once for each robot. If a robot shows two addresses, write
   the Open room's first. The page has a field for the other one.
6. **Play.** On the first page, choose the two robots and the number of boards, and press **Add match to queue**.
7. **Watch** at http://localhost:8099.

## Where is the setting I used?

| In the Table Manager or the launcher | In ABRA |
|---|---|
| Host, port 2000 and port 2001 | Not needed |
| Team 1 and Team 2 | **Home** and **Away**. Home sits North-South in the Open room and East-West in the Closed room |
| The robot's command and arguments | The robot's own script. See [the robots](Robots.md) |
| The system a robot plays | **Home plays** and **Away plays**, if the robot has more than one. Otherwise you choose it when you start the robot |
| The file with the boards | **From a PBN file** |
| Time limit | **Thinking time a board** |
| One room after the other, or both at the same time | **Both rooms at once** |
| Stop in the middle and go on later | **Pause** and **Resume** |
| A match between every pair | The tab **Round robin** |

## Your robots

| Robot | What to do |
|---|---|
| BBA, WBridge5, GIB, Shark Bridge, Q-Plus, Micro Bridge, Ray's Bridge Game | Each has a command of its own: [the robots](Robots.md) |
| Another program that can join a Table Manager from a command | Use `start-tm-robot.ps1` with the command you use today. Write `{port}` for the port and `{seat}` for the seat: [another robot](Robots.md#another-robot) |
| A robot with a web address, or in Docker | Write the address in ABRA |
| Jack, Blue Chip Bridge, Bridge Captain | [Not supported at the moment](Robots.md#not-supported-at-the-moment) |
| A robot that is part of the launcher itself, such as Brill | The launcher's own copy cannot play in ABRA. You need the robot's [Docker image](Robots.md#robots-in-docker-that-you-must-ask-for) |

## When you still need a Table Manager

- **Somebody else runs the match with one.** ABRA cannot sit down at another person's Table Manager.
- **A person plays at the table.** ABRA is for robots only.
