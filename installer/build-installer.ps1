$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $PSScriptRoot
$projectFile = Join-Path $projectRoot 'RithmLab.csproj'
$iconFile = Join-Path $projectRoot 'assets\RithmLab.ico'
$publishDirectory = Join-Path $projectRoot 'dist\installer-publish'
$installerScript = Join-Path $PSScriptRoot 'RithmLab.iss'

if (-not (Test-Path -LiteralPath $iconFile -PathType Leaf)) {
    throw "Coloque o ícone em '$iconFile' antes de gerar o instalador."
}

$compiler = (Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue).Source
if (-not $compiler) {
    foreach ($candidate in @(
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    )) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            $compiler = $candidate
            break
        }
    }
}
if (-not $compiler) {
    throw 'Inno Setup 6 não foi encontrado. Instale-o para compilar o arquivo .iss.'
}

$publishArguments = @(
    'publish',
    $projectFile,
    '--configuration', 'Release',
    '--runtime', 'win-x64',
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-o', $publishDirectory
)
& dotnet @publishArguments
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish falhou com código $LASTEXITCODE."
}

& $compiler $installerScript
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup falhou com código $LASTEXITCODE."
}

Write-Output "Instalador criado em '$projectRoot\dist\installer'."
