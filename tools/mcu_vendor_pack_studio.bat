@echo off
setlocal
python "%~dp0mcu_vendor_pack_tool.py" gui %*
if errorlevel 1 pause
