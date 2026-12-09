[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $OutputDirectory,
    [string] $FfmpegPath
)

$ErrorActionPreference = 'Stop'
$output = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
$target = Join-Path $output 'ffmpeg.exe'
if ($FfmpegPath) {
    $encoder = (Get-Item -LiteralPath $FfmpegPath).FullName
    if ($encoder -ne $target) { Copy-Item -LiteralPath $encoder -Destination $target -Force }
} else {
    # Use the standalone win64 binary. Python is not required by the app or build.
    $cache = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '..\.dependencies')).FullName
    $name = 'imageio_ffmpeg-0.6.0-py3-none-win_amd64.whl'
    $wheel = Join-Path $cache $name
    $checksum = '02fa47c83703c37df6bfe4896aab339013f62bf02c5ebf2dce6da56af04ffc0a'
    if (-not (Test-Path -LiteralPath $wheel) -or (Get-FileHash -LiteralPath $wheel).Hash -ne $checksum) {
        $download = "$wheel.$([guid]::NewGuid()).download"
        try {
            Invoke-WebRequest "https://files.pythonhosted.org/packages/2c/c6/fa760e12a2483469e2bf5058c5faff664acf66cadb4df2ad6205b016a73d/$name" -OutFile $download
            if ((Get-FileHash -LiteralPath $download).Hash -ne $checksum) { throw 'FFmpeg download checksum mismatch.' }
            Move-Item -LiteralPath $download -Destination $wheel -Force
        } finally {
            if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download }
        }
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($wheel)
    try {
        $entry = $archive.GetEntry('imageio_ffmpeg/binaries/ffmpeg-win-x86_64-v7.1.exe')
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
        $notice = $archive.GetEntry('imageio_ffmpeg-0.6.0.dist-info/LICENSE')
        [IO.Compression.ZipFileExtensions]::ExtractToFile($notice, (Join-Path $output 'imageio-ffmpeg-LICENSE.txt'), $true)
    } finally { $archive.Dispose() }
}

$encoders = & $target -hide_banner -encoders 2>&1 | Out-String
if ($LASTEXITCODE -or $encoders -notmatch '\blibvorbis\b' -or $encoders -notmatch '\blibmp3lame\b') {
    throw 'The Windows FFmpeg build must include the libvorbis and libmp3lame audio encoders.'
}
& $target -hide_banner -L | Set-Content -LiteralPath (Join-Path $output 'ffmpeg-LICENSE.txt') -Encoding UTF8
