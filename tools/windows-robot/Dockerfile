# escape=`
# Your Windows robot in a Windows container, with the ABRA wrapper in front of it. README.txt tells how to use this file.
FROM mcr.microsoft.com/windows/servercore:ltsc2025

# ---- Change these three lines ------------------------------------------------------------------------------------
ENV TM_NAME="My robot"
ENV TM_SYSTEM="SAYC"
ENV TM_COMMAND="C:\robot\MyRobot.exe Autoconnect {port}"
# ------------------------------------------------------------------------------------------------------------------

COPY robot/ C:/robot/
COPY Abra.TmSeatApi.exe C:/abra/
COPY Systems/ C:/abra/Systems/
WORKDIR C:/abra
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
EXPOSE 8080
ENTRYPOINT ["C:\\abra\\Abra.TmSeatApi.exe"]
