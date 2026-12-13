param(
  [string]$Version = "1.0.0",
  [string]$ChangelogPath = "",
  [switch]$NoRestore,
  [switch]$SelfContained
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'LcdFusion\LcdFusion.csproj'

$flavor = if ($SelfContained) { "portable-selfcontained" } else { "portable" }
$runId = "{0}-{1}" -f $PID, ([Guid]::NewGuid().ToString('N').Substring(0, 8))
$pub = Join-Path $env:TEMP ("lcdpublish-" + $runId)
$stageParent = Join-Path $env:TEMP ("lcdpack-" + $runId)
$stage = Join-Path $stageParent ("LcdFusion-" + $Version + "-" + $flavor)

try {
  # 1) publish (net8.0-windows, win-x64; framework-dependent by default, or self-contained when -SelfContained is set)
  $selfContainedFlag = if ($SelfContained) { '--self-contained' } else { '--no-self-contained' }
  $pubArgs = @(
    'publish', $proj,
    '-c', 'Release',
    '-r', 'win-x64',
    $selfContainedFlag,
    '-o', $pub,
    '--nologo',
    "/p:Version=$Version",
    "/p:InformationalVersion=$Version"
  )
  if ($NoRestore) { $pubArgs += '--no-restore' }
  & dotnet @pubArgs
  if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

  # 2) stage the portable payload (MIT binaries + docs + licenses; strictly exclude .pdb, dashboards\, and GPL wpe-renderer.exe)
  New-Item -ItemType Directory -Force -Path (Join-Path $stage 'licenses') | Out-Null
  New-Item -ItemType Directory -Force -Path (Join-Path $stage 'renderer') | Out-Null

  Get-ChildItem $pub -Recurse -File |
    ForEach-Object {
      $rel = $_.FullName.Substring($pub.Length).TrimStart('\', '/')
      [PSCustomObject]@{ File = $_; Rel = $rel }
    } |
    Where-Object {
      $_.File.Extension -ine '.pdb' -and
      $_.File.Name -ine 'wpe-renderer.exe' -and
      $_.Rel -notmatch '(^|[\\/])publish([\\/]|$)' -and
      $_.Rel -notmatch '(^|[\\/])dashboards([\\/]|$)'
    } |
    ForEach-Object {
      $dest = Join-Path $stage $_.Rel
      $destDir = Split-Path -Parent $dest
      if (-not (Test-Path $destDir)) { New-Item -ItemType Directory -Force -Path $destDir | Out-Null }
      Copy-Item $_.File.FullName $dest -Force
    }

  foreach ($requiredFile in @('LcdFusion.exe', 'LcdFusion.dll', 'LcdFusion.deps.json', 'LcdFusion.runtimeconfig.json')) {
    if (-not (Test-Path (Join-Path $stage $requiredFile))) {
      throw "Expected published file missing from staging directory: $requiredFile"
    }
  }

  Copy-Item (Join-Path $root 'README.md') $stage -Force
  Copy-Item (Join-Path $root 'LcdFusion\THIRD_PARTY_NOTICES.md') $stage -Force
  Copy-Item (Join-Path $root 'LcdFusion\licenses\*') (Join-Path $stage 'licenses') -Force

  $ipcDoc = Join-Path $root 'docs\wpe-renderer-ipc.md'
  $hasIpcDoc = Test-Path $ipcDoc
  if ($hasIpcDoc) {
    Copy-Item $ipcDoc (Join-Path $stage 'renderer\wpe-renderer-ipc.md') -Force
  }
  if ($ChangelogPath) {
    $resolvedChangelog = Resolve-Path $ChangelogPath -ErrorAction Stop
    Copy-Item $resolvedChangelog (Join-Path $stage 'CHANGELOG.md') -Force
  }

  # Optional external Wallpaper Engine renderer distribution note (keeps MIT and GPL-2.0 strictly separated)
  $rendererNote = @'
Optional External Wallpaper Engine Renderer (Separate Distribution)
===================================================================

LCD Fusion (MIT license, x64) does NOT bundle any GPL-2.0 renderer binary
or any copyrighted Wallpaper Engine assets.

To enable Wallpaper Engine Scene backgrounds:
1. Obtain or build the standalone GPL-2.0 x64 renderer (LcdFusion-WpeRenderer)
   separately from its own repository/release package.
2. Place wpe-renderer.exe in this renderer\ folder:
     <LcdFusionDir>\renderer\wpe-renderer.exe
   (or select its path manually inside LCD Fusion's Wallpaper dialog).
3. Ensure Wallpaper Engine is installed via Steam on your PC; LCD Fusion reads
   your local Steam Workshop (431960) and wallpaper_engine\assets at runtime.
'@
  if ($hasIpcDoc) {
    $rendererNote += "`r`n`r`nSee wpe-renderer-ipc.md in this folder for the public IPC v1 protocol."
  }
  Set-Content -Path (Join-Path $stage 'renderer\README.txt') -Value $rendererNote -Encoding UTF8

  # 3) zip + sha256 checksum
  $zip = Join-Path $root ("LcdFusion-" + $Version + "-" + $flavor + ".zip")
  if (Test-Path $zip) { Remove-Item $zip -Force }
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  [System.IO.Compression.ZipFile]::CreateFromDirectory($stageParent, $zip)

  $hash = (Get-FileHash -Path $zip -Algorithm SHA256).Hash.ToLowerInvariant()
  $shaFile = $zip + ".sha256"
  Set-Content -Path $shaFile -Value ("$hash  $(Split-Path -Leaf $zip)") -Encoding ASCII

  Write-Output $zip
}
finally {
  if (Test-Path $pub) { Remove-Item $pub -Recurse -Force -ErrorAction SilentlyContinue }
  if (Test-Path $stageParent) { Remove-Item $stageParent -Recurse -Force -ErrorAction SilentlyContinue }
}
