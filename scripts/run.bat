@echo off
chcp 65001 >nul
rem AutoClick 플러그인을 Folderss 없이 단독 창으로 띄운다(개발용 호스트 tools\DevHost, scripts\dev-host.ps1).
rem 플러그인을 Release로 빌드해 zip을 만들고, Folderss와 같은 방식으로 불러 창으로 띄운다.
rem 사용: scripts\run.bat [-Theme Nord] [-NoBuild] [-Data 폴더]  (탐색기에서 두 번 눌러도 된다.)
rem 설정은 Folderss와 같은 %LOCALAPPDATA%\Folderss\plugin-data\zaruous.folderss-autoclick 에 남는다(Folderss에서 동시에 열지 말 것).
setlocal
set "SCRIPT=%~dp0dev-host.ps1"
where pwsh >nul 2>nul
if errorlevel 1 (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT%" %*
) else (
    pwsh -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT%" %*
)
set "CODE=%errorlevel%"
if not "%CODE%"=="0" (
    echo.
    echo run.bat: dev-host.ps1 failed, exit code %CODE%
    pause
)
exit /b %CODE%
