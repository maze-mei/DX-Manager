$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$root=Join-Path $repo '.build-tools\preview-appearance'
[IO.Directory]::CreateDirectory($root)|Out-Null
[IO.Directory]::CreateDirectory((Join-Path $root 'ko'))|Out-Null
$product=Join-Path $repo 'DexManager\bin\Release\DXManager.exe'
Copy-Item -LiteralPath $product -Destination (Join-Path $root 'DXManager.exe') -Force
Copy-Item -LiteralPath (Join-Path $repo 'DexManager\bin\Release\ko\DXManager.resources.dll') -Destination (Join-Path $root 'ko\DXManager.resources.dll') -Force
$compiler=Join-Path ([IO.Path]::GetDirectoryName($env:DXM_MSBUILD)) 'Roslyn\csc.exe'
$test=Join-Path $root 'PreviewAppearanceTests.exe'
& $compiler /nologo /target:exe /platform:x64 ("/out:"+$test) ("/reference:"+$product) /reference:System.Windows.Forms.dll /reference:System.Drawing.dll (Join-Path $repo 'DexManager.MultiDeviceTests\PreviewAppearanceIntegrationTests.cs')
if($LASTEXITCODE -ne 0){throw 'Preview appearance checks did not compile'}
& $test *> (Join-Path $root 'appearance.log')
if($LASTEXITCODE -ne 0){Get-Content (Join-Path $root 'appearance.log') -Tail 14;throw 'Mini bar contrast checks failed'}
Get-Content (Join-Path $root 'appearance.log') -Tail 1
foreach($replay in @($false,$true)){
    $mode=if($replay){'Preview'}else{'Release'}
    $probe=Join-Path $root ('Onboarding'+$mode+'Tests.exe')
    Copy-Item -LiteralPath $test -Destination $probe -Force
    [xml]$configuration=[IO.File]::ReadAllText($product+'.config')
    $setting=$configuration.SelectSingleNode('/configuration/appSettings/add[@key="PreviewFirstRunNotice"]')
    $setting.SetAttribute('value',$replay.ToString().ToLowerInvariant())
    $configuration.SelectSingleNode('/configuration/appSettings/add[@key="PreviewAutomaticLogs"]').SetAttribute('value',$replay.ToString().ToLowerInvariant())
    $configuration.Save($probe+'.config')
    & $probe --consent $replay.ToString().ToLowerInvariant() *> (Join-Path $root ('onboarding-'+$mode+'.log'))
    if($LASTEXITCODE -ne 0){Get-Content (Join-Path $root ('onboarding-'+$mode+'.log'));throw ('Onboarding policy failed: '+$mode)}
    Get-Content (Join-Path $root ('onboarding-'+$mode+'.log')) -Tail 1
}
