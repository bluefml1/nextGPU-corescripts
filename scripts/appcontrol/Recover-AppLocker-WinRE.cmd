@echo off
:: Run from Windows RE Command Prompt if AppLocker blocked cmd/powershell/regedit on the main OS.
:: Usage: identify Windows drive (dir C:\Windows, dir D:\Windows), then:
::   Recover-AppLocker-WinRE.cmd C
set "SYS=%~1"
if "%SYS%"=="" set "SYS=C"
set "SOFT=%SYS%:\Windows\System32\Config\SOFTWARE"
set "SYSTEM=%SYS%:\Windows\System32\Config\SYSTEM"
if not exist "%SOFT%" (
  echo Missing %SOFT% — pass the correct drive letter, e.g. Recover-AppLocker-WinRE.cmd D
  exit /b 1
)
echo Loading SOFTWARE from %SOFT%...
reg load HKLM\OFFSOFT "%SOFT%"
reg delete HKLM\OFFSOFT\Policies\Microsoft\Windows\SrpV2 /f
reg unload HKLM\OFFSOFT
echo Loading SYSTEM from %SYSTEM%...
reg load HKLM\OFFSYS "%SYSTEM%"
reg add "HKLM\OFFSYS\ControlSet001\Services\AppIDSvc" /v Start /t REG_DWORD /d 4 /f
reg add "HKLM\OFFSYS\ControlSet002\Services\AppIDSvc" /v Start /t REG_DWORD /d 4 /f 2>nul
reg unload HKLM\OFFSYS
echo Done. exit WinRE and Continue to Windows. Re-enable AppIDSvc later after Clear-NextGpuAppControl.ps1.
exit /b 0
