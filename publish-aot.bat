@echo off
chcp 65001 >nul
setlocal
pushd "%~dp0"
dotnet publish Yuc.csproj --configuration Release --runtime win-x64 -o publish
if errorlevel 1 (
  echo AOT publish failed.
  popd
  exit /b 1
)
del /q "publish\*.pdb" 2>nul
echo AOT publish completed: %~dp0publish
popd
