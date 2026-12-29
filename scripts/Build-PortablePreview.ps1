param([switch]$SkipBuild)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$dist=Join-Path $repo 'dist'
$preview=[IO.Path]::GetFullPath((Join-Path $dist 'Preview'))
$stageRoot=Join-Path $repo '.build-tools\preview-staging'
$stage=Join-Path $stageRoot 'payload'
function Assert-PreviewPath([string]$relative) {
    if([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative)){throw 'Invalid preview manifest path'}
    $absolute=[IO.Path]::GetFullPath((Join-Path $preview $relative))
    if(!$absolute.StartsWith($preview.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Preview path escapes the fixed folder'}
    if($relative -match '^(config|logs|screenshot|receive)[\\/]') {throw 'User data cannot be managed or deleted by the preview manifest'}
    return $absolute
}
foreach($process in Get-Process -Name DXManager -ErrorAction SilentlyContinue) {
    if($process.Path -and [IO.Path]::GetFullPath($process.Path).Equals((Join-Path $preview 'DXManager.exe'),[StringComparison]::OrdinalIgnoreCase)) {
        throw 'The fixed preview is running. Exit it from the tray before rebuilding.'
    }
}
if(!$SkipBuild){& (Join-Path $PSScriptRoot 'Verify-OfficialBuild.ps1')}
$parameters=@{NoArchive=$true;OutputRoot=$stageRoot;PackageDirectoryName='payload'}
$parameters.SkipBuild=$true
& (Join-Path $PSScriptRoot 'Package-Release.ps1') @parameters
# Match release onboarding and keep preview diagnostics enabled.
$previewConfig=Join-Path $stage 'DXManager.exe.config'
[xml]$configuration=[IO.File]::ReadAllText($previewConfig)
$replay=$configuration.SelectSingleNode('/configuration/appSettings/add[@key="PreviewFirstRunNotice"]')
if($null -eq $replay){throw 'Preview notice switch is missing from the compiled application config'}
$replay.SetAttribute('value','false')
$configuration.SelectSingleNode('/configuration/appSettings/add[@key="PreviewAutomaticLogs"]').SetAttribute('value','true')
$configuration.Save($previewConfig)
& (Join-Path $PSScriptRoot 'Sync-ScrcpyRuntime.ps1') -DestinationRoot (Join-Path $stage 'tools\scrcpy')

New-Item -ItemType Directory -Path $preview -Force | Out-Null
if((Get-Item -LiteralPath $preview).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Preview folder must not be a reparse point'}
if(@(Get-ChildItem -LiteralPath $preview -Recurse -Attributes ReparsePoint).Count){throw 'Preview payload must not contain reparse points'}
$managed=@(Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object {$_.FullName.Substring($stage.Length+1)} | Where-Object {$_ -notmatch '^(config|logs|screenshot|receive)[\\/]'} )
$manifest=Join-Path $preview 'preview-files.json'
if(Test-Path -LiteralPath $manifest) {
    $previous=[IO.File]::ReadAllText($manifest) | ConvertFrom-Json
    foreach($relative in $previous.Files) {
        $target=Assert-PreviewPath $relative
        if($relative -notin $managed -and (Test-Path -LiteralPath $target -PathType Leaf)){Remove-Item -LiteralPath $target -Force}
    }
}
foreach($relative in $managed) {
    $target=Assert-PreviewPath $relative
    New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($target)) -Force | Out-Null
    $source=Join-Path $stage $relative
    # An unchanged bundled ADB can be running; do not overwrite identical runtime files.
    if((Test-Path -LiteralPath $target -PathType Leaf) -and
       (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash){continue}
    Copy-Item -LiteralPath $source -Destination $target -Force
}
# Obsolete packaged guides were managed files; remove their now-empty directories only.
$oldDocs=Join-Path $preview 'docs'
if(Test-Path -LiteralPath $oldDocs) {
    foreach($directory in @(Get-ChildItem -LiteralPath $oldDocs -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending)) {
        if(@(Get-ChildItem -LiteralPath $directory.FullName -Force).Count -eq 0){Remove-Item -LiteralPath $directory.FullName -Force}
    }
    if(@(Get-ChildItem -LiteralPath $oldDocs -Force).Count -eq 0){Remove-Item -LiteralPath $oldDocs -Force}
}
$configDir=Join-Path $preview 'config'; New-Item -ItemType Directory -Path $configDir -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $stage 'config\README.txt') -Destination $configDir -Force
[IO.File]::WriteAllText($manifest,([pscustomobject]@{Folder='Preview';Files=$managed} | ConvertTo-Json -Depth 4),[Text.UTF8Encoding]::new($true))
$pin=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'scrcpy-runtime.json') -Raw | ConvertFrom-Json
. (Join-Path $PSScriptRoot 'Get-CompanionRoot.ps1')
$companionRoot=Get-DxmCompanionRoot -RepositoryRoot $repo
$companion=Get-Content -LiteralPath (Join-Path $companionRoot 'release.json') -Raw | ConvertFrom-Json
$identity=[pscustomobject]@{
 Version=(Get-Item -LiteralPath (Join-Path $preview 'DXManager.exe')).VersionInfo.ProductVersion
 Edition='Official GitHub portable';AutomaticAppTracking=$true;PreviewFirstRunNotice=$false;PreviewAutomaticLogs=$true
 ExeSha256=(Get-FileHash -LiteralPath (Join-Path $preview 'DXManager.exe')).Hash
 ScrcpyVersion=$pin.Version;ScrcpyArchiveSha256=$pin.ArchiveSha256
 ScrcpyExeSha256=(Get-FileHash -LiteralPath (Join-Path $preview 'tools\scrcpy\scrcpy.exe')).Hash
 ScrcpyServerSha256=(Get-FileHash -LiteralPath (Join-Path $preview 'tools\scrcpy\scrcpy-server')).Hash
 CompanionVersion=$companion.VersionName;CompanionPackage=$companion.PackageName
 CompanionSha256=(Get-FileHash -LiteralPath (Join-Path $preview 'tools\companion\DX-Companion.apk')).Hash
}
[IO.File]::WriteAllText((Join-Path $preview 'official-build-identity.json'),($identity | ConvertTo-Json),[Text.UTF8Encoding]::new($true))
Write-Host "Fixed preview: $preview"
Write-Host 'Existing settings, acknowledgement, logs and captures were preserved. No ZIP created.'
