<#
.SYNOPSIS
    Renders the PostKid logo masters into the files the app and the installer use.

    postkid-icon.svg        -> master, used for 32 px and up
    postkid-icon-small.svg  -> heavier-stroked master, used for 16-24 px

    Writes:
      src\PostKid.App\Resources\AppIcon\appicon.ico   (16..256 px, embedded in PostKid.App.exe; also the setup icon)
      installer\assets\wizard-small-*.png             (Inno Setup WizardSmallImageFile, 100/150/200 %)
      installer\assets\wizard-large-*.png             (Inno Setup WizardImageFile, 100/150/200 %)

    Needs Google Chrome or Microsoft Edge (headless rendering). The large wizard image loads the
    Fredoka font from Google Fonts, so run it online.

.EXAMPLE
    .\design\logo\export.ps1
#>
[CmdletBinding()]
param([string]$Browser)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$here      = $PSScriptRoot
$root      = Resolve-Path (Join-Path $here '..\..')
$icoOut    = Join-Path $root 'src\PostKid.App\Resources\AppIcon\appicon.ico'
$wizardDir = Join-Path $root 'installer\assets'
$tmp       = Join-Path ([IO.Path]::GetTempPath()) ("postkid-logo-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $tmp, $wizardDir | Out-Null

if (-not $Browser) {
    $Browser = @(
        (Join-Path $env:ProgramFiles 'Google\Chrome\Application\chrome.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Google\Chrome\Application\chrome.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application\msedge.exe'),
        (Join-Path $env:ProgramFiles 'Microsoft\Edge\Application\msedge.exe')
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $Browser) { throw 'Chrome or Edge not found; pass -Browser <path>' }
}

function ConvertTo-FileUrl([string]$path) { 'file:///' + ((Resolve-Path $path).Path -replace '\\', '/') }

# Renders an HTML snippet in a 600x700 headless window with a transparent background, then crops
# the top-left $Width x $Height pixels (of the device-scaled screenshot) into $OutFile.
function Invoke-Render([string]$Html, [int]$Width, [int]$Height, [string]$OutFile, [double]$Scale = 1) {
    $page = Join-Path $tmp ("p" + [guid]::NewGuid().ToString('N') + '.html')
    $shot = Join-Path $tmp ("s" + [guid]::NewGuid().ToString('N') + '.png')
    Set-Content -Path $page -Value $Html -Encoding UTF8
    $chromeArgs = @('--headless=new', '--disable-gpu', '--hide-scrollbars', '--allow-file-access-from-files',
        "--force-device-scale-factor=$Scale", '--default-background-color=00000000', '--virtual-time-budget=5000',
        '--window-size=600,700', "--user-data-dir=$tmp\profile", "--screenshot=$shot", (ConvertTo-FileUrl $page)) |
        ForEach-Object { if ($_ -match ' ') { '"' + $_ + '"' } else { $_ } }   # Start-Process does not quote for us
    $p =Start-Process -FilePath $Browser -ArgumentList $chromeArgs -Wait -PassThru -WindowStyle Hidden
    if (-not (Test-Path $shot)) { throw "Render failed (exit $($p.ExitCode)) for $OutFile" }
    $src = [Drawing.Bitmap]::FromFile($shot)
    try {
        $dst = $src.Clone([Drawing.Rectangle]::new(0, 0, $Width, $Height), [Drawing.Imaging.PixelFormat]::Format32bppArgb)
        try { $dst.Save($OutFile, [Drawing.Imaging.ImageFormat]::Png) } finally { $dst.Dispose() }
    } finally { $src.Dispose() }
}

function Get-IconHtml([string]$svg, [int]$size) {
    "<!doctype html><html><body style=`"margin:0;background:transparent`"><img src=`"$(ConvertTo-FileUrl (Join-Path $here $svg))`" width=`"$size`" height=`"$size`" style=`"display:block`"></body></html>"
}

# ── appicon.ico ────────────────────────────────────────────────────────────────────────────────
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
    $svg = if ($s -le 24) { 'postkid-icon-small.svg' } else { 'postkid-icon.svg' }
    $out = Join-Path $tmp "icon-$s.png"
    Invoke-Render (Get-IconHtml $svg $s) $s $s $out
    [pscustomobject]@{ Size = $s; Bytes = [IO.File]::ReadAllBytes($out) }
}

# ICO container with PNG-compressed entries (supported by Windows Vista and later).
$ms = New-Object IO.MemoryStream
$bw = New-Object IO.BinaryWriter($ms)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($p in $pngs) {
    $dim = if ($p.Size -ge 256) { 0 } else { $p.Size }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$p.Bytes.Length); $bw.Write([uint32]$offset)
    $offset += $p.Bytes.Length
}
foreach ($p in $pngs) { $bw.Write($p.Bytes) }
$bw.Flush()
[IO.File]::WriteAllBytes($icoOut, $ms.ToArray())
Write-Host "appicon.ico  -> $icoOut ($($sizes -join ', ') px)" -ForegroundColor Green

# ── Inno Setup wizard images ──────────────────────────────────────────────────────────────────
# Small image (top right of inner pages): the icon on a transparent background.
foreach ($pair in @(@(55, 100), @(83, 150), @(110, 200))) {
    $s = $pair[0]
    Invoke-Render (Get-IconHtml 'postkid-icon.svg' $s) $s $s (Join-Path $wizardDir "wizard-small-$($pair[1]).png")
}

# Large image (left panel of the welcome and finish pages): 164x314 at 100 %.
$face = (Get-Content (Join-Path $here 'postkid-icon.svg') -Raw) -replace '<rect [^>]*/>', '' -replace '<svg ', '<svg width="120" height="120" '
$largeHtml = @"
<!doctype html><html><head>
<link href="https://fonts.googleapis.com/css2?family=Fredoka:wght@600&display=block" rel="stylesheet">
<style>
  html,body{margin:0;background:transparent}
  .panel{width:164px;height:314px;box-sizing:border-box;position:relative;overflow:hidden;
         background:linear-gradient(160deg,#A5B4FC 0%,#6366F1 55%,#4338CA 100%);
         display:flex;flex-direction:column;align-items:center;justify-content:center;gap:6px;
         font-family:'Fredoka',sans-serif;color:#fff}
  .panel::before,.panel::after{content:"";position:absolute;border-radius:50%;background:rgba(255,255,255,.08)}
  .panel::before{width:220px;height:220px;left:-110px;top:-80px}
  .panel::after{width:180px;height:180px;right:-90px;bottom:-60px}
  .name{font-size:28px;font-weight:600;letter-spacing:-.01em;line-height:1;position:relative}
  .tag{font-size:11px;opacity:.85;position:relative;font-family:'Segoe UI',sans-serif}
  svg{position:relative;margin-top:-24px}
</style></head><body><div class="panel">$face<div class="name">PostKid</div><div class="tag">local-first API client</div></div></body></html>
"@
foreach ($pair in @(@(1, 100), @(1.5, 150), @(2, 200))) {
    $scale = $pair[0]
    Invoke-Render $largeHtml ([int](164 * $scale)) ([int](314 * $scale)) (Join-Path $wizardDir "wizard-large-$($pair[1]).png") $scale
}
Write-Host "wizard images -> $wizardDir" -ForegroundColor Green

Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
