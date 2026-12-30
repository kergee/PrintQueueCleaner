@echo off
setlocal
rem Run from obj so that no intermediate files land in the release folder.
call "%~1" -no_logo -arch=x64 -host_arch=x64 || exit /b 1
rc.exe /nologo /i . /fo Launcher.res ..\Launcher.rc || exit /b 1
cl.exe /nologo /MT /O1 /EHsc /utf-8 /W3 /WX /guard:cf /I"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319" ^
    ..\Launcher.cpp ..\Framework.cpp Launcher.res /Fe:PrintQueueCleaner.exe ^
    /link /subsystem:windows /manifest:embed /guard:cf advapi32.lib user32.lib shell32.lib comctl32.lib ole32.lib oleaut32.lib mscoree.lib
if errorlevel 1 exit /b 1
if /i not "%~2"=="True" exit /b 0
cl.exe /nologo /MT /O1 /EHsc /utf-8 /W3 /WX /guard:cf ..\LauncherChecks.cpp Launcher.obj /Fe:LauncherChecks.exe ^
    /link /subsystem:console /manifest:embed /guard:cf advapi32.lib user32.lib shell32.lib comctl32.lib ole32.lib
exit /b %errorlevel%
