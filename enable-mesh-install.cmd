@echo off
rem Lets the other mesh machines install and update this PC (M.ORCH-T2628): one UAC prompt, then everything else is done
rem from any mesh node with "orchestrator node install <this PC's tailnet name>". Usage:
rem   enable-mesh-install.cmd -FromNode <a mesh node's tailnet name>     (or -PublicKey "ssh-ed25519 ...")
rem   enable-mesh-install.cmd -Disable
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "& { Start-Process powershell.exe -Verb RunAs -ArgumentList ('-NoProfile -NoExit -ExecutionPolicy Bypass -File \"%~dp0enable-mesh-install.ps1\" ' + ($args -join ' ')) }" %*
