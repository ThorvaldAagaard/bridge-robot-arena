# escape=`
# WBridge5 in a Windows container, with the settings file that fits each opponent.
# Copy your WBridge5 folder to the folder "robot" of the download, and type there:
#     copy C:\Windows\SysWOW64\hhctrl.ocx robot
#     docker build -f robots\WBridge5\Dockerfile -t wbridge5 .
# WBridge5 needs hhctrl.ocx for its help menu, and the Windows in a container does not have it: without it, it stops at once.
# docs/Docker.md tells how to start it. Do not publish the image: WBridge5 is its author's program.
FROM mcr.microsoft.com/windows/servercore:ltsc2025
ENV TM_NAME="WBridge5"
ENV TM_SYSTEM="WBridge5-Sayc"
ENV TM_VERSION_FILE="C:\robot\Wbridge5.exe"
ENV TM_COMMAND="C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\abra\WBridge5\seat.ps1 {port} {seat} C:\robot"
COPY robot/ C:/robot/
COPY robots/WBridge5/ C:/abra/WBridge5/
COPY Abra.TmSeatApi.exe C:/abra/
COPY Systems/ C:/abra/Systems/
WORKDIR C:/abra
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
EXPOSE 8080
ENTRYPOINT ["C:\\abra\\Abra.TmSeatApi.exe"]
