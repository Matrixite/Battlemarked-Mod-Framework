# Stage a Unity project independently of the transactional game DLL installer.
# Never install Unity, launch Unity, or build silently during a game update.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$GameDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = Join-Path $root 'tools\UnityLevelEditor'
$manifest = Get-Content -LiteralPath (Join-Path $root 'bmf-update.json') -Raw | ConvertFrom-Json
$version = [string]$manifest.version
if ($version -cnotmatch '^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})$') { throw 'Invalid companion version.' }
$base = Join-Path $GameDir 'BepInEx\config\BattlemarkedModFramework\BMF-LevelEditor'
New-Item -ItemType Directory -Path $base -Force | Out-Null
$installed = Join-Path $base "UnityEditor-v$version"
if (Test-Path -LiteralPath $installed) {
    if (!(Test-Path -LiteralPath (Join-Path $installed 'ProjectSettings\ProjectVersion.txt') -PathType Leaf)) {
        throw "Existing Unity project folder is incomplete; preserved: $installed"
    }
    Write-Host "Unity level editor project already exists: $installed"
    return
}
$stage = Join-Path $base ('.unity-source-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    # Copy only authored project data; no generated Unity Library or built players.
    foreach ($entry in @('Assets','Packages','ProjectSettings','Open-Unity-Editor.cmd','README.md','.gitignore')) {
        Copy-Item -LiteralPath (Join-Path $source $entry) -Destination $stage -Recurse
    }
    foreach ($entry in @('ProjectSettings\ProjectVersion.txt','Packages\manifest.json','Assets\BMF\Runtime\LevelPlan.cs','Assets\BMF\Runtime\LevelEditorRuntime.cs','Assets\BMF\Editor\EditorSetup.cs','Open-Unity-Editor.cmd')) {
        if (!(Test-Path -LiteralPath (Join-Path $stage $entry) -PathType Leaf)) { throw "Unity project missing: $entry" }
    }
    Move-Item -LiteralPath $stage -Destination $installed
    Write-Host "Unity Level Editor project installed: $installed"
}
finally { if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force } }
