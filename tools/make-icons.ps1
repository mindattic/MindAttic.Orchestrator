<#
.SYNOPSIS
    Builds one icon per frontend (M.ORCH-T4651): the MindAttic Orchestrator logo with its platform's logo, or for the .NET apps a
    colored disc with a label, stamped in the lower right, so a shortcut says which app it opens. The
    same recipe as SpaceGod's tools/make-icon.ps1 for its Unreal and Unity builds.

.DESCRIPTION
    Writes assets\icons\<name>.ico (a 256 PNG frame plus 128..16 DIB frames) and assets\icons\<name>.png (the 256 master):
      wpfshell   a blue disc, "WPF"        (MindAttic.Orchestrator.WpfShell.exe)
      maui       a purple disc, "MAUI"     (MindAttic.Orchestrator.Maui.exe)
      wpf        a gray disc, "OLD"        (MindAttic.Orchestrator.Wpf.exe, the frozen WPF app)
      electron   the Electron logo         (MindAttic.Orchestrator.Electron.exe; also assets\icons\electron.icns for macOS)
      tauri      the Tauri logo            (MindAttic.Orchestrator.Tauri.exe; also copied to src-tauri\icons\icon.ico)
    The platform logos are committed in assets\platforms (electron.png from electron.exe, tauri.png from the
    tauri-apps repository; dotnet.png from dotnet.exe is kept for reference). The output is committed: run this again only when the logo or a badge changes.
#>
param([string]$Repo = (Split-Path -Parent $PSScriptRoot))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$assets = Join-Path $Repo 'assets'
$out = Join-Path $assets 'icons'
New-Item -ItemType Directory -Force $out | Out-Null

function New-Canvas([int]$s) {
    $b = New-Object Drawing.Bitmap $s, $s, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([Drawing.Color]::Transparent)
    $b; $g
}

# A 256 master: the logo on its white square (as assets\logo.ico has always looked, so it reads on a dark taskbar), and the
# platform's badge on a disc in the lower right, ringed in dark so it stands off the white. A badge is either a logo image
# (Electron, Tauri) or a colored disc with a bold label, for the .NET apps that share one platform logo: the color alone
# tells them apart at 16 px.
function New-Master($logo, $badge) {
    $S = 256
    $b, $g = New-Canvas $S
    $g.FillRectangle([Drawing.Brushes]::White, 0, 0, $S, $S)
    $g.DrawImage($logo, 0, 0, 200, 200)
    $bd = 146; $bx = $S - $bd - 7; $by = $S - $bd - 7
    $ring = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(40, 44, 52))
    $g.FillEllipse($ring, $bx - 6, $by - 6, $bd + 12, $bd + 12)
    if ($badge.Image) {
        $g.FillEllipse([Drawing.Brushes]::White, $bx, $by, $bd, $bd)
        $img = [Drawing.Bitmap]::new($badge.Image)
        $g.DrawImage($img, $bx + 10, $by + 10, $bd - 20, $bd - 20); $img.Dispose()
    } else {
        $fill = New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml($badge.Color))
        $g.FillEllipse($fill, $bx, $by, $bd, $bd)
        $path = New-Object Drawing.Drawing2D.GraphicsPath
        $path.AddString($badge.Label, (New-Object Drawing.FontFamily 'Segoe UI'), [int][Drawing.FontStyle]::Bold, 80,
            (New-Object Drawing.PointF 0, 0), [Drawing.StringFormat]::GenericTypographic)
        $bounds = $path.GetBounds()
        $scale = [Math]::Min(($bd * 0.78) / $bounds.Width, ($bd * 0.5) / $bounds.Height)
        $m = New-Object Drawing.Drawing2D.Matrix
        $m.Translate($bx + ($bd - $bounds.Width * $scale) / 2, $by + ($bd - $bounds.Height * $scale) / 2)
        $m.Scale($scale, $scale); $m.Translate(-$bounds.X, -$bounds.Y)
        $path.Transform($m)
        $g.FillPath([Drawing.Brushes]::White, $path)
    }
    $g.Dispose()
    $b
}

# An .ico: 256 as a PNG frame, the smaller sizes as 32-bit DIBs (what every icon loader reads).
function Save-Ico($master, [string]$file) {
    $sizes = 256, 128, 64, 48, 32, 24, 16
    $frames = foreach ($s in $sizes) {
        $fb, $fg = New-Canvas $s
        $fg.DrawImage($master, 0, 0, $s, $s); $fg.Dispose()
        $ms = New-Object IO.MemoryStream
        if ($s -ge 256) { $fb.Save($ms, [Drawing.Imaging.ImageFormat]::Png) }
        else {
            $bw = New-Object IO.BinaryWriter $ms
            $maskRow = [int]([Math]::Ceiling($s / 32.0) * 4)
            $bw.Write([uint32]40); $bw.Write([int32]$s); $bw.Write([int32]($s * 2)); $bw.Write([uint16]1); $bw.Write([uint16]32)
            $bw.Write([uint32]0); $bw.Write([uint32]($s * $s * 4 + $maskRow * $s)); $bw.Write([int32]0); $bw.Write([int32]0)
            $bw.Write([uint32]0); $bw.Write([uint32]0)
            $data = $fb.LockBits((New-Object Drawing.Rectangle 0, 0, $s, $s), 'ReadOnly', [Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $row = New-Object byte[] ($s * 4)
            for ($y = $s - 1; $y -ge 0; $y--) {
                [Runtime.InteropServices.Marshal]::Copy([IntPtr]($data.Scan0.ToInt64() + $y * $data.Stride), $row, 0, $row.Length)
                $bw.Write($row)
            }
            $fb.UnlockBits($data)
            $bw.Write((New-Object byte[] ($maskRow * $s)))
            $bw.Flush()
        }
        $fb.Dispose()
        , $ms.ToArray()
    }
    $fs = [IO.File]::Create($file)
    $w = New-Object IO.BinaryWriter $fs
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($k = 0; $k -lt $sizes.Count; $k++) {
        $s = $sizes[$k]; $dim = if ($s -ge 256) { 0 } else { $s }
        $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$frames[$k].Length); $w.Write([uint32]$offset)
        $offset += $frames[$k].Length
    }
    foreach ($f in $frames) { $w.Write($f) }
    $w.Flush(); $fs.Dispose()
}

# A macOS .icns (M.ORCH-T4744): PNG entries at 256 (ic08), 128 (ic07), 64 (icp6), 32 (icp5) and 16 (icp4), each a big-endian
# type and length then the PNG, after the 'icns' magic and the file's length. No 512 or 1024: the master is 256, and a larger
# entry would only be an upscale.
function Save-Icns($master, [string]$file) {
    $types = [ordered]@{ ic08 = 256; ic07 = 128; icp6 = 64; icp5 = 32; icp4 = 16 }
    $entries = foreach ($type in $types.Keys) {
        $s = $types[$type]
        $fb, $fg = New-Canvas $s
        $fg.DrawImage($master, 0, 0, $s, $s); $fg.Dispose()
        $ms = New-Object IO.MemoryStream
        $fb.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $fb.Dispose()
        , @($type, $ms.ToArray())
    }
    function Write-BigEndian([IO.BinaryWriter]$w, [uint32]$n) {
        $bytes = [BitConverter]::GetBytes($n); [Array]::Reverse($bytes); $w.Write($bytes)
    }
    $total = 8
    foreach ($e in $entries) { $total += 8 + $e[1].Length }
    $fs = [IO.File]::Create($file)
    $w = New-Object IO.BinaryWriter $fs
    $w.Write([Text.Encoding]::ASCII.GetBytes('icns')); Write-BigEndian $w $total
    foreach ($e in $entries) {
        $w.Write([Text.Encoding]::ASCII.GetBytes($e[0])); Write-BigEndian $w (8 + $e[1].Length); $w.Write($e[1])
    }
    $w.Flush(); $fs.Dispose()
}

$logo = [Drawing.Bitmap]::new((Join-Path $assets 'logo.png'))
$platforms = Join-Path $assets 'platforms'
$icons = [ordered]@{
    wpfshell = @{ Label = 'WPF'; Color = '#0078D4' }
    maui     = @{ Label = 'MAUI'; Color = '#512BD4' }
    wpf      = @{ Label = 'OLD'; Color = '#6B7280' }
    electron = @{ Image = (Join-Path $platforms 'electron.png') }
    tauri    = @{ Image = (Join-Path $platforms 'tauri.png') }
}
foreach ($name in $icons.Keys) {
    $master = New-Master $logo $icons[$name]
    $master.Save((Join-Path $out "$name.png"), [Drawing.Imaging.ImageFormat]::Png)
    Save-Ico $master (Join-Path $out "$name.ico")
    # The macOS Electron package's icon (mindattic-electron.config.js, M.ORCH-T3940).
    if ($name -eq 'electron') { Save-Icns $master (Join-Path $out "$name.icns"); "wrote assets\icons\$name.icns" }
    $master.Dispose()
    "wrote assets\icons\$name.ico"
}
Copy-Item (Join-Path $out 'tauri.ico') (Join-Path $Repo 'src\MindAttic.Orchestrator.Tauri\src-tauri\icons\icon.ico') -Force
'copied tauri.ico to src-tauri\icons\icon.ico'
