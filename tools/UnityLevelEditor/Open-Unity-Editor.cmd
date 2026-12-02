@echo off
setlocal
set "PROJECT=%~dp0"
if defined BMF_UNITY_EXE if exist "%BMF_UNITY_EXE%" (
    start "" "%BMF_UNITY_EXE%" -projectPath "%PROJECT%."
    exit /b 0
)
set "UNITYROOT=%ProgramFiles%\Unity\Hub\Editor"
if exist "%UNITYROOT%\6000.0.34f1\Editor\Unity.exe" (
    start "" "%UNITYROOT%\6000.0.34f1\Editor\Unity.exe" -projectPath "%PROJECT%."
    exit /b 0
)
echo Open Unity Hub, install a Unity 6 LTS editor, then use Add project and select:
echo %PROJECT%
echo After the project imports, choose BMF ^> Play Level Editor.
pause
