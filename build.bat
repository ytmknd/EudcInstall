@echo off
setlocal
rem ---------------------------------------------------------------
rem  EudcInstall のビルド
rem  必要: .NET SDK (dotnet コマンド) と .NET Framework 4.8 ターゲティングパック
rem  出力: %~dp0bin\EudcInstall.exe
rem ---------------------------------------------------------------
cd /d "%~dp0"

echo === ビルド中 ===
dotnet build "src\EudcInstall.csproj" -c Release -o "bin" --nologo
if errorlevel 1 (
    echo.
    echo ビルドに失敗しました。
    exit /b 1
)

rem 実行に不要な中間ファイルを片付ける
if exist "bin\EudcInstall.pdb" del /q "bin\EudcInstall.pdb"

echo.
echo === 完了 ===
echo   bin\EudcInstall.exe
echo.
echo 外字ファイルを bin\ に置いておくと --tte / --euf の指定を省略できます。
echo   copy "..\EUDC.TTE" "bin\"
echo   copy "..\EUDC.EUF" "bin\"
echo.
endlocal
