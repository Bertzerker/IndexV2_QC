[CmdletBinding()]
param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\IndexV2_QC-win-x64'),
    [string] $FfmpegPath
)

$ErrorActionPreference = 'Stop'
$root = (Get-Item (Join-Path $PSScriptRoot '..')).FullName
$patch = Join-Path $PSScriptRoot 'LibSaber-QC.patch'
$revision = '9bd7601ca05cc4d7d0901c1d282b529069e42caf'
$patchId = (Get-FileHash $patch -Algorithm SHA256).Hash.Substring(0, 12)
$dependency = Join-Path $root ".dependencies\LibSaber-$patchId"

if (-not (Test-Path -LiteralPath $dependency)) {
    git clone --no-checkout https://github.com/StremaLot/LibSaber.git $dependency
    if ($LASTEXITCODE) { throw 'Could not clone LibSaber.' }
    git -C $dependency checkout --detach $revision
    if ($LASTEXITCODE) { throw 'Could not check out the required LibSaber revision.' }
}
$head = git -C $dependency rev-parse HEAD
if ($LASTEXITCODE -or $head -ne $revision) {
    throw "Expected LibSaber $revision in $dependency."
}
git -C $dependency diff --quiet
if ($LASTEXITCODE -eq 0) {
    git -C $dependency apply --ignore-space-change $patch
    if ($LASTEXITCODE) { throw 'The LibSaber patch could not be applied.' }
} else {
    git -C $dependency apply --reverse --check --ignore-space-change $patch
    if ($LASTEXITCODE) { throw 'The cached LibSaber sources do not match the QC patch.' }
}

$props = '<Project><PropertyGroup><LibSaberRoot>$(MSBuildThisFileDirectory)LibSaber-' + $patchId + '</LibSaberRoot></PropertyGroup></Project>'
Set-Content -LiteralPath (Join-Path $root '.dependencies\LibSaber.props') -Value $props -Encoding UTF8

$project = Join-Path $root 'src\Index.App\Index.App.csproj'
dotnet publish $project -c Release -r win-x64 --self-contained false "-p:LibSaberRoot=$dependency" -o $OutputDirectory
if ($LASTEXITCODE) { throw 'IndexV2_QC publish failed.' }
Write-Host (Join-Path $OutputDirectory 'Index.App.exe')

$server = Join-Path $root 'src\Index.Mcp\Index.Mcp.csproj'
dotnet publish $server -c Release -r win-x64 --self-contained false "-p:LibSaberRoot=$dependency" -o $OutputDirectory
if ($LASTEXITCODE) { throw 'Index.Mcp publish failed.' }
Write-Host (Join-Path $OutputDirectory 'Index.Mcp.exe')
& (Join-Path $PSScriptRoot 'Install-AudioEncoder.ps1') -OutputDirectory $OutputDirectory -FfmpegPath $FfmpegPath
