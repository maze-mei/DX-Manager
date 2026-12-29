$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$output=Join-Path $repo '.build-tools\native-dex\overlay-test-classes'
[IO.Directory]::CreateDirectory($output)|Out-Null
$sources=@(Get-ChildItem -LiteralPath (Join-Path $repo 'NativeDex\tests\overlay-fakes') -Recurse -File -Filter '*.java'|ForEach-Object {$_.FullName})
$sources+=@((Join-Path $repo 'NativeDex\src\io\github\mazemei\dxmnativedex\NativeIdentity.java'),(Join-Path $repo 'NativeDex\src\io\github\mazemei\dxmnativedex\PhoneCurtainOverlay.java'),(Join-Path $repo 'NativeDex\tests\PhoneCurtainOverlayTests.java'))
& (Join-Path $env:JAVA_HOME 'bin\javac.exe') --release 8 -encoding UTF-8 -classpath $output -d $output @sources
if($LASTEXITCODE -ne 0){throw 'Phone curtain fixture compilation failed.'}
& (Join-Path $env:JAVA_HOME 'bin\java.exe') -classpath $output PhoneCurtainOverlayTests
if($LASTEXITCODE -ne 0){throw 'Phone curtain surface fixtures failed.'}
