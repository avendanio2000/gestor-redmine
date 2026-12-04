<#
Arma el ZIP para descargar: publica la app autocontenida para Windows de 64 bits y le suma las instrucciones y la
licencia. Lo usa GitHub Actions al subir una etiqueta vX.Y.Z; también se puede correr a mano.

  pwsh distribucion\empaquetar.ps1 -Version 0.2.0
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$Salida = (Join-Path $PSScriptRoot '..\artefactos')
)
$ErrorActionPreference = 'Stop'

$raiz = Split-Path $PSScriptRoot -Parent
$Salida = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Salida)
$carpeta = Join-Path $Salida 'GestorRedmine'
$zip = Join-Path $Salida "GestorRedmine-$Version-win-x64.zip"
# no se borra nada: si quedó algo de otra vez, se avisa
foreach ($previo in $carpeta, $zip) {
    if (Test-Path $previo) { throw "Ya existe $previo. Borralo o elegí otra carpeta con -Salida." }
}

dotnet publish (Join-Path $raiz 'src\RedmineGestor\RedmineGestor.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false -p:ContinuousIntegrationBuild=true `
    "-p:Version=$Version" -o $carpeta -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish terminó con el error $LASTEXITCODE" }

$leeme = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'LEEME.txt')).Replace('{version}', $Version)
[IO.File]::WriteAllText((Join-Path $carpeta 'LEEME.txt'), $leeme, [Text.UTF8Encoding]::new($true))
Copy-Item (Join-Path $raiz 'LICENSE') (Join-Path $carpeta 'LICENSE.txt')

Compress-Archive -Path $carpeta -DestinationPath $zip -CompressionLevel Optimal
Write-Host ('{0} ({1:N1} MB)' -f $zip, ((Get-Item $zip).Length / 1MB))
