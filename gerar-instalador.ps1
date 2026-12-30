# Gera o instalador do PowerMonitor: installer\saida\PowerMonitor-Setup.exe
# 1) publica o programa COM o .NET junto (o PC de destino nao precisa ter .NET nem SDK);
# 2) empacota com o Inno Setup 6.3 ou mais novo (gratuito: https://jrsoftware.org/isinfo.php).
# Rode:  gerar-instalador.cmd   (nao precisa de administrador). O texto da tela tambem fica em gerar-instalador-log.txt.
$ErrorActionPreference = 'Continue'   # os erros sao tratados pelo codigo de saida de cada comando
[Console]::OutputEncoding = [Text.Encoding]::UTF8
Set-Location $PSScriptRoot

$log = Join-Path $PSScriptRoot 'gerar-instalador-log.txt'
try { Start-Transcript -Path $log -Force | Out-Null } catch { }

function Falhar([string]$mensagem) {
    Write-Host ''
    Write-Host $mensagem -ForegroundColor Red
    Write-Host 'Copie o texto acima (ou envie o gerar-instalador-log.txt) para eu corrigir.' -ForegroundColor Yellow
    try { Stop-Transcript | Out-Null } catch { }
    exit 1
}

# --- ferramentas ---
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { Falhar 'Nao encontrei o dotnet. Instale o .NET 10 SDK (https://dotnet.microsoft.com/download/dotnet/10.0).' }

$iscc = $null
$candidatos = @(
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
)
foreach ($c in $candidatos) { if ($c -and (Test-Path $c)) { $iscc = $c; break } }
if (-not $iscc) {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
}
if (-not $iscc) { Falhar 'Nao encontrei o Inno Setup (ISCC.exe). Instale o Inno Setup 6.3 ou mais novo (https://jrsoftware.org/isinfo.php) e rode de novo.' }
Write-Host "Inno Setup: $iscc"

# --- 1. publicar com o .NET junto ---
$pub = Join-Path $PSScriptRoot 'installer\publicado'
if (Test-Path $pub) { Remove-Item $pub -Recurse -Force }
Write-Host ''
Write-Host "Publicando o programa com o .NET junto em $pub ... (a primeira vez baixa o runtime e demora mais)"
& dotnet publish 'src\PowerMonitor.Desktop' -c Release -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o $pub
if ($LASTEXITCODE -ne 0) { Falhar 'Falhou ao publicar.' }

# --- conferir que o resultado esta completo ---
$obrigatorios = @('PowerMonitor.exe', 'coreclr.dll', 'PresentationFramework.dll')
foreach ($arq in $obrigatorios) {
    if (-not (Test-Path (Join-Path $pub $arq))) { Falhar "Faltou $arq na publicacao: o .NET nao foi incluido direito." }
}
$dados = @(Get-ChildItem (Join-Path $pub 'data') -Filter 'cpus_*.json' -ErrorAction SilentlyContinue).Count
if ($dados -eq 0) { Falhar 'A tabela de CPUs (pasta data) nao foi copiada para a publicacao.' }
$mb = [math]::Round(((Get-ChildItem $pub -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 1)
Write-Host ("Publicacao pronta: {0} MB, com o .NET junto e {1} tabela(s) de CPU." -f $mb, $dados)

# --- conferir o guia de primeiro uso (vai no instalador junto com o programa) ---
$guia = Join-Path $PSScriptRoot 'Tutorial-Primeiro-Uso.md'
if (-not (Test-Path $guia)) { Falhar 'Faltou o Tutorial-Primeiro-Uso.md na pasta do projeto: o guia nao vai no instalador.' }

# --- 2. empacotar ---
$versao = (Get-Date).ToString('yyyy.MM.dd')
Write-Host ''
Write-Host "Gerando o instalador (versao $versao) ..."
& $iscc "/DMyAppVersion=$versao" "/DPublishDir=$pub" 'installer\PowerMonitor.iss'
if ($LASTEXITCODE -ne 0) { Falhar 'O Inno Setup falhou ao gerar o instalador.' }

$setup = Join-Path $PSScriptRoot 'installer\saida\PowerMonitor-Setup.exe'
if (-not (Test-Path $setup)) { Falhar "Nao encontrei $setup depois de gerar." }
$tam = [math]::Round((Get-Item $setup).Length / 1MB, 1)

# --- 3. arquivo de conferencia (13.26): o atualizador exige o .sha256 na release e
# confere o instalador baixado antes de executar. Formato: "<hash>  PowerMonitor-Setup.exe"
$hash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
$shaFile = "$setup.sha256"
[System.IO.File]::WriteAllText($shaFile, "$hash  PowerMonitor-Setup.exe`n", [System.Text.Encoding]::ASCII)
Write-Host "Conferencia SHA256: $shaFile"

Write-Host ''
Write-Host 'Instalador gerado.' -ForegroundColor Green
Write-Host "  Arquivo:  $setup ($tam MB)"
Write-Host ''
Write-Host 'Para publicar: suba o PowerMonitor-Setup.exe E o PowerMonitor-Setup.exe.sha256 juntos na release (sem o .sha256 o atualizador recusa a atualizacao).'
Write-Host 'Para testar: copie o PowerMonitor-Setup.exe para um PC (ou maquina virtual) SEM .NET, rode como administrador e abra o programa.'
Write-Host 'Para atualizar um PC que ja tem o programa: rode o instalador novo por cima (ele fecha o programa, troca os arquivos e mantem o historico).'
try { Stop-Transcript | Out-Null } catch { }
