@echo off
title NyxLink In-Place Updater
echo ============================================
echo   NyxLink Windows In-Place Updater
echo ============================================
echo.
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$ErrorActionPreference = 'Stop';" ^
  "$scriptDir = '%~dp0'.TrimEnd('\');" ^
  "$targetDir = $null;" ^
  "if (Test-Path (Join-Path $scriptDir 'NyxLink-Windows.exe')) { $targetDir = $scriptDir }" ^
  "else {" ^
  "  $running = Get-Process -Name 'NyxLink-Windows' -ErrorAction SilentlyContinue | Select-Object -First 1;" ^
  "  if ($running -and $running.Path) { $targetDir = Split-Path $running.Path -Parent }" ^
  "}" ^
  "if (-not $targetDir) {" ^
  "  foreach ($base in @([Environment]::GetFolderPath('Desktop'), (Join-Path $env:USERPROFILE 'Downloads'), $env:LOCALAPPDATA)) {" ^
  "    if (Test-Path $base) {" ^
  "      $found = Get-ChildItem -Path $base -Filter 'NyxLink-Windows.exe' -Recurse -Depth 2 -ErrorAction SilentlyContinue | Select-Object -First 1;" ^
  "      if ($found) { $targetDir = $found.DirectoryName; break }" ^
  "    }" ^
  "  }" ^
  "}" ^
  "if (-not $targetDir) { $targetDir = Join-Path ([Environment]::GetFolderPath('Desktop')) 'NyxLink'; New-Item -ItemType Directory -Force -Path $targetDir | Out-Null }" ^
  "Write-Host 'Updating NyxLink in:' $targetDir;" ^
  "Get-Process -Name 'NyxLink-Windows','sunshine' -ErrorAction SilentlyContinue | Stop-Process -Force;" ^
  "Start-Sleep -Milliseconds 600;" ^
  "$zip = Join-Path $env:TEMP 'NyxLink-Windows-Latest.zip';" ^
  "$url = 'https://github.com/Demonjane-jpg/NyxLink/releases/latest/download/NyxLink-Windows.zip';" ^
  "Write-Host 'Downloading latest NyxLink release from GitHub...';" ^
  "Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing;" ^
  "Write-Host 'Extracting files in place (your pairings and settings are kept)...';" ^
  "Expand-Archive -Path $zip -DestinationPath $targetDir -Force;" ^
  "Remove-Item -LiteralPath $zip -Force -ErrorAction SilentlyContinue;" ^
  "Write-Host 'Update complete! Starting NyxLink...';" ^
  "Start-Process -FilePath (Join-Path $targetDir 'NyxLink-Windows.exe') -WorkingDirectory $targetDir;"
if %ERRORLEVEL% NEQ 0 (
  echo.
  echo Update failed. Press any key to close...
  pause >nul
)
