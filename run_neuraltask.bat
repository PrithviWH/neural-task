@echo off
setlocal
set "APP_DIR=%~dp0src\NeuralTask.App\bin\Debug\net8.0-windows"
if not exist "%APP_DIR%\NeuralTask.App.exe" (
    echo NeuralTask.App.exe not found in bin\Debug. Building solution...
    dotnet build "%~dp0NeuralTask.sln" -c Debug
)
cd /d "%APP_DIR%"
start "" "%APP_DIR%\NeuralTask.App.exe"
