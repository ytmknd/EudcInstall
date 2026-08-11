@echo off
rem 外字をこの PC の全ユーザー（新規ユーザーを含む）にインストールします。
rem 実行すると UAC の確認ダイアログが表示されます。
cd /d "%~dp0"
bin\EudcInstall.exe install --pause