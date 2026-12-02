param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string[]]$FileNames,
    [Parameter(Mandatory)][string]$DestinationRoot
)

$ErrorActionPreference = 'Stop'
$archiveHashes = @{
    '5.0.1' = '16c3fc2068df64946f670e3504b4752073ebae47a416a45b46e79a5ab19c689b'
}
if (!$archiveHashes.ContainsKey($Version)) {
    throw "No pinned Windows ARM64 scrcpy archive for version $Version."
}
$archive = [IO.Path]::GetTempFileName()
try {
    $archiveName = "scrcpy-winarm64-v$Version"
    $url = "https://github.com/Genymobile/scrcpy/releases/download/v$Version/$archiveName.zip"
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $archive
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $archiveHashes[$Version]) {
        throw "The Windows ARM64 scrcpy $Version archive failed SHA-256 verification."
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $entries = foreach ($name in $FileNames) {
            if ([IO.Path]::GetFileName($name) -ne $name) { throw "Invalid runtime filename: $name" }
            $entry = $zip.GetEntry("$archiveName/$name")
            if (!$entry) { throw "File missing from the pinned ARM64 scrcpy archive: $name" }
            $entry
        }
        [IO.Directory]::CreateDirectory($DestinationRoot) | Out-Null
        foreach ($entry in $entries) {
            [IO.Compression.ZipFileExtensions]::ExtractToFile(
                $entry, (Join-Path $DestinationRoot $entry.Name))
        }
    } finally {
        $zip.Dispose()
    }
} finally {
    Remove-Item -LiteralPath $archive -Force
}
