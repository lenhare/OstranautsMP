param(
    [string]$GameDir = $env:OSTRANAUTS_DIR,
    [string]$Version = "0.5.6"
)

$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($GameDir)) {
    $GameDir = "D:\SteamLibrary\steamapps\common\Ostranauts"
}

$repoRoot = $PSScriptRoot
$distDir = Join-Path $repoRoot "dist"
$workshopDir = Join-Path $GameDir "Ostranauts_Data\Mods\OstranautsMP"

Write-Host "=== 1) Running verify.ps1 ===" -ForegroundColor Cyan
& "$repoRoot\verify.ps1" -GameDir $GameDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$modDll = Join-Path $repoRoot "src\OstranautsMultiplayer\bin\Release\OstranautsMultiplayer.dll"
if (-not (Test-Path $modDll)) { throw "Built DLL not found: $modDll" }

Add-Type -AssemblyName System.Drawing

function New-CoverImage([string]$OutPath, [int]$Size) {
    $bmp = New-Object System.Drawing.Bitmap($Size, $Size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit

    # Deep space noir background gradient
    $rect = New-Object System.Drawing.Rectangle(0, 0, $Size, $Size)
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect,
        [System.Drawing.Color]::FromArgb(14, 18, 28),
        [System.Drawing.Color]::FromArgb(28, 36, 48),
        45
    )
    $g.FillRectangle($bgBrush, $rect)

    # Subtle industrial yellow border
    $amber = [System.Drawing.Color]::FromArgb(240, 196, 54)
    $pen = New-Object System.Drawing.Pen($amber, [Math]::Max(3, [int]($Size * 0.015)))
    $margin = [int]($Size * 0.05)
    $g.DrawRectangle($pen, $margin, $margin, $Size - ($margin * 2), $Size - ($margin * 2))

    # Subtle grid lines
    $gridPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(30, 240, 196, 54), 1)
    for ($i = $margin; $i -lt ($Size - $margin); $i += [int]($Size / 8)) {
        $g.DrawLine($gridPen, $i, $margin, $i, $Size - $margin)
        $g.DrawLine($gridPen, $margin, $i, $Size - $margin, $i)
    }

    # Text formatting
    $sf = New-Object System.Drawing.StringFormat
    $sf.Alignment = [System.Drawing.StringAlignment]::Center
    $sf.LineAlignment = [System.Drawing.StringAlignment]::Center

    $titleFont = New-Object System.Drawing.Font("Consolas", [float]($Size * 0.095), [System.Drawing.FontStyle]::Bold)
    $subFont = New-Object System.Drawing.Font("Consolas", [float]($Size * 0.052), [System.Drawing.FontStyle]::Bold)
    $verFont = New-Object System.Drawing.Font("Consolas", [float]($Size * 0.042), [System.Drawing.FontStyle]::Regular)

    $amberBrush = New-Object System.Drawing.SolidBrush($amber)
    $whiteBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(235, 240, 245))
    $mutedBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(165, 180, 195))

    $r1 = New-Object System.Drawing.RectangleF([float]0, [float]($Size * 0.24), [float]$Size, [float]($Size * 0.18))
    $r2 = New-Object System.Drawing.RectangleF([float]0, [float]($Size * 0.40), [float]$Size, [float]($Size * 0.18))
    $r3 = New-Object System.Drawing.RectangleF([float]0, [float]($Size * 0.60), [float]$Size, [float]($Size * 0.12))
    $r4 = New-Object System.Drawing.RectangleF([float]0, [float]($Size * 0.74), [float]$Size, [float]($Size * 0.10))

    $g.DrawString("OSTRANAUTS", $titleFont, $whiteBrush, $r1, $sf)
    $g.DrawString("MULTIPLAYER", $titleFont, $amberBrush, $r2, $sf)
    $g.DrawString("CO-OP MOD (WIP)", $subFont, $mutedBrush, $r3, $sf)
    $g.DrawString("v$Version  |  BepInEx 5", $verFont, $mutedBrush, $r4, $sf)

    $dir = Split-Path $OutPath -Parent
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $bmp.Save($OutPath, [System.Drawing.Imaging.ImageFormat]::Png)

    $g.Dispose(); $bmp.Dispose(); $bgBrush.Dispose(); $pen.Dispose(); $gridPen.Dispose()
    $titleFont.Dispose(); $subFont.Dispose(); $verFont.Dispose()
    $amberBrush.Dispose(); $whiteBrush.Dispose(); $mutedBrush.Dispose(); $sf.Dispose()
}

Write-Host "`n=== 2) Preparing Steam Workshop folder: $workshopDir ===" -ForegroundColor Cyan
New-Item -ItemType Directory -Path "$workshopDir\BepInEx_Plugin" -Force | Out-Null
Copy-Item $modDll "$workshopDir\BepInEx_Plugin\OstranautsMultiplayer.dll" -Force
New-CoverImage "$workshopDir\preview.png" 512

# Preserve existing strWorkshopID if already published to Steam Workshop
$existingWorkshopId = "3863331372"
$existingModInfoPath = Join-Path $workshopDir "mod_info.json"
if (Test-Path $existingModInfoPath) {
    $rawInfo = Get-Content $existingModInfoPath -Raw
    if ($rawInfo -match '"strWorkshopID"\s*:\s*"(\d+)"') {
        $existingWorkshopId = $Matches[1]
    }
}

$modInfo = @"
[
  {
    "strName" : "OstranautsMP - Co-op Multiplayer Mod (WIP)",
    "strAuthor" : "lenhare",
    "strModURL" : "https://github.com/lenhare/OstranautsMP",
    "strGameVersion" : "1.1.0.13",
    "strModVersion"  : "$Version",
    "strNotes"       : "EARLY WIP CO-OP MULTIPLAYER MOD (Open Source / MIT). IMPORTANT: Ostranauts Workshop only loads JSON data mods natively — to run this C# code mod, install BepInEx 5 (win_x64) and copy BepInEx_Plugin/OstranautsMultiplayer.dll into Ostranauts/BepInEx/plugins/. Press F9 in-game for the Host/Join menu. Full source, roadmap, and contributions: https://github.com/lenhare/OstranautsMP",
    "strWorkshopID"  : "$existingWorkshopId"
  }
]
"@
Set-Content -Path "$workshopDir\mod_info.json" -Value $modInfo -Encoding UTF8

$installTxt = @"
OstranautsMP v$Version (Early Co-op Multiplayer Prototype - Open Source)
GitHub: https://github.com/lenhare/OstranautsMP

IMPORTANT:
Ostranauts' built-in Steam Workshop loader only loads JSON/image data mods.
Because OstranautsMP is a C# code mod, it requires BepInEx 5 (win_x64):

1. Download BepInEx 5.4.23.x (win_x64) from:
   https://github.com/BepInEx/BepInEx/releases
2. Extract BepInEx into your Ostranauts root folder (next to Ostranauts.exe).
3. Copy "BepInEx_Plugin\OstranautsMultiplayer.dll" into:
   Ostranauts\BepInEx\plugins\OstranautsMultiplayer\
4. Launch Ostranauts and press F9 in-game to open the Multiplayer menu!

Both players should currently load the same save file before connecting.
Contributions & Pull Requests are very welcome on GitHub!
"@
Set-Content -Path "$workshopDir\INSTALL.txt" -Value $installTxt -Encoding UTF8

Write-Host "`n=== 3) Building Thunderstore & GitHub Release ZIPs in $distDir ===" -ForegroundColor Cyan
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

# Thunderstore package
$tsStage = Join-Path $distDir "_ts_stage"
if (Test-Path $tsStage) { Remove-Item $tsStage -Recurse -Force }
New-Item -ItemType Directory -Path "$tsStage\plugins\OstranautsMultiplayer" -Force | Out-Null
Copy-Item $modDll "$tsStage\plugins\OstranautsMultiplayer\OstranautsMultiplayer.dll" -Force
Copy-Item "$repoRoot\README.md" "$tsStage\README.md" -Force
New-CoverImage "$tsStage\icon.png" 256

$tsManifest = @"
{
  "name": "OstranautsMP",
  "version_number": "$Version",
  "website_url": "https://github.com/lenhare/OstranautsMP",
  "description": "Open-source co-op multiplayer mod (WIP) for Ostranauts. Two players control separate crew members in real time with chat, doors, time sync, and item exchange.",
  "dependencies": [
    "BepInEx-BepInExPack_Ostranauts-5.4.2100"
  ]
}
"@
Set-Content -Path "$tsStage\manifest.json" -Value $tsManifest -Encoding UTF8

$tsZip = Join-Path $distDir "OstranautsMP-v$Version-Thunderstore.zip"
if (Test-Path $tsZip) { Remove-Item $tsZip -Force }
Compress-Archive -Path "$tsStage\*" -DestinationPath $tsZip -Force
Remove-Item $tsStage -Recurse -Force

# Manual BepInEx / GitHub Releases package
$ghStage = Join-Path $distDir "_gh_stage"
if (Test-Path $ghStage) { Remove-Item $ghStage -Recurse -Force }
New-Item -ItemType Directory -Path "$ghStage\BepInEx\plugins\OstranautsMultiplayer" -Force | Out-Null
Copy-Item $modDll "$ghStage\BepInEx\plugins\OstranautsMultiplayer\OstranautsMultiplayer.dll" -Force
Copy-Item "$workshopDir\INSTALL.txt" "$ghStage\INSTALL.txt" -Force
Copy-Item "$repoRoot\README.md" "$ghStage\README.md" -Force
Copy-Item "$repoRoot\LICENSE" "$ghStage\LICENSE" -Force

$ghZip = Join-Path $distDir "OstranautsMP-v$Version-BepInEx.zip"
if (Test-Path $ghZip) { Remove-Item $ghZip -Force }
Compress-Archive -Path "$ghStage\*" -DestinationPath $ghZip -Force
Remove-Item $ghStage -Recurse -Force

Write-Host "`nDone! Generated artifacts:" -ForegroundColor Green
Write-Host "  Steam Workshop folder : $workshopDir"
Write-Host "  Thunderstore ZIP      : $tsZip"
Write-Host "  GitHub Release ZIP    : $ghZip"
