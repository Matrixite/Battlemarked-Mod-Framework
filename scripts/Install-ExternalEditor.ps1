# Companion installation is isolated from the transactional game DLL installer.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$GameDir,
    [Parameter(Mandatory=$true)][string]$Dotnet
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = Join-Path $root 'tools\LevelEditor3D'
$manifest = Get-Content -LiteralPath (Join-Path $root 'bmf-update.json') -Raw | ConvertFrom-Json
$version = [string]$manifest.version
if ($version -cnotmatch '^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})$') { throw 'Invalid companion version.' }
$base = Join-Path $GameDir 'BepInEx\config\BattlemarkedModFramework\BMF-LevelEditor'
New-Item -ItemType Directory -Path $base -Force | Out-Null
$installed = Join-Path $base "Editor-v$version"
$projectDir = Join-Path $base "Editor-v$version-source"
$exe = Join-Path $installed 'BMF.LevelEditor.exe'
if ((Test-Path -LiteralPath $exe -PathType Leaf) -and (Test-Path -LiteralPath (Join-Path $installed 'BMF.LevelEditor.dll') -PathType Leaf)) {
    Write-Host "3D Level Editor already available: $exe"
    return
}
# Retain buildable source even if a Windows SDK/desktop targeting pack is missing.
# Do not copy build artefacts or overwrite an existing user's source directory.
if (!(Test-Path -LiteralPath $projectDir)) {
    $sourceStage = Join-Path $base ('.source-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $sourceStage | Out-Null
    try {
        foreach ($name in @('BMF.LevelEditor.csproj','Plan.cs','Program.cs','EditorWindow.cs','Build-Editor.cmd')) {
            Copy-Item -LiteralPath (Join-Path $source $name) -Destination $sourceStage
        }
        Move-Item -LiteralPath $sourceStage -Destination $projectDir
    }
    finally { if (Test-Path -LiteralPath $sourceStage) { Remove-Item -LiteralPath $sourceStage -Recurse -Force } }
}
# Build from the verified repository source, not from a previously extracted editable copy.
$project = Join-Path $source 'BMF.LevelEditor.csproj'
$stage = Join-Path $base ('.build-' + [Guid]::NewGuid().ToString('N'))
$stdout = Join-Path $base "editor-v$version.stdout.log"
$stderr = Join-Path $base "editor-v$version.stderr.log"
try {
    $arguments = @('build', ('"{0}"' -f $project), '-c', 'Release', '--disable-build-servers',
        '-p:UseSharedCompilation=false', '-nr:false', ("-p:Version=$version"), '-o', ('"{0}"' -f $stage))
    $process = Start-Process -FilePath $Dotnet -ArgumentList $arguments -NoNewWindow -Wait -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    if ($process.ExitCode -ne 0) { throw "Companion build exit code $($process.ExitCode). See $stdout and $stderr." }
    foreach ($file in @('BMF.LevelEditor.exe','BMF.LevelEditor.dll','BMF.LevelEditor.deps.json','BMF.LevelEditor.runtimeconfig.json')) {
        if (!(Test-Path -LiteralPath (Join-Path $stage $file) -PathType Leaf)) { throw "Companion output missing: $file" }
    }
    if (Test-Path -LiteralPath $installed) { throw "Existing editor folder is incomplete; preserved: $installed" }
    Move-Item -LiteralPath $stage -Destination $installed
    Write-Host "3D Level Editor installed: $exe"
}
finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
