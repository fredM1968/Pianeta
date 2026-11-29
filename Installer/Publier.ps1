# Prépare une version de Pianeta à diffuser :
#   1. compile l'installateur Inno Setup (si Inno Setup 6 est installé) ;
#   2. écrit manifest.json pour le dépôt des plugins NINA (somme SHA256 de la DLL comprise).
#
# Utilisation, après une compilation en Release (PowerShell, dans le dossier Installer) :
#   powershell -ExecutionPolicy Bypass -File .\Publier.ps1
#
# Le manuel exporté en PDF (« Pianeta – Manuel utilisateur.pdf », dans Installer\Sortie) est joint à l'installateur
# s'il est présent : l'exporter avant de lancer ce script.
#
# Ensuite, sur GitHub (fredM1968/Pianeta) : créer une « release » nommée v<version> et y joindre
# Pianeta.dll et Pianeta-<version>-setup.exe (dossier Installer\Sortie). Le manifeste pointe vers
# la DLL de cette release : ne pas la renommer.

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$dll = Resolve-Path '..\bin\Release\net8.0-windows\Pianeta.dll'
$version = [Version](Get-Item $dll).VersionInfo.FileVersion
$tag = "v$version"
$sortie = Join-Path $PSScriptRoot 'Sortie'
New-Item -ItemType Directory -Force -Path $sortie | Out-Null

Write-Host "Pianeta $version ($dll)"
if (-not (Test-Path (Join-Path $sortie 'Pianeta – Manuel utilisateur.pdf'))) {
    Write-Warning "Manuel PDF absent de $sortie : l'installateur sera fait sans lui."
}

# 1. Installateur
$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
if ($iscc) {
    & $iscc /Q 'Pianeta.iss'
    if ($LASTEXITCODE -ne 0) { throw "Échec de la compilation de l'installateur" }
    Write-Host "Installateur : $sortie\Pianeta-$version-setup.exe"
} else {
    Write-Warning "Inno Setup 6 introuvable : installateur non généré (ouvre Pianeta.iss dans Inno Setup)."
}

# 2. Copie de la DLL à joindre à la release, et manifeste pour le dépôt des plugins NINA
Copy-Item $dll (Join-Path $sortie 'Pianeta.dll') -Force
$sha = (Get-FileHash -Algorithm SHA256 $dll).Hash

# Descriptions et mots-clés : ceux de Properties\AssemblyInfo.cs (affichés aussi par NINA), pour n'en tenir qu'un exemplaire
$info = Get-Content -Raw -Encoding UTF8 (Join-Path $PSScriptRoot '..\Properties\AssemblyInfo.cs')
function Get-Meta([string]$key) {
    $m = [regex]::Match($info, '\[assembly: AssemblyMetadata\("' + [regex]::Escape($key) + '", "((?:[^"\\]|\\.)*)"\)\]')
    if (-not $m.Success) { throw "AssemblyMetadata « $key » introuvable dans AssemblyInfo.cs" }
    return $m.Groups[1].Value.Replace('\"', '"').Replace('\\', '\')
}
$short = Get-Meta 'ShortDescription'
# Un paragraphe par partie (Acquisition, Empilement…) dans la fiche du plugin
$long = [regex]::Replace((Get-Meta 'LongDescription'), '\. (?=(Acquisition|Empilement|Traitement|Dérotation d''images|Collimation|Journal|Crédits)\b)', ".`n`n")
$tags = @((Get-Meta 'Tags').Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ })

$manifest = [ordered]@{
    Name                      = 'Pianeta'
    Identifier                = 'f0cc28a3-1038-43b0-90fd-aff15f4836d9'   # = Guid de AssemblyInfo.cs
    Version                   = [ordered]@{ Major = "$($version.Major)"; Minor = "$($version.Minor)"; Patch = "$($version.Build)"; Build = "$($version.Revision)" }
    Author                    = 'Fred'
    Homepage                  = 'https://github.com/fredM1968/Pianeta'
    Repository                = 'https://github.com/fredM1968/Pianeta'
    License                   = 'MPL-2.0'
    LicenseURL                = 'https://www.mozilla.org/en-US/MPL/2.0/'
    ChangelogURL              = 'https://github.com/fredM1968/Pianeta/releases'
    Tags                      = $tags
    MinimumApplicationVersion = [ordered]@{ Major = '3'; Minor = '2'; Patch = '0'; Build = '0' }
    Descriptions              = [ordered]@{
        ShortDescription = $short
        LongDescription  = $long
        FeaturedImageURL = ''
        ScreenshotURL    = ''
        AltScreenshotURL = ''
    }
    Installer                 = [ordered]@{
        URL          = "https://github.com/fredM1968/Pianeta/releases/download/$tag/Pianeta.dll"
        Type         = 'DLL'
        Checksum     = $sha
        ChecksumType = 'SHA256'
    }
}

$json = $manifest | ConvertTo-Json -Depth 5
# UTF-8 sans BOM (attendu par le dépôt des manifestes)
[System.IO.File]::WriteAllText((Join-Path $sortie 'manifest.json'), $json, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "Manifeste : $sortie\manifest.json (SHA256 $sha)"
Write-Host "Release GitHub à créer : $tag, avec Pianeta.dll et l'installateur."
