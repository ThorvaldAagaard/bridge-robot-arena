# How to make a Docker image of a robot

A robot in a Docker container starts with the computer, needs no open window, and cannot touch the rest of the computer.

| Your robot | Read |
|---|---|
| BEN | Nothing to make. [Start it](Robots.md#ben) |
| Brill, Pidgin, RoboBridge and some others | Nothing to make, but [ask for the image](Robots.md#robots-in-docker-that-you-must-ask-for) |
| A Windows program, such as WBridge5 | [A Windows robot](#a-windows-robot) |
| You have written it yourself | [A robot you have written](#a-robot-you-have-written) |

**Do not publish an image with somebody else's robot in it unless its author allows it.** Keep it on your own computer.

## A Windows robot

### What you need

- **Windows 11 Pro**, or Windows Server 2025. Windows Home cannot do it.
- [Docker Desktop](https://docs.docker.com/get-docker/). Right-click its icon beside the clock and choose **Switch to Windows containers**.
  (On Windows Server, install Docker Engine instead.)
- The robot, already [installed and tried directly on Windows](Robots.md). See that it plays a whole match there first.

Docker Desktop runs either Linux or Windows containers. If ABRA runs in Docker on the same computer, it stops when you switch. Then put the
robot on another computer, or start the robot directly on Windows.

### WBridge5, step by step

1. Download [abra-windows-robot.zip](https://github.com/ThorvaldAagaard/bridge-robot-arena/releases/latest/download/abra-windows-robot.zip) and
   unpack it, for example to `C:\abra-windows-robot`.
2. Copy everything in your WBridge5 folder to the folder `robot` in it, so that there is a `robot\Wbridge5.exe`.
3. Open PowerShell in `C:\abra-windows-robot`. Copy a file that WBridge5 needs and the Windows in a container lacks:

   ```
   copy C:\Windows\SysWOW64\hhctrl.ocx robot
   ```
4. Make the image. The first time, Docker downloads several gigabytes.

   ```
   docker build -f robots\WBridge5\Dockerfile -t wbridge5 .
   ```
5. Start two containers, one for each room:

   ```
   docker run -d --restart unless-stopped --name wbridge5-open   -p 9101:8080 wbridge5
   docker run -d --restart unless-stopped --name wbridge5-closed -p 9102:8080 wbridge5
   ```
6. Open `http://localhost:9101` in a browser. You should see a line that begins with `{"name":"WBridge5"`.
7. In ABRA, open **Robots**, write `http://localhost:9101`, and press **Ask the robot**. If ABRA runs on another computer, write this
   computer's name instead of `localhost`.

### Another Windows robot

The steps are the same, but with the general recipe:

1. Copy the robot's whole folder to the folder `robot`.
2. Open `Dockerfile` in Notepad, and change the three lines at the top. In the container, the robot is in `C:\robot`:

   ```
   ENV TM_NAME="My robot"
   ENV TM_SYSTEM="SAYC"
   ENV TM_COMMAND="C:\robot\MyRobot.exe Autoconnect {port}"
   ```

   Instead of `{port}`, ABRA's helper writes the port number. `{seat}` becomes North, East, South or West, and `{seatindex}` 0 to 3.
3. Make the image with `docker build -t my-robot .`, and go on from step 5 above with `my-robot` instead of `wbridge5`.

Only WBridge5 has been tried with the recipes here. Others may need more files from Windows. BBA, for example, needs the Visual Basic 6
runtime.

We know this much about the programs with a window. They have played in containers, but not yet with the recipes here:

- **Shark Bridge, Q-Plus and Micro Bridge:** set `ABRA_HIDDEN_WINDOWS` to `1` in the container. Then ABRA's scripts find the windows, although they
  are never shown.
- Shark Bridge and Q-Plus need `gdiplus.dll` from `C:\Windows\SysWOW64`, and Q-Plus also `tapi32.dll`. Shark Bridge needs the ordinary Windows
  fonts too.
- **Q-Plus** is activated for one computer, so it must be activated again in its container.
- **Ray's Bridge Game** does not run in a Windows container, but in a Linux one with a virtual screen (`xvfb`).

### If it does not work

`docker logs wbridge5-open` shows what the helper saw.

| What you see | What to do |
|---|---|
| The robot stops at once with code -1073741515 | It lacks a Windows file. Find it in `C:\Windows\SysWOW64`, copy it to `robot`, and make the image again |
| Nothing happens, and then a timeout | The robot waits for a click or shows a message. A container has no screen, so nobody can answer it |
| "The container operating system does not match the host" | Your Windows is older than the image. Add `--isolation hyperv` to both `docker run` lines |
| "no matching manifest", when you make the image | Docker runs Linux containers. Switch to Windows containers |

### A new version of the robot

Copy the new files to `robot`, make the image again, remove the two old containers with `docker rm -f wbridge5-open wbridge5-closed`, and
start two new ones.

## A robot you have written

The robot must answer the [Seat Robot API](SeatRobotApi.md). This is the recipe for the [sample robot](../samples/simple-robot/robot.py),
which is in Python. Save it as `Dockerfile` beside `robot.py`:

```
FROM python:3.13-alpine
COPY robot.py /robot.py
USER nobody
ENTRYPOINT ["python", "-B", "/robot.py", "9001"]
```

Make the image and start it. This needs Linux containers, which is what Docker normally runs:

```
docker build -t my-robot .
docker run -d --restart unless-stopped --name my-robot -p 9101:9001 my-robot
```

The address in ABRA is then `http://localhost:9101`.

- **Listen on all addresses** (`0.0.0.0`), not only on `localhost`, or nobody can reach it from outside the container.
- **Set a limit** on memory and processors, so that the robot cannot take the whole computer: `--memory 4g --cpus 4`.
- **Give it a version** in its answer to `GET /`, and change it with every new image. Then each match shows which one played.

It is your own robot, so you may publish the image. Then others can play it with one command.
