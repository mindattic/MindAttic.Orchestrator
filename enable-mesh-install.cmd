@echo off
rem Lets the other mesh machines install and update this PC (M.ORCH-T2628). The usual way in is the Allow-<node>-Now.cmd
rem that "orchestrator node invite <this PC's tailnet name>" sends here (M.ORCH-T2732). By hand:
rem   enable-mesh-install.cmd -PublicKey "ssh-ed25519 ..."     (or -FromNode <a mesh node's tailnet name>)
rem   enable-mesh-install.cmd -Disable
rem -File keeps each argument whole; the script asks for the one UAC prompt itself.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0enable-mesh-install.ps1" %*
