@echo off
:: Autorise Lanppart Vocal dans le pare-feu Windows (a lancer une fois, en administrateur).
net session >nul 2>&1
if %errorlevel% neq 0 (
  echo Relance en administrateur...
  powershell -Command "Start-Process '%~f0' -Verb RunAs"
  exit /b
)
netsh advfirewall firewall delete rule name="Lanppart Vocal" >nul 2>&1
netsh advfirewall firewall add rule name="Lanppart Vocal" dir=in action=allow program="%~dp0LanppartVocal.exe" enable=yes profile=private,domain protocol=udp
echo.
echo OK : Lanppart Vocal est autorise sur les reseaux prives.
echo Pense a mettre le reseau de la LAN en "Prive" (Parametres ^> Reseau et Internet).
pause
