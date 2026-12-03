@echo off
rem One-click setup of this computer as a MindAttic Orchestrator mesh node (M.ORCH-T2559). Safe to run again.
powershell.exe -NoProfile -NoExit -ExecutionPolicy Bypass -File "%~dp0setup-node.ps1" %*
