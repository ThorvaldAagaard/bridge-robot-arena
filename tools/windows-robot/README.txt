ABRA - Aagaard's Bridge Robot Arena
A Windows robot that uses the Table Manager protocol

This folder holds a wrapper, Abra.TmSeatApi.exe. It starts your robot and answers ABRA for it. You can use it in two ways.


BBA, WBridge5, GIB, Shark Bridge, Q-Plus, Micro Bridge and Ray's Bridge Game have a command of their own, in the folder "robots".
Where to get each robot, how to install it and what to type is on
https://github.com/ThorvaldAagaard/bridge-robot-arena/blob/main/docs/Robots.md


A. DIRECTLY ON WINDOWS  (the easy way)

Open PowerShell in this folder and type, on one line, with your robot's name, system and program:

  powershell -ExecutionPolicy Bypass -File start-tm-robot.ps1 -Name "My robot" -System SAYC
      -Command "C:\MyRobot\MyRobot.exe Autoconnect {port}"

Then write the address it shows on the page "Robots" in ABRA. Keep the window open while the robot plays.

In the command, {port} is where the port number goes. {seat} becomes North, East, South or West, and {seatindex} 0 to 3.
Look in your robot's own instructions for how it connects to a Table Manager.


B. IN A WINDOWS CONTAINER  (the robot starts with the computer and is kept apart from it)

With more help: https://github.com/ThorvaldAagaard/bridge-robot-arena/blob/main/docs/Docker.md

You need Docker with Windows containers: Docker Desktop on Windows 11 Pro ("Switch to Windows containers" in its menu), or
Docker on Windows Server 2025.

1. Copy your robot's whole folder into the folder named "robot" here.
2. Open the file named "Dockerfile" in Notepad and change the three lines at the top. Inside the container your robot is in
   C:\robot.
3. Build the image, and start one container for each room:

     docker build -t my-robot .
     docker run -d --restart unless-stopped --name my-robot-open   -p 9101:8080 my-robot
     docker run -d --restart unless-stopped --name my-robot-closed -p 9102:8080 my-robot

4. Write http://localhost:9101 on the page "Robots" in ABRA. It fills in the address for the second room.

Good to know:
- A container has no screen. A robot that waits for a click, or shows a message box, stops there. Try it directly on Windows
  first, and see that it plays a whole match by itself.
- If the robot does not start, it may miss a Windows file that the small Windows in the container does not have. "docker logs
  my-robot-open" shows what the wrapper saw. Copy the missing file into the "robot" folder.
- On a Windows that is older than the image, add --isolation hyperv to both "docker run" lines.
- Do not publish an image with a robot in it unless the robot's author allows it.
