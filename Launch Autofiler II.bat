@echo off
setlocal
set "ROOT=%~dp0"
set "EXE=%ROOT%src\Autofiler.App\bin\Release\net8.0-windows\AutofilerII.exe"

if not exist "%EXE%" (
    echo Building Autofiler II...
    dotnet build "%ROOT%src\Autofiler.App\Autofiler.App.csproj" -c Release
    if errorlevel 1 (
        echo Build failed.
        pause
        exit /b 1
    )
)

start "" "%EXE%" %*
endlocal
